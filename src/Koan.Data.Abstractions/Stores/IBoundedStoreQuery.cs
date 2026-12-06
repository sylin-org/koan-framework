using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Executes provider-bounded candidate queries against an explicit container.</summary>
public interface IBoundedStoreQuery<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        QueryDefinition query,
        int maxCandidates,
        ContainerName container,
        CancellationToken ct = default);
}
