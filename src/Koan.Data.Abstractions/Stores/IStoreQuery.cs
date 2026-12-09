using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sorting;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Executes structured filter/sort/page queries and counts against an explicit container.</summary>
public interface IStoreQuery<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    FilterSupport FilterSupport { get; }
    FilterExecutionProfile FilterExecution { get; }
    /// <summary>
    /// The orders this store judges, whole: the comparison (the order and a seek over its members) and the take with
    /// it. <see cref="Query"/> receives a window only for an order this declares, applies all of it, and reports
    /// <see cref="RepositoryQueryResult{TEntity}.WindowApplied"/>; any other order Koan judges over the store's
    /// filtered candidates.
    /// </summary>
    WindowSupport Window { get; }
    bool SupportsOptimizedCount => false;
    bool SupportsProjection => false;

    Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, ContainerName container, CancellationToken ct = default);
    Task<CountResult> Count(QueryDefinition query, ContainerName container, CancellationToken ct = default);
}
