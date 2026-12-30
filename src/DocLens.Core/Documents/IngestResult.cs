namespace DocLens.Core.Documents;

public enum IngestStatus
{
    Indexed,
    Duplicate,
}

public sealed record IngestResult(IngestStatus Status, DocumentInfo Document, string Message);
