using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Bound physical target passed to an <see cref="IVectorStore{TKey}"/> or <see cref="IVectorSpaceShape"/>.</summary>
public sealed record VectorSpace(
    ContainerName Container,
    VectorSpacePlan Plan,
    string ScopeIdentity);
