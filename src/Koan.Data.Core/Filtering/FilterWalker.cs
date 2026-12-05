using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Naming;

namespace Koan.Data.Core.Filtering;

/// <summary>
/// Walks a <see cref="Filter"/> against an adapter's <see cref="IFilterSpelling{TNode}"/> (data §6):
/// splits pushable vs residual once via <see cref="FilterSplitter"/>, folds empty groups, splits scalar
/// <c>In</c>/<c>Nin</c> sets over <c>null</c>, converts typed CLR operand values via
/// <see cref="FilterValueConverter"/> (never pre-formatted text), and forwards residual clauses cleanly.
/// </summary>
public static class FilterWalker
{
    public static FilterWalkResult<TNode> Walk<TNode>(
        Filter? filter,
        IFilterSpelling<TNode> spelling,
        Type? entityType = null,
        Func<FieldPath, FieldName>? fieldName = null)
    {
        ArgumentNullException.ThrowIfNull(spelling);

        if (filter is null)
            return new FilterWalkResult<TNode>(default, null, MatchesAll: true);

        var split = entityType is null
            ? FilterSplitter.Split(filter, spelling.Support)
            : FilterSplitter.Split(filter, spelling.Support, entityType);

        if (split.Pushable is null)
            return new FilterWalkResult<TNode>(default, split.Residual);

        var residuals = new List<Filter>();
        if (split.Residual is not null) residuals.Add(split.Residual);

        var walked = WalkNode(split.Pushable, spelling, entityType, fieldName, residuals);
        var combinedResidual = residuals.Count switch
        {
            0 => null,
            1 => residuals[0],
            _ => Filter.All(residuals.ToArray())
        };

        return walked.State switch
        {
            WalkState.MatchAll => new FilterWalkResult<TNode>(default, combinedResidual, MatchesAll: combinedResidual is null),
            WalkState.MatchNone => new FilterWalkResult<TNode>(default, null, MatchesNone: true),
            _ => new FilterWalkResult<TNode>(walked.Node, combinedResidual)
        };
    }

    private static WalkOutcome<TNode> WalkNode<TNode>(
        Filter node,
        IFilterSpelling<TNode> spelling,
        Type? entityType,
        Func<FieldPath, FieldName>? fieldName,
        List<Filter> residuals)
    {
        switch (node)
        {
            case AllOf all:
            {
                if (all.Operands.Count == 0) return WalkOutcome<TNode>.MatchAll();
                var children = new List<TNode>(all.Operands.Count);
                foreach (var op in all.Operands)
                {
                    var child = WalkNode(op, spelling, entityType, fieldName, residuals);
                    if (child.State == WalkState.MatchNone) return WalkOutcome<TNode>.MatchNone();
                    if (child.State == WalkState.Node) children.Add(child.Node!);
                }
                return children.Count switch
                {
                    0 => WalkOutcome<TNode>.MatchAll(),
                    1 => WalkOutcome<TNode>.Of(children[0]),
                    _ => WalkOutcome<TNode>.Of(spelling.And(children))
                };
            }

            case AnyOf any:
            {
                if (any.Operands.Count == 0) return WalkOutcome<TNode>.MatchNone();
                var children = new List<TNode>(any.Operands.Count);
                foreach (var op in any.Operands)
                {
                    var child = WalkNode(op, spelling, entityType, fieldName, residuals);
                    if (child.State == WalkState.MatchAll) return WalkOutcome<TNode>.MatchAll();
                    if (child.State == WalkState.Node) children.Add(child.Node!);
                }
                return children.Count switch
                {
                    0 => WalkOutcome<TNode>.MatchNone(),
                    1 => WalkOutcome<TNode>.Of(children[0]),
                    _ => WalkOutcome<TNode>.Of(spelling.Or(children))
                };
            }

            case Not not:
            {
                if (not.Operand is FieldFilter { Operator: FilterOperator.In or FilterOperator.Nin } mem)
                {
                    var flipped = mem.Operator == FilterOperator.In ? FilterOperator.Nin : FilterOperator.In;
                    var resolved = entityType is null ? null : FieldPathResolver.Resolve(entityType, mem.Field);
                    if (spelling.Support.CanPush(flipped, resolved?.TargetsCollection ?? false))
                        return WalkLeaf(mem with { Operator = flipped }, spelling, entityType, fieldName, residuals);
                }

                var before = residuals.Count;
                var inner = WalkNode(not.Operand, spelling, entityType, fieldName, residuals);
                if (residuals.Count > before)
                {
                    residuals.RemoveRange(before, residuals.Count - before);
                    residuals.Add(not);
                    return WalkOutcome<TNode>.MatchAll();
                }

                return inner.State switch
                {
                    WalkState.MatchAll => WalkOutcome<TNode>.MatchNone(),
                    WalkState.MatchNone => WalkOutcome<TNode>.MatchAll(),
                    _ => WalkOutcome<TNode>.Of(spelling.Not(inner.Node!))
                };
            }

            case FieldFilter ff:
                return WalkLeaf(ff, spelling, entityType, fieldName, residuals);

            default:
                residuals.Add(node);
                return WalkOutcome<TNode>.MatchAll();
        }
    }

