using System.Globalization;

namespace Koan.Data.Abstractions;

/// <summary>
/// A key-erased fluent accumulator for batched entity operations. Queue multiple adds, updates, and deletes,
/// then commit them in a single <see cref="Save"/> call.
/// </summary>
/// <typeparam name="TEntity">The entity type managed by this batch set.</typeparam>
public interface IBatchSet<TEntity>
{
    /// <summary>
    /// Guarantees this created native batch can promise before execution. The default is deliberately
    /// conservative so an old or sequential batch can never satisfy <see cref="BatchOptions.RequireAtomic"/>.
    /// </summary>
    BatchExecutionCapabilities ExecutionCapabilities => BatchExecutionCapabilities.None;

    /// <summary>Queues an insert for <paramref name="entity"/>.</summary>
    IBatchSet<TEntity> Add(TEntity entity);

    /// <summary>Queues an upsert for <paramref name="entity"/> (insert or replace by Id).</summary>
    IBatchSet<TEntity> Update(TEntity entity);

    /// <summary>
    /// Queues an update by loading the entity with <paramref name="id"/> and applying
    /// <paramref name="mutate"/> before saving. The load is deferred until <see cref="Save"/>.
    /// </summary>
    IBatchSet<TEntity> Update<TKey>(TKey id, Action<TEntity> mutate) where TKey : notnull;

    /// <summary>Queues a delete for the entity with <paramref name="id"/>.</summary>
    IBatchSet<TEntity> Delete<TKey>(TKey id) where TKey : notnull;

    /// <summary>Removes all queued operations without committing.</summary>
    IBatchSet<TEntity> Clear();

    /// <summary>
    /// Commits all queued operations to the store.
    /// </summary>
    /// <param name="options">Optional batch execution options (timeout, conflict strategy, etc.).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A <see cref="BatchResult"/> describing the operations and execution guarantee actually realized.</returns>
    Task<BatchResult> Save(BatchOptions? options = null, CancellationToken ct = default);
}

/// <summary>
/// A fluent accumulator for batched entity operations. Queue multiple adds, updates, and deletes,
/// then commit them in a single <see cref="IBatchSet{TEntity}.Save"/> call.
/// </summary>
/// <typeparam name="TEntity">The entity type managed by this batch set.</typeparam>
/// <typeparam name="TKey">The entity identifier type.</typeparam>
/// <remarks>
/// Atomicity and complete per-item outcomes are earned execution guarantees, not provider-family assumptions.
/// Callers request atomicity explicitly; the created native batch must qualify the seam before work and return a
/// matching receipt after dispatch. Use <see cref="BatchOptions.MaxItems"/> to state a finite application bound.
/// </remarks>
public interface IBatchSet<TEntity, TKey> : IBatchSet<TEntity>
{
    /// <summary>Queues an insert for <paramref name="entity"/>.</summary>
    new IBatchSet<TEntity, TKey> Add(TEntity entity);

    /// <summary>Queues an upsert for <paramref name="entity"/> (insert or replace by Id).</summary>
    new IBatchSet<TEntity, TKey> Update(TEntity entity);

    /// <summary>
    /// Queues an update by loading the entity with <paramref name="id"/> and applying
    /// <paramref name="mutate"/> before saving. The load is deferred until <see cref="IBatchSet{TEntity}.Save"/>.
    /// </summary>
    IBatchSet<TEntity, TKey> Update(TKey id, Action<TEntity> mutate);

    /// <summary>Queues a delete for the entity with <paramref name="id"/>.</summary>
    IBatchSet<TEntity, TKey> Delete(TKey id);

    /// <summary>Removes all queued operations without committing.</summary>
    new IBatchSet<TEntity, TKey> Clear();

    IBatchSet<TEntity> IBatchSet<TEntity>.Add(TEntity entity) => Add(entity);

    IBatchSet<TEntity> IBatchSet<TEntity>.Update(TEntity entity) => Update(entity);

    IBatchSet<TEntity> IBatchSet<TEntity>.Update<TK>(TK id, Action<TEntity> mutate)
        => Update(CoerceKey(id), mutate);

    IBatchSet<TEntity> IBatchSet<TEntity>.Delete<TK>(TK id)
        => Delete(CoerceKey(id));

    IBatchSet<TEntity> IBatchSet<TEntity>.Clear() => Clear();

    private static TKey CoerceKey<TK>(TK id) where TK : notnull
    {
        if (id is TKey typed) return typed;
        if (typeof(TKey) == typeof(long) && id is int i) return (TKey)(object)(long)i;
        if (typeof(TKey) == typeof(long) && id is short s) return (TKey)(object)(long)s;
        if (typeof(TKey) == typeof(long) && id is byte b) return (TKey)(object)(long)b;
        if (typeof(TKey) == typeof(int) && id is short s2) return (TKey)(object)(int)s2;
        if (typeof(TKey) == typeof(int) && id is byte b2) return (TKey)(object)(int)b2;
        if (typeof(TKey) == typeof(short) && id is byte b3) return (TKey)(object)(short)b3;
        if (typeof(TKey) == typeof(Guid) && id is string gs && Guid.TryParse(gs, out var parsedGuid)) return (TKey)(object)parsedGuid;
        if (typeof(TKey) == typeof(string)) return (TKey)(object)(id.ToString() ?? "");
        if (id is IConvertible && typeof(TKey).IsPrimitive)
        {
            return (TKey)Convert.ChangeType(id, typeof(TKey), CultureInfo.InvariantCulture);
        }

        throw new InvalidOperationException(
            $"Key of type '{typeof(TK).FullName}' cannot be coerced to '{typeof(TEntity).Name}' key type '{typeof(TKey).FullName}'.");
    }
}
