using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Abstractions;

public enum ScalarAggregateKind
{
    Sum = 0,
    Average = 1,
    Min = 2,
    Max = 3
}

public interface IAggregateRepository<TEntity, TKey>
    where TEntity : IEntity<TKey>
    where TKey : notnull
{
    Task<object?> Aggregate(
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        CancellationToken ct = default);
}
