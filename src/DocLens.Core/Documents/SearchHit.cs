namespace DocLens.Core.Documents;

/// <summary>A retrieved chunk. With cosine distance a lower <see cref="Score"/> is a closer match.</summary>
public sealed record SearchHit(DocumentChunk Chunk, double? Score);
