namespace DocLens.Core.Chat;

/// <summary>A numbered source excerpt that was sent to the model with a question.</summary>
public sealed record Citation
{
    public required int Number { get; init; }
    public required string DocId { get; init; }
    public required string Filename { get; init; }
    public int? PageNumber { get; init; }
    public string Section { get; init; } = "";
    public int ChunkIndex { get; init; }
    public required string Excerpt { get; init; }
    public double? Score { get; init; }

    /// <summary>Human-readable label such as "[handbook.pdf, p.3]" or "[notes.md, Setup &gt; Install]".</summary>
    public string Label => PageNumber is int page
        ? $"[{Filename}, p.{page}]"
        : string.IsNullOrWhiteSpace(Section) ? $"[{Filename}]" : $"[{Filename}, {Section}]";
}
