using System.Linq.Expressions;
using DocLens.Core.Abstractions;
using DocLens.Core.Documents;
using Microsoft.Extensions.VectorData;

namespace DocLens.Rag;

/// <summary>Adapts any Microsoft.Extensions.VectorData collection to <see cref="IChunkStore"/>.</summary>
public sealed class VectorChunkStore : IChunkStore
{
    private readonly VectorStoreCollection<string, ChunkRecord> _collection;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _ready;

    public VectorChunkStore(VectorStoreCollection<string, ChunkRecord> collection)
    {
        _collection = collection;
    }

    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        if (_ready)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_ready)
            {
                await _collection.EnsureCollectionExistsAsync(cancellationToken).ConfigureAwait(false);
                _ready = true;
            }
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task UpsertAsync(IReadOnlyList<ChunkRecord> records, CancellationToken cancellationToken = default)
    {
        if (records.Count == 0)
        {
            return;
        }

        await EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
        await _collection.UpsertAsync(records, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(
        ReadOnlyMemory<float> query,
        int top,
        IReadOnlyCollection<string>? docIds = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken).ConfigureAwait(false);

        var options = new VectorSearchOptions<ChunkRecord>();
        if (docIds is { Count: > 0 })
        {
            var ids = docIds.ToList();
            options.Filter = BuildDocFilter(ids);
        }

        var hits = new List<SearchHit>();
        await foreach (var result in _collection.SearchAsync(query, top, options, cancellationToken).ConfigureAwait(false))
        {
            hits.Add(new SearchHit(result.Record.ToChunk(), result.Score));
        }

        return hits;
    }

    /// <summary>Builds c => c.DocId == id0 || c.DocId == id1 ... which every connector translates.</summary>
    internal static Expression<Func<ChunkRecord, bool>> BuildDocFilter(IReadOnlyList<string> ids)
    {
        var parameter = Expression.Parameter(typeof(ChunkRecord), "c");
        var property = Expression.Property(parameter, nameof(ChunkRecord.DocId));
        Expression? body = null;
        foreach (var id in ids)
        {
            var equals = Expression.Equal(property, Expression.Constant(id, typeof(string)));
            body = body is null ? equals : Expression.OrElse(body, equals);
        }

        body ??= Expression.Constant(true);
        return Expression.Lambda<Func<ChunkRecord, bool>>(body, parameter);
    }

    public async Task DeleteAsync(IReadOnlyCollection<string> chunkIds, CancellationToken cancellationToken = default)
    {
        if (chunkIds.Count == 0)
        {
            return;
        }

        await EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
        await _collection.DeleteAsync(chunkIds, cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _collection.EnsureCollectionDeletedAsync(cancellationToken).ConfigureAwait(false);
        _ready = false;
        await EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
    }
}
