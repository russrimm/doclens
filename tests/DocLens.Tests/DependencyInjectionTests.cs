using System.Reflection;
using Azure;
using Azure.Identity;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using DocLens.Core.Abstractions;
using DocLens.Core.Configuration;
using DocLens.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace DocLens.Tests;

public class DependencyInjectionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "doclens-di-" + Guid.NewGuid().ToString("N"));

    public DependencyInjectionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private ServiceProvider Build(Dictionary<string, string?> values, SearchIndexClient? searchClient = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDocLens(config, _root);
        if (searchClient is not null)
        {
            services.AddSingleton(searchClient);
        }
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static Dictionary<string, string?> Ollama(string store = "Sqlite") => new()
    {
        ["AiProvider"] = "Ollama",
        ["Ollama:Endpoint"] = "http://localhost:11434",
        ["Ollama:ChatModel"] = "llama3.1:8b",
        ["Ollama:EmbeddingModel"] = "nomic-embed-text:v1.5",
        ["Ollama:EmbeddingDimensions"] = "768",
        ["Ollama:CollectionName"] = "doclens-chunks-v1",
        ["Ollama:VectorStore"] = store,
        ["Ollama:DatabasePath"] = "App_Data/ollama/doclens.db",
    };

    private static Dictionary<string, string?> Azure() => new()
    {
        ["AiProvider"] = "Azure",
        ["Azure:OpenAI:Endpoint"] = "https://your-openai.openai.azure.com/",
        ["Azure:OpenAI:ChatDeployment"] = "doclens-chat",
        ["Azure:OpenAI:EmbeddingDeployment"] = "text-embedding-3-small",
        ["Azure:OpenAI:EmbeddingDimensions"] = "1536",
        ["Azure:Search:Endpoint"] = "https://your-search.search.windows.net",
        ["Azure:Search:IndexName"] = "doclens-chunks-v1",
    };

    private static void ResolveAll(ServiceProvider provider, string expectedDisplay)
    {
        Assert.NotNull(provider.GetRequiredService<IChatCompletionService>());
        Assert.NotNull(provider.GetRequiredService<Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>>>());
        Assert.NotNull(provider.GetRequiredService<IChunkStore>());
        Assert.NotNull(provider.GetRequiredService<IDocumentCatalog>());
        Assert.NotNull(provider.GetRequiredService<IDocumentService>());
        Assert.NotNull(provider.GetRequiredService<ITextExtractorResolver>());
        Assert.NotNull(provider.GetRequiredService<IChunker>());
        Assert.Equal(expectedDisplay, provider.GetRequiredService<IProviderInfo>().DisplayName);

        using var scope1 = provider.CreateScope();
        using var scope2 = provider.CreateScope();
        var rag1 = scope1.ServiceProvider.GetRequiredService<IRagService>();
        Assert.Same(rag1, scope1.ServiceProvider.GetRequiredService<IRagService>());
        Assert.NotSame(rag1, scope2.ServiceProvider.GetRequiredService<IRagService>());
        Assert.NotSame(scope1.ServiceProvider.GetRequiredService<Kernel>(), scope2.ServiceProvider.GetRequiredService<Kernel>());
    }

    [Fact]
    public void Ollama_sqlite_configuration_resolves_without_api_keys()
    {
        using var provider = Build(Ollama());
        ResolveAll(provider, "Ollama");
        Assert.Equal("SQLite", provider.GetRequiredService<IProviderInfo>().VectorStore);
        Assert.True(Directory.Exists(Path.Combine(_root, "App_Data", "ollama")));
    }

    [Fact]
    public async Task Ollama_sqlite_store_can_be_created_and_searched_locally()
    {
        using var provider = Build(Ollama());
        var store = provider.GetRequiredService<IChunkStore>();
        await store.EnsureReadyAsync();
        await store.UpsertAsync(
        [
            new DocLens.Core.Documents.ChunkRecord { Id = "d1-0", DocId = "d1", Filename = "a.txt", Content = "hello", Embedding = new float[] { 1, 0, 0 }.Concat(new float[765]).ToArray() },
            new DocLens.Core.Documents.ChunkRecord { Id = "d2-0", DocId = "d2", Filename = "b.txt", Content = "world", Embedding = new float[] { 0, 1, 0 }.Concat(new float[765]).ToArray() },
        ]);

        var query = new float[] { 1, 0, 0 }.Concat(new float[765]).ToArray();
        var hits = await store.SearchAsync(query, 5);
        Assert.Equal(2, hits.Count);
        var filtered = await store.SearchAsync(query, 5, ["d2"]);
        Assert.Equal("d2", Assert.Single(filtered).Chunk.DocId);
    }

    [Fact]
    public void Ollama_inmemory_configuration_resolves()
    {
        using var provider = Build(Ollama("InMemory"));
        ResolveAll(provider, "Ollama");
        Assert.Equal("In-memory", provider.GetRequiredService<IProviderInfo>().VectorStore);
    }

    [Fact]
    public void Azure_entra_keyless_configuration_resolves_without_api_keys()
    {
        using var provider = Build(Azure());
        ResolveAll(provider, "Azure Entra Keyless");
        Assert.Contains("AzureOpenAI", provider.GetRequiredService<IChatCompletionService>().GetType().Name);
    }

    [Fact]
    public async Task Azure_store_creates_a_cosine_search_index()
    {
        using var provider = Build(Azure(), new RecordingSearchIndexClient());
        var exception = await Assert.ThrowsAsync<IndexCapturedException>(
            () => provider.GetRequiredService<IChunkStore>().EnsureReadyAsync());

        var algorithm = Assert.IsType<HnswAlgorithmConfiguration>(
            Assert.Single(exception.Index.VectorSearch!.Algorithms));
        Assert.Equal(VectorSearchAlgorithmMetric.Cosine, algorithm.Parameters.Metric);
    }

    private sealed class RecordingSearchIndexClient()
        : SearchIndexClient(new Uri("https://test.search.windows.net"), new DefaultAzureCredential())
    {
        public override Task<Response<SearchIndex>> GetIndexAsync(string indexName, CancellationToken cancellationToken = default) =>
            Task.FromException<Response<SearchIndex>>(new RequestFailedException(404, "Index does not exist."));

        public override Task<Response<SearchIndex>> CreateIndexAsync(SearchIndex index, CancellationToken cancellationToken = default) =>
            throw new IndexCapturedException(index);
    }

    private sealed class IndexCapturedException(SearchIndex index) : Exception
    {
        public SearchIndex Index { get; } = index;
    }

    [Fact]
    public void Azure_catalog_can_use_a_configured_persistent_directory()
    {
        var values = Azure();
        values["Azure:CatalogPath"] = "persistent";
        using var provider = Build(values);
        _ = provider.GetRequiredService<IDocumentCatalog>();
        Assert.True(Directory.Exists(Path.Combine(_root, "persistent", "files")));
    }

    [Fact]
    public void Invalid_provider_fails_fast()
    {
        var values = Ollama();
        values["AiProvider"] = "SomethingElse";
        var ex = Assert.Throws<InvalidOperationException>(() => Build(values));
        Assert.Contains("Azure or Ollama", ex.Message);
    }

    [Fact]
    public void Missing_azure_endpoint_fails_fast()
    {
        var values = Azure();
        values["Azure:Search:Endpoint"] = "";
        var ex = Assert.Throws<InvalidOperationException>(() => Build(values));
        Assert.Contains("Azure:Search:Endpoint", ex.Message);
    }

    [Fact]
    public void Shipped_appsettings_binds_to_options_and_defaults_to_ollama()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var config = new ConfigurationBuilder().AddJsonFile(path).Build();
        var options = new AiOptions();
        config.Bind(options);

        Assert.Equal("Ollama", options.AiProvider);
        Assert.Equal(768, options.Ollama.EmbeddingDimensions);
        Assert.Equal(1536, options.Azure.OpenAI.EmbeddingDimensions);
        Assert.Equal(500, options.Rag.ChunkTokens);
        Assert.Equal(80, options.Rag.ChunkOverlapTokens);
    }

    [Fact]
    public void No_options_type_exposes_an_api_key()
    {
        var optionTypes = typeof(AiOptions).Assembly.GetTypes()
            .Where(t => t.Namespace == "DocLens.Core.Configuration");
        foreach (var type in optionTypes)
        {
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.DoesNotContain("key", property.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secret", property.Name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
