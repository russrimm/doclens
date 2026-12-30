namespace DocLens.Core.Documents;

/// <summary>
/// A unit of extracted text. For PDFs this is one page; for Markdown one heading section;
/// for plain text the whole file.
/// </summary>
public sealed record ExtractedSection(string Content, int? PageNumber = null, string Section = "");
