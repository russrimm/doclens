using System.Text.Json;
using DocLens.Core;
using DocLens.Core.Abstractions;
using DocLens.Core.Documents;

namespace DocLens.Rag;

/// <summary>
/// Stores original files and catalog.json either on disk (persistent stores) or in memory
/// (the InMemory vector store, whose vectors are also lost on restart).
/// </summary>
public sealed class FileDocumentCatalog : IDocumentCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? _root;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Dictionary<string, DocumentInfo> _memoryDocs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _memoryFiles = new(StringComparer.Ordinal);
    private IndexMetadata? _memoryIndex;

    /// <param name="rootDirectory">Directory for this backend's catalog, or null for an in-memory catalog.</param>
    public FileDocumentCatalog(string? rootDirectory)
    {
        _root = rootDirectory;
        if (_root is not null)
        {
            Directory.CreateDirectory(Path.Combine(_root, "files"));
        }
    }

    public bool IsPersistent => _root is not null;

    private string CatalogPath => Path.Combine(_root!, "catalog.json");
    private string IndexPath => Path.Combine(_root!, "index.json");

    private string FilePath(string docId, string filename) =>
        Path.Combine(_root!, "files", docId, SanitizeFileName(filename));

    public static string SanitizeFileName(string filename)
    {
        var name = Path.GetFileName(filename.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }

        return string.IsNullOrWhiteSpace(name) ? "document" : name;
    }

    private async Task<Dictionary<string, DocumentInfo>> LoadAsync(CancellationToken ct)
    {
        if (_root is null)
        {
            return _memoryDocs;
        }

        if (!File.Exists(CatalogPath))
        {
            return new Dictionary<string, DocumentInfo>(StringComparer.Ordinal);
        }

        await using var stream = File.OpenRead(CatalogPath);
        var list = await JsonSerializer.DeserializeAsync<List<DocumentInfo>>(stream, JsonOptions, ct).ConfigureAwait(false) ?? [];
        return list.ToDictionary(d => d.DocId, StringComparer.Ordinal);
    }

    private async Task SaveCatalogAsync(Dictionary<string, DocumentInfo> docs, CancellationToken ct)
    {
        if (_root is null)
        {
            return;
        }

        var temp = CatalogPath + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, docs.Values.OrderBy(d => d.UploadedAt).ToList(), JsonOptions, ct).ConfigureAwait(false);
        }

        File.Move(temp, CatalogPath, overwrite: true);
    }

    public async Task<IReadOnlyList<DocumentInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var docs = await LoadAsync(cancellationToken).ConfigureAwait(false);
            return docs.Values.OrderBy(d => d.UploadedAt).Select(Clone).ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<DocumentInfo?> GetAsync(string docId, CancellationToken cancellationToken = default)
    {
        var docs = await ListAsync(cancellationToken).ConfigureAwait(false);
        return docs.FirstOrDefault(d => d.DocId == docId);
    }

    public async Task<DocumentInfo?> FindByHashAsync(string contentHash, CancellationToken cancellationToken = default)
    {
        var docs = await ListAsync(cancellationToken).ConfigureAwait(false);
        return docs.FirstOrDefault(d => string.Equals(d.ContentHash, contentHash, StringComparison.OrdinalIgnoreCase));
    }

    public async Task SaveAsync(DocumentInfo document, ReadOnlyMemory<byte> original, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_root is null)
            {
                _memoryDocs[document.DocId] = Clone(document);
                _memoryFiles[document.DocId] = original.ToArray();
                return;
            }

            var path = FilePath(document.DocId, document.Filename);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, original.ToArray(), cancellationToken).ConfigureAwait(false);
            var docs = await LoadAsync(cancellationToken).ConfigureAwait(false);
            docs[document.DocId] = Clone(document);
            await SaveCatalogAsync(docs, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task UpdateAsync(DocumentInfo document, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_root is null)
            {
                if (_memoryDocs.ContainsKey(document.DocId))
                {
                    _memoryDocs[document.DocId] = Clone(document);
                }

                return;
            }

            var docs = await LoadAsync(cancellationToken).ConfigureAwait(false);
            if (docs.ContainsKey(document.DocId))
            {
                docs[document.DocId] = Clone(document);
                await SaveCatalogAsync(docs, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<byte[]> ReadOriginalAsync(string docId, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_root is null)
            {
                return _memoryFiles.TryGetValue(docId, out var bytes)
                    ? bytes
                    : throw new DocLensException("The original file is no longer available.");
            }

            var docs = await LoadAsync(cancellationToken).ConfigureAwait(false);
            if (!docs.TryGetValue(docId, out var doc))
            {
                throw new DocLensException("The document was not found.");
            }

            var path = FilePath(docId, doc.Filename);
            if (!File.Exists(path))
            {
                throw new DocLensException($"The original file for '{doc.Filename}' is no longer available.");
            }

            return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteAsync(string docId, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_root is null)
            {
                _memoryDocs.Remove(docId);
                _memoryFiles.Remove(docId);
                return;
            }

            var docs = await LoadAsync(cancellationToken).ConfigureAwait(false);
            if (docs.Remove(docId))
            {
                await SaveCatalogAsync(docs, cancellationToken).ConfigureAwait(false);
            }

            var dir = Path.Combine(_root, "files", docId);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        var docs = await ListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var doc in docs)
        {
            await DeleteAsync(doc.DocId, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IndexMetadata?> GetIndexMetadataAsync(CancellationToken cancellationToken = default)
    {
        if (_root is null)
        {
            return _memoryIndex;
        }

        if (!File.Exists(IndexPath))
        {
            return null;
        }

        await using var stream = File.OpenRead(IndexPath);
        return await JsonSerializer.DeserializeAsync<IndexMetadata>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetIndexMetadataAsync(IndexMetadata metadata, CancellationToken cancellationToken = default)
    {
        if (_root is null)
        {
            _memoryIndex = metadata;
            return;
        }

        await using var stream = File.Create(IndexPath);
        await JsonSerializer.SerializeAsync(stream, metadata, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    private static DocumentInfo Clone(DocumentInfo d) => new()
    {
        DocId = d.DocId,
        Filename = d.Filename,
        ContentHash = d.ContentHash,
        SizeBytes = d.SizeBytes,
        ChunkCount = d.ChunkCount,
        PageCount = d.PageCount,
        UploadedAt = d.UploadedAt,
        ChunkIds = [.. d.ChunkIds],
    };
}
