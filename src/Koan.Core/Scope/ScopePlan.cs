using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Koan.Core.Scope;

/// <summary>One immutable host-owned catalog of scope isolation dimensions.</summary>
public sealed class ScopePlan
{
    public static ScopePlan Empty { get; } = new([]);

    private readonly ImmutableArray<ScopeDimension> _dimensions;
    private readonly ConcurrentDictionary<Type, SubjectScope> _typedScopes = new();

    internal ScopePlan(ImmutableArray<ScopeDimension> dimensions)
    {
        _dimensions = dimensions;
        Untyped = dimensions.IsEmpty
            ? SubjectScope.Empty
            : new SubjectScope(dimensions, allowHost: true);
    }

    public bool IsEmpty => _dimensions.IsEmpty;

    public IReadOnlyList<ScopeDimension> Dimensions => _dimensions;

    /// <summary>All active dimensions for a type-less pillar operation such as a generic cache key.</summary>
    public SubjectScope Untyped { get; }

    /// <summary>Compiles applicable dimensions once for an Entity or other stable CLR operation shape.</summary>
    public SubjectScope For(Type subject) => _typedScopes.GetOrAdd(
        subject ?? throw new ArgumentNullException(nameof(subject)),
        static (type, dimensions) =>
        {
            var applicable = dimensions
                .Where(dimension => dimension.AppliesTo?.Invoke(type) ?? true)
                .ToImmutableArray();
            return applicable.IsEmpty
                ? SubjectScope.Empty
                : new SubjectScope(applicable, allowHost: false);
        },
        _dimensions);
}
