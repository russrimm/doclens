using System.Security.Cryptography;
using DocLens.Core;
using DocLens.Core.Abstractions;
using DocLens.Core.Configuration;
using DocLens.Core.Documents;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DocLens.Rag;

/// <summary>Upload validation, extraction, chunking, embedding, and storage.</summary>
public sealed class DocumentService : IDocumentService
{
    private readonly ITextExtractorResolver _extractors;
    private readonly IChunker _chunker;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddings;
    private readonly IChunkStore _store;
    private readonly IDocumentCatalog _catalog;
    private readonly RagOptions _rag;
    private readonly IndexMetadata _indexMetadata;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public DocumentService(
        ITextExtractorResolver extractors,
        IChunker chunker,
        IEmbeddingGenerator<string, Embedding<float>> embeddings,
        IChunkStore store,
        IDocumentCatalog catalog,
        RagOptions rag,
        IndexMetadata indexMetadata,
        ILogger<DocumentService>? logger = null)
    {
        _extractors = extractors;
        _chunker = chunker;
        _embeddings = embeddings;
        _store = store;
        _catalog = catalog;
        _rag = rag;
        _indexMetadata = indexMetadata;
        _logger = logger ?? NullLogger<DocumentService>.Instance;
    }

    public Task<IReadOnlyList<DocumentInfo>> ListAsync(CancellationToken cancellationToken = default) =>
        _catalog.ListAsync(cancellationToken);

