using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Filtering;

/// <summary>One resolved filter target field handed to an <see cref="IFilterSpelling{TNode}"/>.</summary>
/// <param name="Path">Logical filter path.</param>
/// <param name="StoredName">Issued stored field name.</param>
/// <param name="MemberType">Comparable leaf/element CLR type when schema-bound, or null for schemaless filters.</param>
/// <param name="TargetsCollection">Whether the path resolves to a collection member.</param>
public readonly record struct FilterField(
    FieldPath Path,
    FieldName StoredName,
    Type? MemberType,
    bool TargetsCollection);

/// <summary>
/// Adapter spelling for <c>FilterWalker</c>: one method per supported leaf operator plus combinators,
/// receiving typed CLR operand values (never pre-formatted text).
/// </summary>
public interface IFilterSpelling<TNode>
{
    /// <summary>Pushdown operator and feature support declared by this spelling.</summary>
    FilterSupport Support { get; }

    TNode And(IReadOnlyList<TNode> operands);
    TNode Or(IReadOnlyList<TNode> operands);
    TNode Not(TNode operand);

    TNode Eq(FilterField field, object? value, bool ignoreCase) => throw Unsupported(FilterOperator.Eq, field);
    TNode Ne(FilterField field, object? value, bool ignoreCase) => throw Unsupported(FilterOperator.Ne, field);
    TNode Gt(FilterField field, object? value) => throw Unsupported(FilterOperator.Gt, field);
    TNode Gte(FilterField field, object? value) => throw Unsupported(FilterOperator.Gte, field);
    TNode Lt(FilterField field, object? value) => throw Unsupported(FilterOperator.Lt, field);
    TNode Lte(FilterField field, object? value) => throw Unsupported(FilterOperator.Lte, field);

    TNode In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => throw Unsupported(FilterOperator.In, field);
    TNode Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => throw Unsupported(FilterOperator.Nin, field);

    TNode StartsWith(FilterField field, string value, bool ignoreCase) => throw Unsupported(FilterOperator.StartsWith, field);
    TNode EndsWith(FilterField field, string value, bool ignoreCase) => throw Unsupported(FilterOperator.EndsWith, field);
    TNode Contains(FilterField field, string value, bool ignoreCase) => throw Unsupported(FilterOperator.Contains, field);

    TNode Exists(FilterField field, bool exists) => throw Unsupported(FilterOperator.Exists, field);

    TNode Has(FilterField field, object? value, bool ignoreCase) => throw Unsupported(FilterOperator.Has, field);
    TNode HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => throw Unsupported(FilterOperator.HasAny, field);
    TNode HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => throw Unsupported(FilterOperator.HasAll, field);
    TNode HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => throw Unsupported(FilterOperator.HasNone, field);
    TNode Size(FilterField field, int size) => throw Unsupported(FilterOperator.Size, field);
    TNode HasContains(FilterField field, string value, bool ignoreCase) => throw Unsupported(FilterOperator.HasContains, field);

    private NotSupportedException Unsupported(FilterOperator op, FilterField field)
        => new($"Spelling '{GetType().Name}' does not support operator '{op}' on '{field.Path}'.");
}
