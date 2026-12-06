using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Executes scalar aggregates (Sum, Average, Min, Max) against an explicit container.</summary>
public interface IStoreAggregate<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    Task<object?> Aggregate(
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        ContainerName container,
        CancellationToken ct = default);
}
