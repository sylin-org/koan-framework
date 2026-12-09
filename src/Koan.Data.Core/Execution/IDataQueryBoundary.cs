using Koan.Data.Abstractions;
using Koan.Data.Core.Pipeline.Reads;

namespace Koan.Data.Core.Execution;

/// <summary>
/// The one executor of an Entity read (card RW4): the continuation machine running the read plan (READ-WINDOW §3). Every read
/// verb (list, numbered and keyset page, top, stream, count) is answered here, and nowhere else decides where a filter,
/// the comparison or the take runs. The Entity pipeline implements it over its store; a variant view implements it over
/// its root's, with the variant's membership as a Koan-only predicate (R86).
/// </summary>
internal interface IDataQueryBoundary<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    /// <summary>A list, a numbered or keyset page, or a top read, answered whole; <paramref name="admit"/> is a Koan-only
    /// predicate applied after the cut, with the caller's filter.</summary>
    Task<WindowRead<TEntity>> Read(WindowRequest request, Func<TEntity, bool>? admit = null, CancellationToken ct = default);

    /// <summary>A stream: store batches continued by seek where the store judges the order, or one read otherwise.
    /// <paramref name="enter"/> restores the caller's context around each store call and each row it hands out;
    /// <paramref name="planned"/> hears the plan once, before the first row.</summary>
    IAsyncEnumerable<TEntity> Stream(
        QueryDefinition query,
        int? batchSize,
        Func<IDisposable>? enter = null,
        Func<TEntity, bool>? admit = null,
        Action<ReadPlan>? planned = null,
        CancellationToken ct = default);

    /// <summary>The count terminal: the store counts what it can filter whole, Koan counts the rest.</summary>
    Task<CountResult> Count(QueryDefinition query, Func<TEntity, bool>? admit, CancellationToken ct = default);

    IAsyncEnumerable<TEntity> UnorderedStream(QueryDefinition query, CancellationToken ct = default);

    Task MaterializeVisible(
        IReadOnlyList<TEntity> entities,
        CancellationToken ct = default);

    ValueTask MaterializeVisible(
        TEntity entity,
        CancellationToken ct = default);
}
