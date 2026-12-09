namespace Koan.Data.Abstractions;

/// <summary>
/// A store's answer to one <see cref="QueryDefinition"/>, with the receipt Koan checks it against. The receipt carries only
/// what can expose a store that misreports its work (READ-WINDOW §3): the rows, whether the store applied the whole
/// filter it received, whether it applied the window it received (order, seek and take, as one unit), and the count work
/// it performed. Who judges the window is decided before the call, from the store's <see cref="Sorting.WindowSupport"/>
/// declaration, never read from a receipt.
/// </summary>
public sealed class RepositoryQueryResult<TEntity>
{
    /// <summary>Data-owned evidence attached after native counterpart execution.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [System.Text.Json.Serialization.JsonIgnore]
    [System.Runtime.Serialization.IgnoreDataMember]
    public IQueryReadEvidence? ReadEvidence { get; set; }

    /// <summary>Items returned by the adapter, in the window's order when it applied the window.</summary>
    public required IReadOnlyList<TEntity> Items { get; init; }

    /// <summary>True only when the provider applied the complete filter present in its query definition.</summary>
    public bool FilterHandled { get; init; }

    /// <summary>
    /// True when the store applied the window its definition carried, whole: the order, the seek and the take. A store
    /// receives a window only for an order it declared it judges, so a definition with a window and a receipt without it
    /// is a store that misreported its declaration; a receipt with it and a definition without one is a store that
    /// misreported its work.
    /// </summary>
    public bool WindowApplied { get; init; }

    /// <summary>
    /// Total cardinality of the unpaginated result when the query requested a count and the adapter
    /// supplied one; null when no count was requested or no total is available.
    /// </summary>
    public long? TotalCount { get; init; }

    /// <summary>True when <see cref="TotalCount"/> is approximate (e.g. from table stats).</summary>
    public bool IsEstimate { get; init; }

    /// <summary>The count work actually performed; <see cref="CountExecutionKind.None"/> when no total was produced.</summary>
    public CountExecutionKind CountExecution { get; init; }

    /// <summary>True when the adapter applied the requested <see cref="QueryDefinition.Select"/> projection natively.</summary>
    public bool ProjectionHandled { get; init; }
}