    private static WalkOutcome<TNode> WalkLeaf<TNode>(
        FieldFilter leaf,
        IFilterSpelling<TNode> spelling,
        Type? entityType,
        Func<FieldPath, FieldName>? fieldName,
        List<Filter> residuals)
    {
        var resolved = entityType is null ? null : FieldPathResolver.Resolve(entityType, leaf.Field);
        var path = resolved?.CanonicalPath ?? leaf.Field;
        var memberType = resolved is { } rf
            ? (rf.TargetsCollection ? rf.ElementType ?? rf.ComparableType : rf.ComparableType)
            : null;
        var storedName = fieldName is not null
            ? fieldName(path)
            : StorageNameGenerator.IssueFieldName(path.ToString());
        var field = new FilterField(path, storedName, memberType, resolved?.TargetsCollection ?? false);

        object? ConvertValue(object? raw)
            => memberType is null ? raw : FilterValueConverter.Convert(raw, memberType);

        switch (leaf.Operator)
        {
            case FilterOperator.In or FilterOperator.Nin:
                return WalkMembershipLeaf(leaf, field, ConvertValue, spelling, residuals);

            case FilterOperator.Eq:
                return WalkOutcome<TNode>.Of(spelling.Eq(field, ConvertValue(ScalarRaw(leaf.Value)), leaf.IgnoreCase));

            case FilterOperator.Ne:
                return WalkOutcome<TNode>.Of(spelling.Ne(field, ConvertValue(ScalarRaw(leaf.Value)), leaf.IgnoreCase));

            case FilterOperator.Gt:
                return WalkOutcome<TNode>.Of(spelling.Gt(field, ConvertValue(ScalarRaw(leaf.Value))));

            case FilterOperator.Gte:
                return WalkOutcome<TNode>.Of(spelling.Gte(field, ConvertValue(ScalarRaw(leaf.Value))));

            case FilterOperator.Lt:
                return WalkOutcome<TNode>.Of(spelling.Lt(field, ConvertValue(ScalarRaw(leaf.Value))));

            case FilterOperator.Lte:
                return WalkOutcome<TNode>.Of(spelling.Lte(field, ConvertValue(ScalarRaw(leaf.Value))));

            case FilterOperator.StartsWith:
                return WalkOutcome<TNode>.Of(spelling.StartsWith(field, StringRaw(leaf.Value), leaf.IgnoreCase));

            case FilterOperator.EndsWith:
                return WalkOutcome<TNode>.Of(spelling.EndsWith(field, StringRaw(leaf.Value), leaf.IgnoreCase));

            case FilterOperator.Contains:
                return WalkOutcome<TNode>.Of(spelling.Contains(field, StringRaw(leaf.Value), leaf.IgnoreCase));

            case FilterOperator.Exists:
                return WalkOutcome<TNode>.Of(spelling.Exists(field, BoolRaw(leaf.Value)));

            case FilterOperator.Has:
                return WalkOutcome<TNode>.Of(spelling.Has(field, ConvertValue(ScalarRaw(leaf.Value)), leaf.IgnoreCase));

            case FilterOperator.HasAny:
                return WalkOutcome<TNode>.Of(spelling.HasAny(field, SetRaw(leaf.Value).Select(ConvertValue).ToArray(), leaf.IgnoreCase));

            case FilterOperator.HasAll:
                return WalkOutcome<TNode>.Of(spelling.HasAll(field, SetRaw(leaf.Value).Select(ConvertValue).ToArray(), leaf.IgnoreCase));

            case FilterOperator.HasNone:
                return WalkOutcome<TNode>.Of(spelling.HasNone(field, SetRaw(leaf.Value).Select(ConvertValue).ToArray(), leaf.IgnoreCase));

            case FilterOperator.Size:
                return WalkOutcome<TNode>.Of(spelling.Size(field, Convert.ToInt32(ScalarRaw(leaf.Value))));

            case FilterOperator.HasContains:
                return WalkOutcome<TNode>.Of(spelling.HasContains(field, StringRaw(leaf.Value), leaf.IgnoreCase));

            default:
                residuals.Add(leaf);
                return WalkOutcome<TNode>.MatchAll();
        }
    }

