namespace DocLens.Core.Abstractions;

/// <summary>Describes the active AI backend for display.</summary>
public interface IProviderInfo
{
    string Provider { get; }
    string DisplayName { get; }
    string ChatModel { get; }
    string EmbeddingModel { get; }
    int EmbeddingDimensions { get; }
    string VectorStore { get; }
}
