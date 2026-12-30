using DocLens.Core;
using DocLens.Core.Abstractions;
using DocLens.Core.Documents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace DocLens.Ingestion.Extractors;

/// <summary>Extracts PDF text page by page, keeping one-based page numbers.</summary>
public sealed class PdfExtractor : ITextExtractor
{
    public IReadOnlyCollection<string> SupportedExtensions { get; } = [".pdf"];

    public async Task<IReadOnlyList<ExtractedSection>> ExtractAsync(Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        var bytes = await ExtractorSupport.ReadAllBytesAsync(content, cancellationToken).ConfigureAwait(false);
        if (!HasPdfSignature(bytes))
        {
            throw new DocLensException($"'{fileName}' is not a valid PDF file.");
        }

        var sections = new List<ExtractedSection>();
        try
        {
            using var document = PdfDocument.Open(bytes);
            foreach (var page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = ContentOrderTextExtractor.GetText(page) ?? "";
                text = ExtractorSupport.NormalizeNewlines(text).Trim();
                if (text.Length > 0)
                {
                    sections.Add(new ExtractedSection(text, page.Number));
                }
            }
        }
        catch (DocLensException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new DocLensException($"'{fileName}' could not be read as a PDF. It may be corrupt or password protected.", ex);
        }

        if (sections.Count == 0 || sections.Sum(s => s.Content.Count(char.IsLetterOrDigit)) < 3)
        {
            throw new DocLensException($"'{fileName}' has no usable text. It looks like a scanned PDF, which needs OCR before it can be indexed.");
        }

        return sections;
    }

    public static bool HasPdfSignature(ReadOnlySpan<byte> bytes)
    {
        // The header may be preceded by a few bytes, but must appear near the start.
        var window = bytes[..Math.Min(bytes.Length, 1024)];
        return window.IndexOf("%PDF-"u8) >= 0;
    }
}
