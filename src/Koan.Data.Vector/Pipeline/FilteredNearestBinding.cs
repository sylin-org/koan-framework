using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Filtering;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Tools;

namespace Koan.Data.Vector.Pipeline;

/// <summary>
/// Internal marker identifying rebuilt <see cref="VectorPipeline{TEntity, TKey}"/> instances so facades avoid
/// legacy <c>VectorCaps.Describe</c> checks on the rebuilt execution path.
/// </summary>
internal interface IVectorPipelineRepository
{
}

internal readonly record struct FilteredWalkPlan(
    object? NativeFilter,
    bool HasNativeFilter,
    Filter? Residual,
    bool MatchesAll,
    bool MatchesNone);

internal interface IFilteredNearestAdapter
{
    FilterSupport Support { get; }

    FilteredWalkPlan Walk(
        Filter? filter,
        IndexedValueForm valueForm,
        Func<FieldPath, FieldName>? fieldName = null);

    Task<IReadOnlyList<NativeHit>> Nearest(
        NearestRequest request,
        object nativeFilter,
        VectorSpace space,
        CancellationToken ct);

    Task<long?> Clear(
        VectorSpace space,
        object nativeScope,
        CancellationToken ct);
}

internal sealed class FilteredNearestAdapterFactory : IFilteredNearestVisitor<IFilteredNearestAdapter>
{
    public static readonly FilteredNearestAdapterFactory Instance = new();

    private FilteredNearestAdapterFactory()
    {
    }

    public IFilteredNearestAdapter Visit<TNode>(IFilteredNearest<TNode> filtered)
        => new FilteredNearestAdapter<TNode>(filtered);

    private sealed class FilteredNearestAdapter<TNode>(IFilteredNearest<TNode> filtered) : IFilteredNearestAdapter
    {
        public FilterSupport Support => filtered.Support;

        public FilteredWalkPlan Walk(
            Filter? filter,
            IndexedValueForm valueForm,
            Func<FieldPath, FieldName>? fieldName = null)
        {
            IFilterSpelling<TNode> spelling = valueForm == IndexedValueForm.Native
                ? filtered
                : new CanonicalFilterSpelling<TNode>(filtered, valueForm);

            var walk = FilterWalker.Walk(filter, spelling, entityType: null, fieldName: fieldName);
            var hasNative = !walk.MatchesAll &&
                            !walk.MatchesNone &&
                            walk.Node is not null &&
                            (!typeof(TNode).IsValueType || !EqualityComparer<TNode>.Default.Equals(walk.Node, default!));

            return new FilteredWalkPlan(
                hasNative ? walk.Node : null,
                hasNative,
                walk.Residual,
                walk.MatchesAll,
                walk.MatchesNone);
        }

        public Task<IReadOnlyList<NativeHit>> Nearest(
            NearestRequest request,
            object nativeFilter,
            VectorSpace space,
            CancellationToken ct)
            => filtered.Nearest(request, (TNode)nativeFilter, space, ct);

        public Task<long?> Clear(
            VectorSpace space,
            object nativeScope,
            CancellationToken ct)
            => filtered.Clear(space, (TNode)nativeScope, ct);
    }

    private sealed class CanonicalFilterSpelling<TNode>(
        IFilterSpelling<TNode> inner,
        IndexedValueForm valueForm) : IFilterSpelling<TNode>
    {
        public FilterSupport Support => inner.Support;

        public TNode And(IReadOnlyList<TNode> operands) => inner.And(operands);

        public TNode Or(IReadOnlyList<TNode> operands) => inner.Or(operands);

        public TNode Not(TNode operand) => inner.Not(operand);

        public TNode Eq(FilterField field, object? value, bool ignoreCase)
            => inner.Eq(field, Convert(value), ignoreCase);

        public TNode Ne(FilterField field, object? value, bool ignoreCase)
            => inner.Ne(field, Convert(value), ignoreCase);

        public TNode Gt(FilterField field, object? value)
            => inner.Gt(field, Convert(value));

        public TNode Gte(FilterField field, object? value)
            => inner.Gte(field, Convert(value));

        public TNode Lt(FilterField field, object? value)
            => inner.Lt(field, Convert(value));

        public TNode Lte(FilterField field, object? value)
            => inner.Lte(field, Convert(value));

        public TNode In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
            => inner.In(field, ConvertNonNullSet(values), ignoreCase);

        public TNode Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
            => inner.Nin(field, ConvertNonNullSet(values), ignoreCase);

        public TNode StartsWith(FilterField field, string value, bool ignoreCase)
            => inner.StartsWith(field, value, ignoreCase);

        public TNode EndsWith(FilterField field, string value, bool ignoreCase)
            => inner.EndsWith(field, value, ignoreCase);

        public TNode Contains(FilterField field, string value, bool ignoreCase)
            => inner.Contains(field, value, ignoreCase);

        public TNode Exists(FilterField field, bool exists)
            => inner.Exists(field, exists);

        public TNode Has(FilterField field, object? value, bool ignoreCase)
            => inner.Has(field, Convert(value), ignoreCase);

        public TNode HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
            => inner.HasAny(field, ConvertNullableSet(values), ignoreCase);

        public TNode HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
            => inner.HasAll(field, ConvertNullableSet(values), ignoreCase);

        public TNode HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
            => inner.HasNone(field, ConvertNullableSet(values), ignoreCase);

        public TNode Size(FilterField field, int size)
            => inner.Size(field, size);

        public TNode HasContains(FilterField field, string value, bool ignoreCase)
            => inner.HasContains(field, value, ignoreCase);

        private object? Convert(object? value) => VectorCanonicalValues.ToIndexedValue(value, valueForm);

        private object[] ConvertNonNullSet(IReadOnlyList<object> values)
        {
            var converted = new object[values.Count];
            for (var i = 0; i < values.Count; i++)
                converted[i] = VectorCanonicalValues.ToIndexedValue(values[i], valueForm)!;
            return converted;
        }

        private object?[] ConvertNullableSet(IReadOnlyList<object?> values)
        {
            var converted = new object?[values.Count];
            for (var i = 0; i < values.Count; i++)
                converted[i] = VectorCanonicalValues.ToIndexedValue(values[i], valueForm);
            return converted;
        }
    }
}
