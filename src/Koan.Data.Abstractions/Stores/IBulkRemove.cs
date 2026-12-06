using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Removes a group of keys from a single container and reports the number removed.</summary>
public interface IBulkRemove<TKey>
    where TKey : notnull
{
    /// <summary>The largest supported group. Null means the store sets no limit.</summary>
    int? MaxItems { get; }

    /// <summary>Whether the store reports individual outcomes for each key removed.</summary>
    bool ReportsItemOutcomes => false;

    Task<int> RemoveMany(IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct);

    /// <summary>Atomically removes keys matching <paramref name="guard"/>, or returns null when unsupported.</summary>
    Task<int>? RemoveMany(IReadOnlyList<RecordKey<TKey>> keys, Filter guard, ContainerName container, CancellationToken ct) => null;
}
