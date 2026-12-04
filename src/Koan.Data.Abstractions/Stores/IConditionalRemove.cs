using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Atomically removes a record that matches the guard.</summary>
public interface IConditionalRemove<TKey>
    where TKey : notnull
{
    Task<bool> Remove(RecordKey<TKey> key, Filter guard, ContainerName container, CancellationToken ct);
}
