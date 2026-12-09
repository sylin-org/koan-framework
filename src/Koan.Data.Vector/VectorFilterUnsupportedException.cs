using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Vector;

/// <summary>
/// Thrown by a vector adapter when a metadata filter clause it was handed cannot be translated faithfully: an operator,
/// a field path, or a case-fold its spelling does not express.
/// </summary>
/// <remarks>
/// A clause the adapter did not declare is not this exception: <c>VectorFilterCoordinator</c> splits the filter against
/// the adapter's declared <see cref="FilterSupport"/> and Koan evaluates the residual over widening candidates (vector
/// §3.3). This fires only for a clause the adapter declared and cannot spell exactly, because a pushed clause that
/// silently under-returns is a data-leak-shaped bug (DATA-0097 §3). It names the offending operator, field and provider,
/// and maps to HTTP 400 at the web layer (the same family as <see cref="FilterParseException"/>).
/// </remarks>
public sealed class VectorFilterUnsupportedException : Exception
{
    /// <summary>The operator that could not be pushed (null when the clause is not an operator).</summary>
    public FilterOperator? Operator { get; }

    /// <summary>The metadata field path the unsupported clause targeted.</summary>
    public string? Field { get; }

    /// <summary>The provider that could not honour the clause.</summary>
    public string Provider { get; }

    public VectorFilterUnsupportedException(string provider, FilterOperator? op, string? field, string message)
        : base(message)
    {
        Provider = provider;
        Operator = op;
        Field = field;
    }
}
