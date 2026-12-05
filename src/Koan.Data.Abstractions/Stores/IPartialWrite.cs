using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Updates named members on a single stored record without rewriting the full document.</summary>
public interface IPartialWrite<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    /// <summary>Updates <paramref name="members"/> on the record matching <paramref name="key"/> and optional <paramref name="guard"/>.</summary>
    Task<bool> Patch(
        RecordKey<TKey> key,
        IReadOnlyDictionary<string, object?> members,
        Filter? guard,
        ContainerName container,
        CancellationToken ct = default);
}