    public async Task<IngestResult> IngestAsync(string fileName, Stream content, CancellationToken cancellationToken = default)
    {
        var safeName = FileDocumentCatalog.SanitizeFileName(fileName);
        _extractors.Resolve(safeName); // rejects unsupported extensions early

        var bytes = await ReadLimitedAsync(content, _rag.MaxUploadBytes, safeName, cancellationToken).ConfigureAwait(false);
        if (bytes.Length == 0)
        {
            throw new DocLensException($"'{safeName}' is empty.");
        }

        var hash = Convert.ToHexString(SHA256.HashData(bytes));

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureIndexCompatibleAsync(cancellationToken).ConfigureAwait(false);

            var duplicate = await _catalog.FindByHashAsync(hash, cancellationToken).ConfigureAwait(false);
            if (duplicate is not null)
            {
                return new IngestResult(IngestStatus.Duplicate, duplicate,
                    $"'{safeName}' is identical to '{duplicate.Filename}', which is already indexed.");
            }

            var document = await IndexAsync(safeName, bytes, hash, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, cancellationToken)
                .ConfigureAwait(false);
            await _catalog.SaveAsync(document, bytes, cancellationToken).ConfigureAwait(false);
            return new IngestResult(IngestStatus.Indexed, document,
                $"Indexed '{safeName}' ({document.ChunkCount} {(document.ChunkCount == 1 ? "chunk" : "chunks")}).");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<DocumentInfo> IndexAsync(
        string safeName, byte[] bytes, string hash, string docId, DateTimeOffset uploadedAt, CancellationToken ct)
    {
        var extractor = _extractors.Resolve(safeName);
        IReadOnlyList<ExtractedSection> sections;
        using (var stream = new MemoryStream(bytes, writable: false))
        {
            sections = await extractor.ExtractAsync(stream, safeName, ct).ConfigureAwait(false);
        }

        var chunks = _chunker.Chunk(docId, safeName, sections);
        if (chunks.Count == 0)
        {
            throw new DocLensException($"'{safeName}' contains no text that can be indexed.");
        }

        var written = new List<string>();
        try
        {
            var batchSize = Math.Max(1, _rag.EmbeddingBatchSize);
            for (var start = 0; start < chunks.Count; start += batchSize)
            {
                var batch = chunks.Skip(start).Take(batchSize).ToList();
                var vectors = await _embeddings.GenerateAsync(batch.Select(c => c.Content), cancellationToken: ct).ConfigureAwait(false);
                if (vectors.Count != batch.Count)
                {
                    throw new DocLensException("The embedding model returned an unexpected number of vectors.");
                }

                var records = new List<ChunkRecord>(batch.Count);
                for (var i = 0; i < batch.Count; i++)
                {
                    var vector = vectors[i].Vector;
                    if (vector.Length != _indexMetadata.Dimensions)
                    {
                        throw new DocLensException(
                            $"The embedding model returned {vector.Length}-dimension vectors, but the index is configured for {_indexMetadata.Dimensions}. Update EmbeddingDimensions to match the model.");
                    }

                    records.Add(ChunkRecord.FromChunk(batch[i], vector));
                }

                await _store.UpsertAsync(records, ct).ConfigureAwait(false);
                written.AddRange(records.Select(r => r.Id));
            }
        }
        catch
        {
            // Roll back partial chunks so a failed upload never leaves half a document behind.
            try
            {
                await _store.DeleteAsync(written, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception cleanupEx)
            {
                _logger.LogWarning(cleanupEx, "Failed to clean up partial chunks for {DocId}", docId);
            }

            throw;
        }

        var pages = sections.Where(s => s.PageNumber is not null).Select(s => s.PageNumber!.Value).Distinct().Count();
        return new DocumentInfo
        {
            DocId = docId,
            Filename = safeName,
            ContentHash = hash,
            SizeBytes = bytes.Length,
            ChunkCount = chunks.Count,
            PageCount = pages > 0 ? sections.Max(s => s.PageNumber ?? 0) : null,
            UploadedAt = uploadedAt,
            ChunkIds = written,
        };
    }

    public async Task DeleteAsync(string docId, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await _catalog.GetAsync(docId, cancellationToken).ConfigureAwait(false);
            if (doc is null)
            {
                return;
            }

            await _store.DeleteAsync(doc.ChunkIds, cancellationToken).ConfigureAwait(false);
            await _catalog.DeleteAsync(docId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.ClearAsync(cancellationToken).ConfigureAwait(false);
            await _catalog.ClearAsync(cancellationToken).ConfigureAwait(false);
            await _catalog.SetIndexMetadataAsync(_indexMetadata, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<int> ReindexAsync(CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var docs = await _catalog.ListAsync(cancellationToken).ConfigureAwait(false);
            var originals = new List<(DocumentInfo Doc, byte[] Bytes)>();
            foreach (var doc in docs)
            {
                originals.Add((doc, await _catalog.ReadOriginalAsync(doc.DocId, cancellationToken).ConfigureAwait(false)));
            }

            await _store.ClearAsync(cancellationToken).ConfigureAwait(false);
            await _catalog.SetIndexMetadataAsync(_indexMetadata, cancellationToken).ConfigureAwait(false);

            var count = 0;
            foreach (var (doc, bytes) in originals)
            {
                var updated = await IndexAsync(doc.Filename, bytes, doc.ContentHash, doc.DocId, doc.UploadedAt, cancellationToken)
                    .ConfigureAwait(false);
                await _catalog.UpdateAsync(updated, cancellationToken).ConfigureAwait(false);
                count++;
            }

            return count;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Refuses to mix vectors from different embedding models or dimensions in one index.</summary>
    internal async Task EnsureIndexCompatibleAsync(CancellationToken ct)
    {
        var existing = await _catalog.GetIndexMetadataAsync(ct).ConfigureAwait(false);
        if (existing is null)
        {
            await _catalog.SetIndexMetadataAsync(_indexMetadata, ct).ConfigureAwait(false);
            return;
        }

        if (!string.Equals(existing.EmbeddingModel, _indexMetadata.EmbeddingModel, StringComparison.OrdinalIgnoreCase)
            || existing.Dimensions != _indexMetadata.Dimensions)
        {
            throw new DocLensException(
                $"This index was built with embedding model '{existing.EmbeddingModel}' ({existing.Dimensions} dimensions), " +
                $"but the current configuration uses '{_indexMetadata.EmbeddingModel}' ({_indexMetadata.Dimensions} dimensions). " +
                "Use Reindex to rebuild it from the saved original files.");
        }
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream content, long maxBytes, string name, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new DocLensException($"'{name}' is larger than the {maxBytes / (1024 * 1024)} MB upload limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
