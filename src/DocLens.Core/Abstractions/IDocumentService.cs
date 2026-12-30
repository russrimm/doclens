using DocLens.Core.Documents;

namespace DocLens.Core.Abstractions;

public interface IDocumentService
{
    Task<IReadOnlyList<DocumentInfo>> ListAsync(CancellationToken cancellationToken = default);

    Task<IngestResult> IngestAsync(string fileName, Stream content, CancellationToken cancellationToken = default);

    Task DeleteAsync(string docId, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);

    /// <summary>Re-extracts, re-chunks and re-embeds every saved original, for example after switching backends.</summary>
    Task<int> ReindexAsync(CancellationToken cancellationToken = default);
}
