using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>A single mutation dispatched through an atomic batch store boundary.</summary>
public sealed record AtomicBatchMutation<TEntity, TKey>(
    BatchOperation Operation,
    RecordKey<TKey> Key,
    StoredRecord<TEntity>? Record = null,
    Filter? Guard = null)
    where TEntity : class
    where TKey : notnull;

/// <summary>Commits a batch of mutations atomically within one container.</summary>
public interface IAtomicBatch<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    /// <summary>Whether <see cref="WriteAtomic"/> populates complete item-level outcomes.</summary>
    bool ReportsItemOutcomes => false;

    /// <summary>Commits every mutation in <paramref name="mutations"/> atomically.</summary>
    Task<BatchResult> WriteAtomic(
        IReadOnlyList<AtomicBatchMutation<TEntity, TKey>> mutations,
        ContainerName container,
        CancellationToken ct = default);
}
