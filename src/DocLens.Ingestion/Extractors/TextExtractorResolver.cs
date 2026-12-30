using DocLens.Core;
using DocLens.Core.Abstractions;

namespace DocLens.Ingestion.Extractors;

public sealed class TextExtractorResolver : ITextExtractorResolver
{
    private readonly Dictionary<string, ITextExtractor> _byExtension = new(StringComparer.OrdinalIgnoreCase);

    public TextExtractorResolver(IEnumerable<ITextExtractor> extractors)
    {
        foreach (var extractor in extractors)
        {
            foreach (var extension in extractor.SupportedExtensions)
            {
                _byExtension[extension] = extractor;
            }
        }
    }

    public IReadOnlyCollection<string> SupportedExtensions => _byExtension.Keys.Order(StringComparer.Ordinal).ToArray();

    public ITextExtractor Resolve(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (extension is not null && _byExtension.TryGetValue(extension, out var extractor))
        {
            return extractor;
        }

        throw new DocLensException($"'{Path.GetFileName(fileName)}' is not supported. Upload a PDF, TXT, or Markdown file.");
    }
}
