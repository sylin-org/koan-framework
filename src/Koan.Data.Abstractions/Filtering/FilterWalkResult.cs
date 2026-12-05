namespace Koan.Data.Abstractions.Filtering;

/// <summary>Result of walking a <see cref="Filter"/> against an <see cref="IFilterSpelling{TNode}"/>.</summary>
/// <param name="Node">Translated pushdown predicate when a non-trivial store predicate was built, otherwise null.</param>
/// <param name="Residual">Remainder for the framework pipeline to evaluate, or null when fully handled.</param>
/// <param name="MatchesAll">True when the walked predicate simplifies to match-all (empty conjunction or negated match-none).</param>
/// <param name="MatchesNone">True when the walked predicate simplifies to match-none (empty disjunction, empty In, or negated match-all).</param>
public sealed record FilterWalkResult<TNode>(
    TNode? Node,
    Filter? Residual,
    bool MatchesAll = false,
    bool MatchesNone = false);
