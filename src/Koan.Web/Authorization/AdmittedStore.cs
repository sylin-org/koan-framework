using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Web.Authorization;

/// <summary>The key-typed reads and writes behind <see cref="Admitted{TEntity}"/>. Every bound it receives is the
/// admission's; it composes nothing itself.</summary>
internal interface IAdmittedStore<TEntity>
    where TEntity : class
{
    Task<TEntity?> Get(object id, Filter? bound, CancellationToken ct);

    Task<TEntity?> Stored(TEntity model, CancellationToken ct);

    Task<IReadOnlyList<TEntity>> Query(QueryDefinition query, CancellationToken ct);

    Task<long> Count(QueryDefinition query, CancellationToken ct);

    Task<bool> Contains(TEntity row, Filter bound, CancellationToken ct);

    Task<TEntity> Upsert(TEntity model, CancellationToken ct);

    Task<bool> Remove(object id, Filter? bound, CancellationToken ct);
}

/// <summary>Reached through the Entity's generated operations (ARCH-0150), so a value-type key has native code under
/// NativeAOT; no generic type is closed over the key at run time.</summary>
internal sealed class AdmittedStore<TEntity, TKey> : IAdmittedStore<TEntity>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    public static readonly AdmittedStore<TEntity, TKey> Instance = new();

    private AdmittedStore() { }

    private static TKey Key(object id)
        => id is TKey typed ? typed : (TKey)EntityDescriptor.For<TEntity>().CoerceKey(id);

    private static object? IdOf(TEntity row) => EntityDescriptor.For<TEntity>().GetId(row);

    private static bool IsUnset(object? id)
        => id is null || (id is TKey key && EqualityComparer<TKey>.Default.Equals(key, default!)) || id is "";

    private static async Task<TEntity?> Within(TKey key, Filter bound, CancellationToken ct)
    {
        // One read, whatever the bound holds: the read executor places it (the store applies what it can, Koan the rest).
        var rows = await Data<TEntity, TKey>.All(QueryDefinition.All.Where(
            Filter.And(Filter.Eq(nameof(IEntity<TKey>.Id), key), bound)), ct).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    public Task<TEntity?> Get(object id, Filter? bound, CancellationToken ct)
        => bound is null ? Data<TEntity, TKey>.Get(Key(id), ct) : Within(Key(id), bound, ct);

    public async Task<TEntity?> Stored(TEntity model, CancellationToken ct)
    {
        var id = IdOf(model);
        return IsUnset(id) ? null : await Data<TEntity, TKey>.Get(Key(id!), ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TEntity>> Query(QueryDefinition query, CancellationToken ct)
        => Data<TEntity, TKey>.All(query, ct);

    public Task<long> Count(QueryDefinition query, CancellationToken ct)
        => Data<TEntity, TKey>.Count(query, ct);

    public async Task<bool> Contains(TEntity row, Filter bound, CancellationToken ct)
    {
        var id = IdOf(row);
        return !IsUnset(id) && await Within(Key(id!), bound, ct).ConfigureAwait(false) is not null;
    }

    public Task<TEntity> Upsert(TEntity model, CancellationToken ct)
        => Data<TEntity, TKey>.Upsert(model, ct);

    public async Task<bool> Remove(object id, Filter? bound, CancellationToken ct)
    {
        var key = Key(id);
        if (bound is not null && await Within(key, bound, ct).ConfigureAwait(false) is null) return false;
        return await Data<TEntity, TKey>.Delete(key, ct).ConfigureAwait(false);
    }
}
