using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>An atomic insert that returns false when the key already exists.</summary>
public interface IInsertOnly<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    Task<bool> Insert(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct);
}
