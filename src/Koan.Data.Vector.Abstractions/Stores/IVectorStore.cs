namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>
/// Rebuilt vector adapter store contract (vector §2, ARCH-0151). The store accepts issued <see cref="StorageId"/>s and
/// <see cref="VectorSpace"/>s and returns native scores without knowing Top, MinimumSimilarity, or scope semantics.
/// </summary>
public interface IVectorStore<TKey> where TKey : notnull
{
    double ToCanonical(VectorMetric metric, double nativeScore);

    Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct);

    Task<IReadOnlyList<StoredVector?>> Read(IReadOnlyList<StorageId> ids, VectorSpace space, bool withEmbedding, CancellationToken ct);

    Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct);

    Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct);

    Task<long?> Clear(VectorSpace space, CancellationToken ct);
}
