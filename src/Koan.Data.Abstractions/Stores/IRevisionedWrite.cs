using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>A stored record paired with its store-issued optimistic revision token.</summary>
public readonly record struct RevisionedRecord<TEntity>(StoredRecord<TEntity> Record, string Revision)
    where TEntity : class;

/// <summary>Reads, conditionally replaces, and conditionally removes records using an opaque store revision.</summary>
public interface IRevisionedWrite<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    /// <summary>Reads the stored record and its current revision token, or null when absent.</summary>
    Task<RevisionedRecord<TEntity>?> ReadWithRevision(
        RecordKey<TKey> key,
        ContainerName container,
        CancellationToken ct = default);

    /// <summary>Replaces the stored record only if its current revision equals <paramref name="expectedRevision"/>.</summary>
    Task<bool> ReplaceIfRevision(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default);

    /// <summary>Removes the stored record only if its current revision equals <paramref name="expectedRevision"/>.</summary>
    Task<bool> RemoveIfRevision(
        RecordKey<TKey> key,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default);
}
