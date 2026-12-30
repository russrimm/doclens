using DocLens.Core.Documents;

namespace DocLens.Core.Abstractions;

public interface IChunker
{
    IReadOnlyList<DocumentChunk> Chunk(string docId, string filename, IReadOnlyList<ExtractedSection> sections);
}

/// <summary>Counts tokens the way the chunker and context budget do.</summary>
public interface ITokenCounter
{
    int CountTokens(string text);
}
