using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Reads a group of keys from a single container in one store operation.</summary>
public interface IBulkRead<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    /// <summary>The largest supported key group. Null means the store sets no limit.</summary>
    int? MaxKeys => null;

    /// <summary>Reads each key in order, returning <c>null</c> at missing positions.</summary>
    Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct = default);
}
