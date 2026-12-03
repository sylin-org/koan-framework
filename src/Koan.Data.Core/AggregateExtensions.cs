using Koan.Data.Abstractions;
using Koan.Data.Core.Model;

namespace Koan.Data.Core;

/// <summary>
/// High-level convenience extensions for entity collections, batches, and explicit-key helpers.
/// </summary>
public static class AggregateExtensions
{
    /// <summary>Explicit key-typed upsert helper when calling with explicit &lt;TEntity, TKey&gt; type arguments.</summary>
    public static Task<TEntity> Upsert<TEntity, TKey>(this TEntity model, CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => Data<TEntity, TKey>.Upsert(model, ct);

    /// <summary>Explicit key-typed partitioned upsert helper when calling with explicit &lt;TEntity, TKey&gt; type arguments.</summary>
    public static Task<TEntity> Upsert<TEntity, TKey>(this TEntity model, string partition, CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => Data<TEntity, TKey>.Upsert(model, partition, ct);

    /// <summary>Upsert and return only the identifier (generic key).</summary>
    public static async Task<TKey> UpsertId<TEntity, TKey>(this TEntity model, CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => (await Data<TEntity, TKey>.Upsert(model, ct).ConfigureAwait(false)).Id;

    /// <summary>Upsert and return only the identifier (string key convenience).</summary>
    public static Task<string> UpsertId<TEntity>(this TEntity model, CancellationToken ct = default)
        where TEntity : class, IEntity<string>
        => model.UpsertId<TEntity, string>(ct);

    /// <summary>Bulk upsert a collection; providers may optimize to native bulk operations.</summary>
    public static Task<int> Save<TEntity>(this IEnumerable<TEntity> models, CancellationToken ct = default)
        where TEntity : class, IEntity
        => EntityOperations<TEntity>.Current.UpsertMany(models, ct);

    /// <summary>Bulk upsert into a specific logical partition.</summary>
    public static Task<int> Save<TEntity>(this IEnumerable<TEntity> models, string partition, CancellationToken ct = default)
        where TEntity : class, IEntity
        => EntityOperations<TEntity>.Current.UpsertMany(models, partition, ct);

    /// <summary>Bulk remove a collection by projecting ids.</summary>
    public static Task<int> Remove<TEntity>(this IEnumerable<TEntity> models, CancellationToken ct = default)
        where TEntity : class, IEntity
        => EntityOperations<TEntity>.Current.RemoveEntities(models, ct);

    /// <summary>
    /// Replace the entire partition with the provided models: delete all then upsert.
    /// Intended for dev/test seeding and idempotent resets; avoid on large datasets.
    /// </summary>
    public static Task<int> SaveReplacing<TEntity>(this IEnumerable<TEntity> models, CancellationToken ct = default)
        where TEntity : class, IEntity
        => EntityOperations<TEntity>.Current.SaveReplacing(models, ct);

    /// <summary>Convert a collection to a pre-filled batch by queuing add operations.</summary>
    public static IBatchSet<TEntity> AsBatch<TEntity>(this IEnumerable<TEntity> models)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(models);
        var batch = EntityOperations<TEntity>.Current.Batch();
        foreach (var m in models) batch.Add(m);
        return batch;
    }

    /// <summary>Add many entities to an existing key-erased batch for fluent composition.</summary>
    public static IBatchSet<TEntity> AddRange<TEntity>(this IBatchSet<TEntity> batch, IEnumerable<TEntity> models)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(models);
        foreach (var m in models) batch.Add(m);
        return batch;
    }

    /// <summary>Add many entities to an existing key-typed batch for fluent composition.</summary>
    public static IBatchSet<TEntity, TKey> AddRange<TEntity, TKey>(this IBatchSet<TEntity, TKey> batch, IEnumerable<TEntity> models)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(models);
        foreach (var m in models) batch.Add(m);
        return batch;
    }
}
