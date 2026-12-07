using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>
/// Non-generic capability facet for stores implementing <see cref="IFilteredNearest{TNode}"/> so
/// <c>CapabilityBinding</c> can inspect and dispatch to <see cref="IFilterSpelling{TNode}"/> without reflection.
/// </summary>
public interface IFilteredNearest
{
    FilterSupport FilterSupport { get; }

    TResult Dispatch<TResult>(IFilteredNearestVisitor<TResult> visitor);
}

/// <summary>AOT-safe visitor that binds the concrete <c>TNode</c> of an <see cref="IFilteredNearest{TNode}"/>.</summary>
public interface IFilteredNearestVisitor<out TResult>
{
    TResult Visit<TNode>(IFilteredNearest<TNode> filtered);
}

/// <summary>
/// Optional capability for a vector store that evaluates metadata predicates natively (vector §3.3).
/// Combines data's <see cref="IFilterSpelling{TNode}"/> with filtered <see cref="Nearest"/> and scoped <see cref="Clear"/>.
/// </summary>
public interface IFilteredNearest<TNode> : IFilteredNearest, IFilterSpelling<TNode>
{
    FilterSupport IFilteredNearest.FilterSupport => Support;

    TResult IFilteredNearest.Dispatch<TResult>(IFilteredNearestVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, TNode filter, VectorSpace space, CancellationToken ct);

    Task<long?> Clear(VectorSpace space, TNode scope, CancellationToken ct);
}
