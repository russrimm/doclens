namespace DocLens.Core.Documents;

/// <summary>A chunk of document text before embedding.</summary>
public sealed record DocumentChunk
{
    public required string DocId { get; init; }
    public required string Filename { get; init; }
    public int? PageNumber { get; init; }
    public int ChunkIndex { get; init; }
    public string Section { get; init; } = "";
    public required string Content { get; init; }

    /// <summary>Deterministic vector store key: {docId}-{chunkIndex}.</summary>
    public string Id => $"{DocId}-{ChunkIndex}";
}
