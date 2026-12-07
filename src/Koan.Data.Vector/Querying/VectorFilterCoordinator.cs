using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Vector.Querying;

/// <summary>
/// Splits a vector metadata filter against an adapter's declared <see cref="FilterSupport"/> so pushable
/// clauses translate through <c>IFilteredNearest&lt;TNode&gt;</c> and any unpushable residual evaluates over
/// widening candidates via <c>DictionaryFilterEvaluator</c> (vector §3.3).
/// </summary>
public static class VectorFilterCoordinator
{
    public static FilterSplit Plan(Filter? filter, FilterSupport capabilities)
        => filter is null ? new FilterSplit(null, null) : FilterSplitter.Split(filter, capabilities);
}
