using Azure.Core;
using Azure.Identity;
using Azure.Search.Documents.Indexes;
using CommunityToolkit.VectorData.AzureAISearch;
using CommunityToolkit.VectorData.InMemory;
using CommunityToolkit.VectorData.SqliteVec;
using DocLens.Core.Abstractions;
using DocLens.Core.Configuration;
using DocLens.Core.Documents;
using DocLens.Ingestion.Chunking;
using DocLens.Ingestion.Extractors;
using DocLens.Ingestion.Tokenization;
using DocLens.Rag;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.VectorData;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using OllamaSharp;

namespace DocLens.Providers;

/// <summary>Registers DocLens services for the backend selected by "AiProvider".</summary>
public static class ProviderRegistration
{
    private const string ServiceId = "doclens";

    public static IServiceCollection AddDocLens(this IServiceCollection services, IConfiguration config, string root)
    {
        var options = new AiOptions();
        config.Bind(options);
        return services.AddDocLens(options, root);
    }

    public static IServiceCollection AddDocLens(this IServiceCollection services, AiOptions options, string root)
    {
        ValidateRag(options.Rag);
        services.AddSingleton(options);
        services.AddSingleton(options.Rag);

        var kernelBuilder = services.AddKernel();
        int dimensions;
        string collection;
        string embeddingModel;
        string chatModel;
        string vectorStoreName;
        string? catalogRoot;
        PromptExecutionSettings? chatSettings = null;

        if (options.IsAzure)
        {
            var ai = options.Azure.OpenAI;
            var search = options.Azure.Search;
            var endpoint = Required(ai.Endpoint, "Azure:OpenAI:Endpoint");
            var searchEndpoint = Required(search.Endpoint, "Azure:Search:Endpoint");
            var chatDeployment = Required(ai.ChatDeployment, "Azure:OpenAI:ChatDeployment");
            var embeddingDeployment = Required(ai.EmbeddingDeployment, "Azure:OpenAI:EmbeddingDeployment");

            // Keyless: DefaultAzureCredential uses az login / Visual Studio locally and managed identity in Azure.
            TokenCredential credential = new DefaultAzureCredential();
            var endpointUri = ParseUri(endpoint, "Azure:OpenAI:Endpoint");

            kernelBuilder.AddAzureOpenAIChatCompletion(
                deploymentName: chatDeployment,
                endpoint: endpointUri.ToString(),
                credentials: credential,
                serviceId: ServiceId);

#pragma warning disable SKEXP0010 // Azure OpenAI embedding registration is experimental in Semantic Kernel.
            kernelBuilder.AddAzureOpenAIEmbeddingGenerator(
                deploymentName: embeddingDeployment,
                endpoint: endpointUri.ToString(),
                credential: credential,
                serviceId: ServiceId);
#pragma warning restore SKEXP0010

            var searchUri = ParseUri(searchEndpoint, "Azure:Search:Endpoint");
            services.AddSingleton(_ => new SearchIndexClient(searchUri, credential));
            services.AddSingleton<VectorStore>(sp => new AzureAISearchVectorStore(sp.GetRequiredService<SearchIndexClient>()));

            dimensions = ai.EmbeddingDimensions;
            collection = Required(search.IndexName, "Azure:Search:IndexName");
            embeddingModel = embeddingDeployment;
            chatModel = chatDeployment;
            vectorStoreName = "Azure AI Search";
            catalogRoot = string.IsNullOrWhiteSpace(options.Azure.CatalogPath)
                ? Path.Combine(root, "App_Data", "azure")
                : Path.GetFullPath(options.Azure.CatalogPath, root);
        }
        else if (options.IsOllama)
        {
            var o = options.Ollama;
            var uri = ParseUri(Required(o.Endpoint, "Ollama:Endpoint"), "Ollama:Endpoint");
            var ollamaChat = Required(o.ChatModel, "Ollama:ChatModel");
            var ollamaEmbedding = Required(o.EmbeddingModel, "Ollama:EmbeddingModel");

            services.AddKeyedSingleton<IChatCompletionService>(ServiceId, (sp, _) =>
                ((IChatClient)new OllamaApiClient(uri, ollamaChat)).AsChatCompletionService(sp));
            services.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>(ServiceId,
                (_, _) => new OllamaApiClient(uri, ollamaEmbedding));

            var store = string.IsNullOrWhiteSpace(o.VectorStore) ? OllamaOptions.SqliteStore : o.VectorStore;
            if (string.Equals(store, OllamaOptions.SqliteStore, StringComparison.OrdinalIgnoreCase))
            {
                var path = Path.GetFullPath(Required(o.DatabasePath, "Ollama:DatabasePath"), root);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var connectionString = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
                services.AddSingleton<VectorStore>(_ => new SqliteVectorStore(connectionString));
                catalogRoot = Path.Combine(root, "App_Data", "ollama");
                vectorStoreName = "SQLite";
            }
            else if (string.Equals(store, OllamaOptions.InMemoryStore, StringComparison.OrdinalIgnoreCase))
            {
                services.AddSingleton<VectorStore>(_ => new InMemoryVectorStore());
                catalogRoot = null; // vectors vanish on restart, so keep the catalog in memory too
                vectorStoreName = "In-memory";
            }
            else
            {
                throw new InvalidOperationException($"Unknown Ollama vector store '{store}'. Use Sqlite or InMemory.");
            }

            if (o.Temperature is float temperature)
            {
                chatSettings = new PromptExecutionSettings
                {
                    ExtensionData = new Dictionary<string, object> { ["temperature"] = temperature },
                };
            }

            dimensions = o.EmbeddingDimensions;
            collection = Required(o.CollectionName, "Ollama:CollectionName");
            embeddingModel = ollamaEmbedding;
            chatModel = ollamaChat;
        }
        else
        {
            throw new InvalidOperationException($"AiProvider must be Azure or Ollama, but was '{options.AiProvider}'.");
        }

        if (dimensions <= 0)
        {
            throw new InvalidOperationException("Embedding dimensions must be positive.");
        }

        services.AddSingleton<IChatCompletionService>(sp =>
            sp.GetRequiredKeyedService<IChatCompletionService>(ServiceId));
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
            sp.GetRequiredKeyedService<IEmbeddingGenerator<string, Embedding<float>>>(ServiceId));
        services.AddSingleton(sp =>
            sp.GetRequiredService<VectorStore>()
              .GetCollection<string, ChunkRecord>(collection, ChunkSchema.Create(
                  dimensions, options.IsAzure ? DistanceFunction.CosineSimilarity : DistanceFunction.CosineDistance)));

