using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Executes provider-native raw queries and counts against an explicit container.</summary>
public interface IRawStoreQuery<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    Task<RepositoryQueryResult<TEntity>> QueryRaw(
        string query,
        object? parameters,
        QueryDefinition shaping,
        ContainerName container,
        CancellationToken ct = default);

    Task<CountResult> CountRaw(
        string query,
        object? parameters,
        ContainerName container,
        CancellationToken ct = default);
}
