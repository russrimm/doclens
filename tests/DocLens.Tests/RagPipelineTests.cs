using System.Text;
using CommunityToolkit.VectorData.InMemory;
using DocLens.Core;
using DocLens.Core.Abstractions;
using DocLens.Core.Chat;
using DocLens.Core.Configuration;
using DocLens.Core.Documents;
using DocLens.Ingestion.Chunking;
using DocLens.Ingestion.Extractors;
using DocLens.Ingestion.Tokenization;
using DocLens.Rag;
using Microsoft.Extensions.VectorData;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace DocLens.Tests;

public class RagPipelineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "doclens-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeEmbeddingGenerator _embeddings = new();
    private readonly FakeChatCompletionService _chat = new();
    private readonly TiktokenTokenCounter _tokens = new();
    private readonly RagOptions _rag = new() { ChunkTokens = 80, ChunkOverlapTokens = 15 };
    private readonly FileDocumentCatalog _catalog;
    private readonly VectorChunkStore _store;
    private readonly DocumentService _documents;
    private readonly RagService _ragService;

    public RagPipelineTests()
    {
        var collection = new InMemoryVectorStore().GetCollection<string, ChunkRecord>("test", ChunkSchema.Create(FakeEmbeddingGenerator.Dimensions));
        _store = new VectorChunkStore(collection);
        _catalog = new FileDocumentCatalog(_tempDir);
        var resolver = new TextExtractorResolver([new PdfExtractor(), new PlainTextExtractor(), new MarkdownExtractor()]);
        var metadata = new IndexMetadata("Ollama", "fake-embed", FakeEmbeddingGenerator.Dimensions);
        _documents = new DocumentService(resolver, new TokenAwareChunker(_tokens, _rag), _embeddings, _store, _catalog, _rag, metadata);
        _ragService = new RagService(_embeddings, _store, _catalog, _chat, new Kernel(), _tokens, _documents, _rag);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));

    private async Task<(string Answer, IReadOnlyList<Citation> Sources)> AskAsync(string question, IReadOnlyList<string>? docs = null, IReadOnlyList<ConversationTurn>? history = null)
    {
        IReadOnlyList<Citation> sources = [];
        var sb = new StringBuilder();
        await foreach (var piece in _ragService.AskAsync(question, docs, s => sources = s, history))
        {
            sb.Append(piece);
        }

        return (sb.ToString(), sources);
    }

    [Fact]
    public async Task Ingest_search_and_stream_grounded_answer_with_citations()
    {
        var pdf = ExtractorTests.CreatePdf(
            "The cafeteria serves lunch from eleven to two.",
            "Employees accrue vacation at a rate of two days per month.\nUnused vacation carries over.");
        var upload = await _documents.IngestAsync("handbook.pdf", new MemoryStream(pdf));
        Assert.Equal(IngestStatus.Indexed, upload.Status);
        Assert.Equal(2, upload.Document.ChunkCount);

        await _documents.IngestAsync("pets.md", Text("# Pets\n\n## Cats\n\nCats purr when they are content."));

        var pieces = new List<string>();
        IReadOnlyList<Citation> sources = [];
        await foreach (var piece in _ragService.AskAsync("How does vacation accrue?", null, s => sources = s))
        {
            pieces.Add(piece);
        }

        Assert.Equal(_chat.Pieces, pieces); // streamed piece by piece
        Assert.Equal("Vacation accrues monthly [1].", string.Concat(pieces));
        Assert.NotEmpty(sources);
        Assert.Equal("handbook.pdf", sources[0].Filename);
        Assert.Equal(2, sources[0].PageNumber);
        Assert.Equal("[handbook.pdf, p.2]", sources[0].Label);

        Assert.NotNull(_chat.LastHistory);
        Assert.Equal(AuthorRole.System, _chat.LastHistory![0].Role);
        Assert.Contains("using only the numbered sources", _chat.LastHistory[0].Content);
        var userMessage = _chat.LastHistory[^1].Content!;
        Assert.Contains("[1] [handbook.pdf, p.2]", userMessage);
        Assert.Contains("accrue vacation", userMessage);
        Assert.Contains("How does vacation accrue?", userMessage);
        Assert.Empty(GroundedPromptBuilder.FindInvalidCitations(string.Concat(pieces), sources));
    }

    [Fact]
    public async Task Document_filter_limits_retrieval()
    {
        var a = await _documents.IngestAsync("a.txt", Text("Vacation policy details for employees."));
        await _documents.IngestAsync("b.txt", Text("Vacation policy details for contractors."));

        var (_, sources) = await AskAsync("vacation policy", [a.Document.DocId]);
        Assert.NotEmpty(sources);
        Assert.All(sources, s => Assert.Equal(a.Document.DocId, s.DocId));
    }

    [Fact]
    public async Task No_documents_returns_refusal_without_calling_the_model()
    {
        var (answer, sources) = await AskAsync("Anything?");
        Assert.Equal(GroundedPromptBuilder.NoAnswerMessage, answer);
        Assert.Empty(sources);
        Assert.Equal(0, _chat.Calls);
    }

    [Fact]
    public async Task Filter_matching_nothing_returns_refusal_without_calling_the_model()
    {
        await _documents.IngestAsync("a.txt", Text("Some content."));
        var (answer, sources) = await AskAsync("Some content?", ["missing-doc"]);
        Assert.Equal(GroundedPromptBuilder.NoAnswerMessage, answer);
        Assert.Empty(sources);
        Assert.Equal(0, _chat.Calls);
    }

    [Fact]
    public async Task Follow_up_question_includes_previous_question_in_search_and_history_in_prompt()
    {
        await _documents.IngestAsync("a.txt", Text("Vacation accrues monthly."));
        await AskAsync("And how much?", history: [new ConversationTurn("Tell me about vacation", "It accrues [1].")]);

        Assert.Contains(_embeddings.Inputs, i => i.Contains("Tell me about vacation") && i.Contains("And how much?"));
        Assert.Contains(_chat.LastHistory!, m => m.Role == AuthorRole.Assistant && m.Content == "It accrues [1].");
    }

    [Fact]
    public async Task Duplicate_upload_is_detected_by_hash()
    {
        var first = await _documents.IngestAsync("a.txt", Text("Duplicate content."));
        var second = await _documents.IngestAsync("copy.txt", Text("Duplicate content."));

        Assert.Equal(IngestStatus.Duplicate, second.Status);
        Assert.Equal(first.Document.DocId, second.Document.DocId);
        Assert.Single(await _documents.ListAsync());
    }

    [Fact]
    public async Task Delete_removes_chunks_catalog_entry_and_saved_file()
    {
        var doc = await _documents.IngestAsync("a.txt", Text("Vacation accrues monthly."));
        await _documents.IngestAsync("b.txt", Text("Cats purr when content."));

        await _documents.DeleteAsync(doc.Document.DocId);

        var remaining = Assert.Single(await _documents.ListAsync());
        Assert.Equal("b.txt", remaining.Filename);
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "files", doc.Document.DocId)));

        var hits = await _store.SearchAsync(_embeddings.GenerateVectorAsyncForTest("Vacation accrues monthly."), 10);
        Assert.DoesNotContain(hits, h => h.Chunk.DocId == doc.Document.DocId);
    }

    [Fact]
    public async Task Clear_removes_everything()
    {
        await _documents.IngestAsync("a.txt", Text("One."));
        await _documents.IngestAsync("b.txt", Text("Two."));
        await _documents.ClearAsync();
        Assert.Empty(await _documents.ListAsync());
        Assert.Empty(await _store.SearchAsync(_embeddings.GenerateVectorAsyncForTest("One."), 10));
    }

    [Fact]
    public async Task Failed_embedding_rolls_back_and_leaves_no_catalog_entry()
    {
        _embeddings.Failure = new InvalidOperationException("embedding backend down");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _documents.IngestAsync("a.txt", Text("Some text.")));
        _embeddings.Failure = null;

        Assert.Empty(await _documents.ListAsync());
        Assert.Empty(await _store.SearchAsync(_embeddings.GenerateVectorAsyncForTest("Some text."), 10));
    }

    [Fact]
    public async Task Dimension_mismatch_is_reported()
    {
        _embeddings.OverrideDimensions = 8;
        var ex = await Assert.ThrowsAsync<DocLensException>(() => _documents.IngestAsync("a.txt", Text("Some text.")));
        Assert.Contains("dimension", ex.Message);
        Assert.Empty(await _documents.ListAsync());
    }

    [Fact]
    public async Task Changed_embedding_model_blocks_search_until_reindex()
    {
        await _documents.IngestAsync("a.txt", Text("Vacation accrues monthly."));
        await _catalog.SetIndexMetadataAsync(new IndexMetadata("Ollama", "other-model", FakeEmbeddingGenerator.Dimensions));

        var ex = await Assert.ThrowsAsync<DocLensException>(() => AskAsync("vacation"));
        Assert.Contains("Reindex", ex.Message);

        Assert.Equal(1, await _documents.ReindexAsync());
        var (answer, sources) = await AskAsync("vacation");
        Assert.NotEmpty(sources);
        Assert.NotEmpty(answer);
    }

    [Fact]
    public async Task Unsupported_and_oversized_and_empty_files_are_rejected()
    {
        await Assert.ThrowsAsync<DocLensException>(() => _documents.IngestAsync("a.docx", Text("x")));
        await Assert.ThrowsAsync<DocLensException>(() => _documents.IngestAsync("empty.txt", Text("")));

        var small = new RagOptions { MaxUploadMegabytes = 1 };
        var resolver = new TextExtractorResolver([new PlainTextExtractor()]);
        var svc = new DocumentService(resolver, new TokenAwareChunker(_tokens, small), _embeddings, _store, _catalog, small,
            new IndexMetadata("Ollama", "fake-embed", FakeEmbeddingGenerator.Dimensions));
        var big = new MemoryStream(new byte[1024 * 1024 + 1]);
        var ex = await Assert.ThrowsAsync<DocLensException>(() => svc.IngestAsync("big.txt", big));
        Assert.Contains("upload limit", ex.Message);
    }

    [Fact]
    public async Task Catalog_survives_reload_from_disk()
    {
        await _documents.IngestAsync("a.txt", Text("Persisted."));
        var reloaded = new FileDocumentCatalog(_tempDir);
        var doc = Assert.Single(await reloaded.ListAsync());
        Assert.Equal("a.txt", doc.Filename);
        Assert.Equal("Persisted.", Encoding.UTF8.GetString(await reloaded.ReadOriginalAsync(doc.DocId)));
    }
}

internal static class FakeEmbeddingExtensions
{
    public static ReadOnlyMemory<float> GenerateVectorAsyncForTest(this FakeEmbeddingGenerator generator, string text) =>
        FakeEmbeddingGenerator.Embed(text, FakeEmbeddingGenerator.Dimensions);
}
