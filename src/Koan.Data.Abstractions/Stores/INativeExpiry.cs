using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Writes a record while honouring its expiry instant natively in the store.</summary>
public interface INativeExpiry<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    /// <summary>Writes <paramref name="record"/> to <paramref name="container"/> with store-native expiration.</summary>
    Task WriteExpiring(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        ContainerName container,
        CancellationToken ct = default);
}
