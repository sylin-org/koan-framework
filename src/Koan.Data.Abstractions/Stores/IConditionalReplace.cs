using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Atomically replaces a record that matches the guard.</summary>
public interface IConditionalReplace<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    Task<bool> Replace(RecordKey<TKey> key, StoredRecord<TEntity> record, Filter guard, ContainerName container, CancellationToken ct);
}
