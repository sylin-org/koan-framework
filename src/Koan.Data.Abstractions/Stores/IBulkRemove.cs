using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Removes a group of keys from a single container and reports the number removed.</summary>
public interface IBulkRemove<TKey>
    where TKey : notnull
{
    /// <summary>The largest supported group. Null means the store sets no limit.</summary>
    int? MaxItems { get; }

    Task<int> RemoveMany(IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct);
}
