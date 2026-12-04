using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>
/// The five primitives a data store implements (data 4). With only these, every Entity operation works: the framework
/// filters, sorts, pages, counts, batches, streams, stamps and guards over them. A store never reads ambient state: each
/// call names the record's issued key and the container the framework issued for the operation.
/// </summary>
public interface IDataStore<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    /// <summary>The record stored under <paramref name="key"/>, or null when there is none.</summary>
    Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct);

    /// <summary>Stores <paramref name="record"/> under <paramref name="key"/>, inserting or replacing.</summary>
    Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct);

    /// <summary>Removes the record stored under <paramref name="key"/>; true when one was removed.</summary>
    Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct);

    /// <summary>
    /// Every record in the container, lazily and in no promised order. The framework stops enumerating at its bound and
    /// orders the result itself.
    /// </summary>
    IAsyncEnumerable<StoredRecord<TEntity>> Scan(ScanRequest request, ContainerName container, CancellationToken ct);

    /// <summary>Removes every record in the container, whatever its size; the count removed when the store knows it.</summary>
    Task<long?> Clear(ContainerName container, CancellationToken ct);
}
