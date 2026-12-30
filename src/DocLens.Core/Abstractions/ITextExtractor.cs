using DocLens.Core.Documents;

namespace DocLens.Core.Abstractions;

public interface ITextExtractor
{
    /// <summary>Lower-case extensions (including the dot) this extractor handles.</summary>
    IReadOnlyCollection<string> SupportedExtensions { get; }

    Task<IReadOnlyList<ExtractedSection>> ExtractAsync(Stream content, string fileName, CancellationToken cancellationToken = default);
}

/// <summary>Selects an extractor by file extension.</summary>
public interface ITextExtractorResolver
{
    IReadOnlyCollection<string> SupportedExtensions { get; }
    ITextExtractor Resolve(string fileName);
}
