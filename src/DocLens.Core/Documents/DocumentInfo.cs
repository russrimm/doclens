namespace DocLens.Core.Documents;

/// <summary>Catalog entry for one uploaded document.</summary>
public sealed class DocumentInfo
{
    public string DocId { get; set; } = "";
    public string Filename { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public long SizeBytes { get; set; }
    public int ChunkCount { get; set; }
    public int? PageCount { get; set; }
    public DateTimeOffset UploadedAt { get; set; }

    /// <summary>Vector store keys of this document's chunks, used for deletion.</summary>
    public List<string> ChunkIds { get; set; } = [];
}
