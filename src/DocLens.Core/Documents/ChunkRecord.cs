namespace DocLens.Core.Documents;

/// <summary>
/// Vector store record. The schema is built at runtime by <see cref="ChunkSchema"/> so the same
/// record type works with 1,536-dimension (Azure) and 768-dimension (Ollama) embeddings.
/// </summary>
public sealed class ChunkRecord
{
    public string Id { get; set; } = "";
    public string DocId { get; set; } = "";
    public string Filename { get; set; } = "";
    public int? PageNumber { get; set; }
    public int ChunkIndex { get; set; }
    public string Section { get; set; } = "";
    public string Content { get; set; } = "";
    public ReadOnlyMemory<float> Embedding { get; set; }

    public static ChunkRecord FromChunk(DocumentChunk chunk, ReadOnlyMemory<float> embedding) => new()
    {
        Id = chunk.Id,
        DocId = chunk.DocId,
        Filename = chunk.Filename,
        PageNumber = chunk.PageNumber,
        ChunkIndex = chunk.ChunkIndex,
        Section = chunk.Section,
        Content = chunk.Content,
        Embedding = embedding,
    };

    public DocumentChunk ToChunk() => new()
    {
        DocId = DocId,
        Filename = Filename,
        PageNumber = PageNumber,
        ChunkIndex = ChunkIndex,
        Section = Section,
        Content = Content,
    };
}
