using DocLens.Core.Abstractions;
using DocLens.Core.Documents;

namespace DocLens.Ingestion.Extractors;

/// <summary>Plain text has no fixed pages, so PageNumber is null.</summary>
public sealed class PlainTextExtractor : ITextExtractor
{
    public IReadOnlyCollection<string> SupportedExtensions { get; } = [".txt"];

    public async Task<IReadOnlyList<ExtractedSection>> ExtractAsync(Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        var bytes = await ExtractorSupport.ReadAllBytesAsync(content, cancellationToken).ConfigureAwait(false);
        var text = ExtractorSupport.NormalizeNewlines(ExtractorSupport.DecodeText(bytes, fileName)).Trim();
        return text.Length == 0 ? [] : [new ExtractedSection(text)];
    }
}
