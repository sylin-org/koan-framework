using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Writes a group of records to a single container.</summary>
public interface IBulkWrite<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    /// <summary>The largest supported group. Null means the store sets no limit.</summary>
    int? MaxItems { get; }

    /// <summary>Whether the store reports individual outcomes for each item in the bulk write.</summary>
    bool ReportsItemOutcomes => false;

    Task WriteMany(IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records, ContainerName container, CancellationToken ct);

    /// <summary>Atomically writes records guarded by <paramref name="guard"/>, or returns null when unsupported.</summary>
    Task? WriteMany(IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records, Filter guard, ContainerName container, CancellationToken ct) => null;
}
