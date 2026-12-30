using Microsoft.Extensions.VectorData;

namespace DocLens.Core.Documents;

/// <summary>Builds the vector store schema at runtime so one record type serves both embedding sizes.</summary>
public static class ChunkSchema
{
    public static VectorStoreCollectionDefinition Create(int dimensions, string distanceFunction = DistanceFunction.CosineDistance)
    {
        if (dimensions <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dimensions), "Embedding dimensions must be positive.");
        }

        return new VectorStoreCollectionDefinition
        {
            Properties =
            [
                new VectorStoreKeyProperty(nameof(ChunkRecord.Id), typeof(string)),
                new VectorStoreDataProperty(nameof(ChunkRecord.DocId), typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty(nameof(ChunkRecord.Filename), typeof(string)),
                new VectorStoreDataProperty(nameof(ChunkRecord.PageNumber), typeof(int?)),
                new VectorStoreDataProperty(nameof(ChunkRecord.ChunkIndex), typeof(int)),
                new VectorStoreDataProperty(nameof(ChunkRecord.Section), typeof(string)),
                new VectorStoreDataProperty(nameof(ChunkRecord.Content), typeof(string)),
                new VectorStoreVectorProperty(nameof(ChunkRecord.Embedding), typeof(ReadOnlyMemory<float>), dimensions)
                {
                    DistanceFunction = distanceFunction,
                },
            ],
        };
    }
}
