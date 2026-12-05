using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Clears all records in a single container using a store-native fast clear.</summary>
public interface IFastClear
{
    /// <summary>Removes all records in <paramref name="container"/> and returns the removed count when known.</summary>
    Task<long?> ClearFast(ContainerName container, CancellationToken ct = default);
}
