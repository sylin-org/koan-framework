using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Executes structured filter/sort/page queries and counts against an explicit container.</summary>
public interface IStoreQuery<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    FilterSupport FilterSupport { get; }
    FilterExecutionProfile FilterExecution { get; }
    bool SupportsBoundedPaging => false;
    bool SupportsOptimizedCount => false;
    bool SupportsProjection => false;

    Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, ContainerName container, CancellationToken ct = default);
    Task<CountResult> Count(QueryDefinition query, ContainerName container, CancellationToken ct = default);
}
