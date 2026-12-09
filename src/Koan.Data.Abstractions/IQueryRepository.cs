using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Abstractions;

/// <summary>
/// The single repository query contract — an adapter is a <b>translator + executor</b>, never a
/// query orchestrator. Replaces the former <c>ILinqQueryRepository</c> /
/// <c>ILinqQueryRepositoryWithOptions</c> / <c>IStringQueryRepository(WithOptions)</c> family and
/// the untyped <c>object?</c> slot.
///
/// CONTRACT (DATA-XXXX): the framework's read plan splits the caller's filter
/// against this adapter's declared <see cref="FilterSupport"/> and invokes <see cref="Query"/>
/// with a <see cref="QueryDefinition"/> whose <c>Filter</c> contains <b>only nodes this adapter
/// declared pushable</b>. The adapter therefore translates the WHOLE filter it receives — it never
/// computes a residual, never splits, never falls back. For a materialized result, Koan
/// evaluates the residual, judges any window the store declined, and paginates afterward; it strips provider
/// pagination when a residual exists because paginating a partially filtered final result is wrong.
/// For DATA-0107 provider-bounded streaming, Koan instead pages the pushable candidate set,
/// evaluates the residual pointwise, and continues across empty output pages. That distinct mode
/// requires provider-handled pagination and total ordering before it yields any candidate.
///
/// The read window (order, seek and take) is one axis (READ-WINDOW §3). The store declares per order, through
/// <c>IStoreQuery.Window</c>, whether it judges that order; Koan sends the window only for an order the
/// store declared, the store applies the order, the seek and the take whole and reports <c>WindowApplied</c>, and Koan
/// judges every window the store declined. There is no per-axis sort or page report. The adapter also reports the
/// filter, any projection, and <c>TotalCount</c> when the query explicitly requests a <see cref="CountStrategy"/>.
/// A null count strategy means no total was requested; adapters must not add count work merely because a page was
/// requested. The coordinator validates the receipt against what it sent; a false report is a contract failure.
/// </summary>
public interface IQueryRepository<TEntity, TKey>
    where TEntity : IEntity<TKey>
    where TKey : notnull
{
    /// <summary>Whether structured querying is active on this repository instance.</summary>
    bool SupportsQuery => true;

    /// <summary>The filter operators and shapes pushed to the underlying store.</summary>
    FilterSupport FilterSupport => FilterSupport.None;

    /// <summary>Physical filter execution posture of this repository.</summary>
    Capabilities.FilterExecutionProfile FilterExecution => new(Capabilities.FilterExecutionKind.Native);

    /// <summary>Whether the repository applies bounded candidate paging with total ordering natively.</summary>
    bool SupportsBoundedPaging => false;

    /// <summary>Whether the repository exposes a fast (approximate-allowed) count.</summary>
    bool SupportsFastCount => false;

    /// <summary>Whether the repository exposes an optimized exact count.</summary>
    bool SupportsOptimizedCount => false;

    /// <summary>Whether the repository applies <see cref="QueryDefinition.Select"/> projections natively.</summary>
    bool SupportsProjection => false;

    /// <summary>Execute a query whose filter is guaranteed pushable per the adapter's declared
    /// <see cref="FilterSupport"/>; apply any window it carries whole and report it with <c>WindowApplied</c>.</summary>
    Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, CancellationToken ct = default);

    /// <summary>Count matching entities for a guaranteed-pushable filter + count strategy (no materialization).</summary>
    Task<CountResult> Count(QueryDefinition query, CancellationToken ct = default);
}
