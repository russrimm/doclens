using DocLens.Core.Documents;

namespace DocLens.Core.Abstractions;

/// <summary>Embedding model identity recorded with an index.</summary>
public sealed record IndexMetadata(string Provider, string EmbeddingModel, int Dimensions);

/// <summary>Keeps original files and the document catalog, separate from the vector index.</summary>
public interface IDocumentCatalog
{
    Task<IReadOnlyList<DocumentInfo>> ListAsync(CancellationToken cancellationToken = default);
    Task<DocumentInfo?> GetAsync(string docId, CancellationToken cancellationToken = default);
    Task<DocumentInfo?> FindByHashAsync(string contentHash, CancellationToken cancellationToken = default);
    Task SaveAsync(DocumentInfo document, ReadOnlyMemory<byte> original, CancellationToken cancellationToken = default);
    Task UpdateAsync(DocumentInfo document, CancellationToken cancellationToken = default);
    Task<byte[]> ReadOriginalAsync(string docId, CancellationToken cancellationToken = default);
    Task DeleteAsync(string docId, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
    Task<IndexMetadata?> GetIndexMetadataAsync(CancellationToken cancellationToken = default);
    Task SetIndexMetadataAsync(IndexMetadata metadata, CancellationToken cancellationToken = default);
}