    private static WalkOutcome<TNode> WalkMembershipLeaf<TNode>(
        FieldFilter leaf,
        FilterField field,
        Func<object?, object?> convert,
        IFilterSpelling<TNode> spelling,
        List<Filter> residuals)
    {
        var values = SetRaw(leaf.Value);
        if (values.Count == 0)
            return leaf.Operator == FilterOperator.In ? WalkOutcome<TNode>.MatchNone() : WalkOutcome<TNode>.MatchAll();

        var hasNull = false;
        var nonNull = new List<object>(values.Count);
        foreach (var raw in values)
        {
            if (raw is null)
            {
                hasNull = true;
                continue;
            }
            var converted = convert(raw);
            if (converted is null) hasNull = true;
            else nonNull.Add(converted);
        }

        var isIn = leaf.Operator == FilterOperator.In;
        if (!hasNull)
            return WalkOutcome<TNode>.Of(isIn ? spelling.In(field, nonNull, leaf.IgnoreCase) : spelling.Nin(field, nonNull, leaf.IgnoreCase));

        var nullOp = isIn ? FilterOperator.Eq : FilterOperator.Ne;
        if (!spelling.Support.CanPush(nullOp, field.TargetsCollection))
        {
            // Spelling lacks Eq/Ne needed to split null cleanly out of In/Nin; hand the leaf back to residual.
            residuals.Add(leaf);
            return WalkOutcome<TNode>.MatchAll();
        }

        var nullNode = isIn ? spelling.Eq(field, null, leaf.IgnoreCase) : spelling.Ne(field, null, leaf.IgnoreCase);
        if (nonNull.Count == 0) return WalkOutcome<TNode>.Of(nullNode);

        var setNode = isIn ? spelling.In(field, nonNull, leaf.IgnoreCase) : spelling.Nin(field, nonNull, leaf.IgnoreCase);
        return WalkOutcome<TNode>.Of(isIn ? spelling.Or([setNode, nullNode]) : spelling.And([setNode, nullNode]));
    }

    private static object? ScalarRaw(FilterValue value) => value switch
    {
        FilterValue.None => null,
        FilterValue.Scalar s => s.Value,
        _ => throw new InvalidOperationException($"Expected scalar filter value, found {value.GetType().Name}.")
    };

    private static IReadOnlyList<object?> SetRaw(FilterValue value) => value switch
    {
        FilterValue.None => Array.Empty<object?>(),
        FilterValue.Set s => s.Values,
        FilterValue.Scalar s => new[] { s.Value },
        _ => throw new InvalidOperationException($"Expected set filter value, found {value.GetType().Name}.")
    };

    private static string StringRaw(FilterValue value) => ScalarRaw(value)?.ToString() ?? "";

    private static bool BoolRaw(FilterValue value) => value switch
    {
        FilterValue.None => true,
        FilterValue.Scalar { Value: null } => true,
        FilterValue.Scalar s => s.Value is bool b ? b : Convert.ToBoolean(s.Value),
        _ => true
    };

    private enum WalkState { MatchAll, MatchNone, Node }

    private readonly record struct WalkOutcome<TNode>(WalkState State, TNode? Node)
    {
        public static WalkOutcome<TNode> MatchAll() => new(WalkState.MatchAll, default);
        public static WalkOutcome<TNode> MatchNone() => new(WalkState.MatchNone, default);
        public static WalkOutcome<TNode> Of(TNode node) => new(WalkState.Node, node);
    }
}
