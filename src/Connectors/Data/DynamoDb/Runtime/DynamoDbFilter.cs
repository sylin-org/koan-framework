using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// Evaluates a normalized <see cref="Filter"/> against scanned records. Entity paths go through the
/// framework's <see cref="InMemoryFilterEvaluator"/> (the oracle itself, so convergence is by construction);
/// framework-managed fields are read from the values the stored document carried, through
/// <see cref="DictionaryFilterEvaluator"/>, because they are not Entity members. Same shape as the Redis
/// key/value exemplar.
/// </summary>
internal static class DynamoDbFilter
{
    private static readonly IReadOnlyDictionary<string, object?> Empty =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    internal static Func<DynamoDbRecord<TEntity>, bool> Compile<TEntity>(Filter filter) where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(filter);
        return Build<TEntity>(filter);
    }

    private static Func<DynamoDbRecord<TEntity>, bool> Build<TEntity>(Filter filter) where TEntity : class => filter switch
    {
        AllOf all => All(all.Operands.Select(Build<TEntity>).ToArray()),
        AnyOf any => Any(any.Operands.Select(Build<TEntity>).ToArray()),
        Not not => Negate(Build<TEntity>(not.Operand)),
        FieldFilter field when Managed<TEntity>(field.Field) => ManagedPredicate<TEntity>(field),
        _ => EntityPredicate<TEntity>(filter)
    };

    private static Func<DynamoDbRecord<TEntity>, bool> All<TEntity>(Func<DynamoDbRecord<TEntity>, bool>[] predicates) =>
        record => predicates.All(predicate => predicate(record));

    private static Func<DynamoDbRecord<TEntity>, bool> Any<TEntity>(Func<DynamoDbRecord<TEntity>, bool>[] predicates) =>
        record => predicates.Any(predicate => predicate(record));

    private static Func<DynamoDbRecord<TEntity>, bool> Negate<TEntity>(Func<DynamoDbRecord<TEntity>, bool> predicate) =>
        record => !predicate(record);

    private static Func<DynamoDbRecord<TEntity>, bool> ManagedPredicate<TEntity>(FieldFilter field)
    {
        var predicate = DictionaryFilterEvaluator.Compile(field);
        return record => predicate(record.Managed ?? Empty);
    }

    private static Func<DynamoDbRecord<TEntity>, bool> EntityPredicate<TEntity>(Filter filter)
    {
        var predicate = InMemoryFilterEvaluator.Compile<TEntity>(filter);
        return record => predicate(record.Entity);
    }

    private static bool Managed<TEntity>(FieldPath path)
    {
        if (path.Segments.Count != 1) return false;
        if (path.ManagedClrType is null && ManagedFieldRegistry.IsEmpty) return false;
        return FieldPathResolver.Resolve(typeof(TEntity), path).IsManaged;
    }
}