        var providerName = options.IsAzure ? AiOptions.AzureProvider : AiOptions.OllamaProvider;
        var metadata = new IndexMetadata(providerName, embeddingModel, dimensions);
        services.AddSingleton(metadata);
        services.AddSingleton<IProviderInfo>(new ProviderInfo(providerName, chatModel, embeddingModel, dimensions, vectorStoreName));

        services.AddSingleton<IChunkStore, VectorChunkStore>();
        services.AddSingleton<IDocumentCatalog>(_ => new FileDocumentCatalog(catalogRoot));

        services.AddSingleton<TiktokenTokenCounter>();
        services.AddSingleton<ITokenCounter>(sp => sp.GetRequiredService<TiktokenTokenCounter>());
        services.AddSingleton<ITextExtractor, PdfExtractor>();
        services.AddSingleton<ITextExtractor, PlainTextExtractor>();
        services.AddSingleton<ITextExtractor, MarkdownExtractor>();
        services.AddSingleton<ITextExtractorResolver, TextExtractorResolver>();
        services.AddSingleton<IChunker>(sp => new TokenAwareChunker(sp.GetRequiredService<ITokenCounter>(), options.Rag));

        services.AddSingleton<DocumentService>();
        services.AddSingleton<IDocumentService>(sp => sp.GetRequiredService<DocumentService>());

        // One RAG service per Blazor circuit; AddKernel registers Kernel as transient because a Kernel is mutable.
        services.AddScoped<IRagService>(sp => new RagService(
            sp.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>(),
            sp.GetRequiredService<IChunkStore>(),
            sp.GetRequiredService<IDocumentCatalog>(),
            sp.GetRequiredService<IChatCompletionService>(),
            sp.GetRequiredService<Kernel>(),
            sp.GetRequiredService<ITokenCounter>(),
            sp.GetRequiredService<DocumentService>(),
            options.Rag,
            chatSettings));

        return services;
    }

    private static void ValidateRag(RagOptions rag)
    {
        if (rag.ChunkTokens <= 0 || rag.ChunkOverlapTokens < 0 || rag.ChunkOverlapTokens >= rag.ChunkTokens)
        {
            throw new InvalidOperationException("Rag:ChunkTokens must be positive and Rag:ChunkOverlapTokens must be smaller than it.");
        }

        if (rag.TopK <= 0 || rag.EmbeddingBatchSize <= 0 || rag.MaxUploadMegabytes <= 0 || rag.MaxContextTokens <= 0)
        {
            throw new InvalidOperationException("Rag settings TopK, EmbeddingBatchSize, MaxUploadMegabytes and MaxContextTokens must be positive.");
        }
    }

    private static string Required(string? value, string key) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"Configuration value '{key}' is required.")
            : value;

    private static Uri ParseUri(string value, string key) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
            ? uri
            : throw new InvalidOperationException($"Configuration value '{key}' must be an absolute URL.");
}

internal sealed record ProviderInfo(
    string Provider,
    string ChatModel,
    string EmbeddingModel,
    int EmbeddingDimensions,
    string VectorStore) : IProviderInfo
{
    public string DisplayName => Provider == AiOptions.AzureProvider ? "Azure Entra Keyless" : "Ollama";
}
