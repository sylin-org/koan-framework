using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Writes a group of records to a single container.</summary>
public interface IBulkWrite<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    /// <summary>The largest supported group. Null means the store sets no limit.</summary>
    int? MaxItems { get; }

    Task WriteMany(IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records, ContainerName container, CancellationToken ct);
}
