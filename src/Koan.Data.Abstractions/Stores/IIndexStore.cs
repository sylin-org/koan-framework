using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>A declared index over stored container members.</summary>
public sealed record IndexSpecification(string Name, IReadOnlyList<string> Members, bool Unique = false);

/// <summary>Declares and provisions secondary and unique indexes in a store.</summary>
public interface IIndexStore
{
    /// <summary>Whether the store can index members of <paramref name="memberType"/>.</summary>
    bool CanIndex(Type memberType) => false;

    /// <summary>Whether the store enforces unique index constraints.</summary>
    bool SupportsUnique => false;

    /// <summary>Ensures that <paramref name="indexes"/> exist on <paramref name="container"/>.</summary>
    Task EnsureIndexes(
        ContainerName container,
        IReadOnlyList<IndexSpecification> indexes,
        CancellationToken ct = default);
}
