using System.ComponentModel;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.KeyValue;

namespace Koan.Data.Core.Stores;

/// <summary>Evaluates one stored row with its managed values and Entity body under the same Filter semantics.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class StoredRecordFilter
{
    private static readonly IReadOnlyDictionary<string, object?> Empty =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    public static Func<StoredRecord<TEntity>, bool> Compile<TEntity>(Filter filter, bool exact = false)
        where TEntity : class
    {
        var matches = Build<TEntity>(filter, exact);
        return record => matches(record.Entity, record.Managed);
    }

    // The remaining key-value adapter uses the same filter until its envelope is removed in D5e.
    internal static Func<KvRecord<TEntity>, bool> CompileLegacy<TEntity>(Filter filter) where TEntity : class
    {
        var matches = Build<TEntity>(filter, exact: false);
        return record => matches(record.Entity, record.Managed);
    }

    private static Func<TEntity, IReadOnlyDictionary<string, object?>?, bool> Build<TEntity>(Filter filter, bool exact)
        where TEntity : class
    {
        switch (filter)
        {
            case AllOf all:
            {
                var operands = all.Operands.Select(operand => Build<TEntity>(operand, exact)).ToArray();
                return (entity, managed) =>
                {
                    foreach (var matches in operands)
                        if (!matches(entity, managed)) return false;
                    return true;
                };
            }
            case AnyOf any:
            {
                var operands = any.Operands.Select(operand => Build<TEntity>(operand, exact)).ToArray();
                return (entity, managed) =>
                {
                    foreach (var matches in operands)
                        if (matches(entity, managed)) return true;
                    return false;
                };
            }
            case Not not:
            {
                var matches = Build<TEntity>(not.Operand, exact);
                return (entity, managed) => !matches(entity, managed);
            }
            case FieldFilter field when IsManaged<TEntity>(field.Field):
            {
                var matches = DictionaryFilterEvaluator.Compile(field);
                return (_, managed) => matches(managed ?? Empty);
            }
            default:
            {
                var matches = exact
                    ? InMemoryFilterEvaluator.CompileConditional<TEntity>(filter)
                    : InMemoryFilterEvaluator.Compile<TEntity>(filter);
                return (entity, _) => matches(entity);
            }
        }
    }

    private static bool IsManaged<TEntity>(FieldPath field) where TEntity : class
    {
        if (field.Segments.Count != 1) return false;
        if (field.ManagedClrType is null && ManagedFieldRegistry.IsEmpty) return false;
        return FieldPathResolver.Resolve(typeof(TEntity), field).IsManaged;
    }
}
