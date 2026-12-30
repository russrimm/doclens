using DocLens.Core.Documents;

namespace DocLens.Core.Abstractions;

/// <summary>Backend-neutral storage for embedded chunks.</summary>
public interface IChunkStore
{
    Task EnsureReadyAsync(CancellationToken cancellationToken = default);

    Task UpsertAsync(IReadOnlyList<ChunkRecord> records, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SearchHit>> SearchAsync(
        ReadOnlyMemory<float> query,
        int top,
        IReadOnlyCollection<string>? docIds = null,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(IReadOnlyCollection<string> chunkIds, CancellationToken cancellationToken = default);

    /// <summary>Removes every chunk from the collection.</summary>
    Task ClearAsync(CancellationToken cancellationToken = default);
}
