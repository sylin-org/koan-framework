using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;

namespace Koan.Data.Core.Stores;

/// <summary>
/// Shared optimistic revision-retry loop for conditional mutations and guarded scoped writes
/// over <see cref="IRevisionedWrite{TEntity, TKey}"/> (data §6, Revision retry).
/// </summary>
public static class RevisionRetry
{
    public const int DefaultMaxAttempts = 5;

    /// <summary>
    /// Reads the stored record with its revision token, checks <paramref name="guard"/> against the observed
    /// record, and conditionally replaces using the revision token, retrying conflicts up to <paramref name="maxAttempts"/>.
    /// </summary>
    public static async Task<bool> ReplaceConditional<TEntity, TKey>(
        IRevisionedWrite<TEntity, TKey> store,
        RecordKey<TKey> key,
        StoredRecord<TEntity> candidate,
        Filter guard,
        ContainerName container,
        int maxAttempts = DefaultMaxAttempts,
        CancellationToken ct = default)
        where TEntity : class
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);

        var match = StoredRecordFilter.Compile<TEntity>(guard, exact: true);
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (await store.ReadWithRevision(key, container, ct).ConfigureAwait(false) is not { } observed)
                return false;
            if (!match(observed.Record))
                return false;
            if (await store.ReplaceIfRevision(key, candidate, observed.Revision, container, ct).ConfigureAwait(false))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Reads the stored record with its revision token, checks <paramref name="guard"/> against the observed
    /// record, and conditionally deletes using the revision token, retrying conflicts up to <paramref name="maxAttempts"/>.
    /// </summary>
    public static async Task<bool> RemoveConditional<TEntity, TKey>(
        IRevisionedWrite<TEntity, TKey> store,
        RecordKey<TKey> key,
        Filter guard,
        ContainerName container,
        int maxAttempts = DefaultMaxAttempts,
        CancellationToken ct = default)
        where TEntity : class
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);

        var match = StoredRecordFilter.Compile<TEntity>(guard);
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (await store.ReadWithRevision(key, container, ct).ConfigureAwait(false) is not { } observed)
                return false;
            if (!match(observed.Record))
                return false;
            if (await store.RemoveIfRevision(key, observed.Revision, container, ct).ConfigureAwait(false))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Executes a scope-guarded upsert over <see cref="IRevisionedWrite{TEntity, TKey}"/>: verifies existing rows match
    /// <paramref name="scopeValues"/> (throwing <see cref="CrossScopeWriteException"/> on mismatch) and swaps atomically
    /// by revision, or inserts when absent.
    /// </summary>
    public static async Task WriteScoped<TEntity, TKey>(
        IRevisionedWrite<TEntity, TKey> store,
        IInsertOnly<TEntity, TKey>? insert,
        Func<Task> fallbackWrite,
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        ContainerName container,
        IReadOnlyDictionary<string, object?> scopeValues,
        int maxAttempts = DefaultMaxAttempts,
        CancellationToken ct = default)
        where TEntity : class
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(fallbackWrite);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(scopeValues);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var observed = await store.ReadWithRevision(key, container, ct).ConfigureAwait(false);
            if (observed is { } existing)
            {
                AssertOwned<TEntity>(existing.Record, scopeValues);
                if (await store.ReplaceIfRevision(key, record, existing.Revision, container, ct).ConfigureAwait(false))
                    return;
            }
            else if (insert is not null)
            {
                if (await insert.Insert(key, record, container, ct).ConfigureAwait(false))
                    return;
            }
            else
            {
                await fallbackWrite().ConfigureAwait(false);
                return;
            }
        }

        throw new InvalidOperationException(
            $"Scoped write for '{typeof(TEntity).Name}' key '{key.Text}' did not complete after {maxAttempts} attempts due to concurrent mutations.");
    }

    internal static void AssertOwned<TEntity>(StoredRecord<TEntity> existing, IReadOnlyDictionary<string, object?> values)
        where TEntity : class
    {
        foreach (var (name, required) in values)
        {
            var actual = existing.Managed is { } managed && managed.TryGetValue(name, out var value) ? value : null;
            if (!Equals(actual, required)) throw new CrossScopeWriteException(typeof(TEntity).Name);
        }
    }
}
