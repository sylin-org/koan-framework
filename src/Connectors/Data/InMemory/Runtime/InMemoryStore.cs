using System.Runtime.CompilerServices;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Stores;

namespace Koan.Data.Connector.InMemory.Runtime;

/// <summary>Stores detached record snapshots in a host-owned dictionary.</summary>
internal sealed class InMemoryStore<TEntity, TKey>(InMemoryState state, string source)
    : IDataStore<TEntity, TKey>, IInsertOnly<TEntity, TKey>, IConditionalReplace<TEntity, TKey>,
      IConditionalRemove<TKey>, IBulkRead<TEntity, TKey>, IBulkWrite<TEntity, TKey>, IBulkRemove<TKey>,
      IFastCount<TEntity, TKey>, IFastClear
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private static readonly Type Root = EntityDescriptor.For<TEntity>().RootType;

    public int? MaxItems => null;
    public int? MaxKeys => null;

    public Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(state.Store(source, Root, container).TryGetValue(key.Text, out var stored)
            ? Materialize(stored)
            : null);
    }

    public Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var store = state.Store(source, Root, container);
        var results = new StoredRecord<TEntity>?[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            results[i] = store.TryGetValue(keys[i].Text, out var stored) ? Materialize(stored) : null;
        }
        return Task.FromResult<IReadOnlyList<StoredRecord<TEntity>?>>(results);
    }

    public Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        state.Store(source, Root, container)[key.Text] = Snapshot(record);
        return Task.CompletedTask;
    }

    public Task WriteMany(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records, ContainerName container, CancellationToken ct)
    {
        var store = state.Store(source, Root, container);
        foreach (var (key, record) in records)
        {
            ct.ThrowIfCancellationRequested();
            store[key.Text] = Snapshot(record);
        }
        return Task.CompletedTask;
    }

    public Task<bool> Insert(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(state.Store(source, Root, container).TryAdd(key.Text, Snapshot(record)));
    }

    public Task<bool> Replace(
        RecordKey<TKey> key, StoredRecord<TEntity> record, Filter guard, ContainerName container, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var store = state.Store(source, Root, container);
        if (!store.TryGetValue(key.Text, out var observed) ||
            !StoredRecordFilter.Compile<TEntity>(guard, exact: true)(Materialize(observed)))
            return Task.FromResult(false);
        var replacement = Snapshot(record);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(store.TryUpdate(key.Text, replacement, observed));
    }

    public Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(state.Store(source, Root, container).TryRemove(key.Text, out _));
    }

    public Task<bool> Remove(RecordKey<TKey> key, Filter guard, ContainerName container, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var store = state.Store(source, Root, container);
        if (!store.TryGetValue(key.Text, out var observed) ||
            !StoredRecordFilter.Compile<TEntity>(guard)(Materialize(observed)))
            return Task.FromResult(false);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(store.TryRemove(new KeyValuePair<string, InMemoryState.Record>(key.Text, observed)));
    }

    public Task<int> RemoveMany(IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct)
    {
        var store = state.Store(source, Root, container);
        var removed = 0;
        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            if (store.TryRemove(key.Text, out _)) removed++;
        }
        return Task.FromResult(removed);
    }

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        ScanRequest request, ContainerName container, [EnumeratorCancellation] CancellationToken ct)
    {
        // The dictionary enumerator is lazy. Advancing the iterator is the only work needed between rows.
        await Task.CompletedTask;
        foreach (var (_, stored) in state.Store(source, Root, container))
        {
            ct.ThrowIfCancellationRequested();
            yield return Materialize(stored);
        }
    }

    public Task<CountResult> CountFast(Filter? filter, ContainerName container, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var store = state.Store(source, Root, container);
        if (filter is null)
            return Task.FromResult(CountResult.Fast(store.Count, isEstimate: false));
        var match = StoredRecordFilter.Compile<TEntity>(filter);
        long count = 0;
        foreach (var (_, stored) in store)
        {
            ct.ThrowIfCancellationRequested();
            if (match(Materialize(stored))) count++;
        }
        return Task.FromResult(CountResult.Fast(count, isEstimate: false));
    }

    public Task<long?> ClearFast(ContainerName container, CancellationToken ct = default)
        => Clear(container, ct);

    public Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        var store = state.Store(source, Root, container);
        long removed = 0;
        foreach (var (key, _) in store)
        {
            ct.ThrowIfCancellationRequested();
            if (store.TryRemove(key, out _)) removed++;
        }
        return Task.FromResult<long?>(removed);
    }

    private static InMemoryState.Record Snapshot(StoredRecord<TEntity> record)
        => new(EntityJsonSerialization.SerializeDocument(record.Entity), CopyManaged(record.Managed), record.ExpiresAt);

    private static StoredRecord<TEntity> Materialize(InMemoryState.Record record)
    {
        var entity = EntityJsonSerialization.DeserializeDocument(record.EntityJson, typeof(TEntity)) as TEntity
            ?? throw new InvalidDataException($"InMemory snapshot could not materialize '{typeof(TEntity).FullName}'.");
        return new(entity, CopyManaged(record.Managed), record.ExpiresAt);
    }

    private static IReadOnlyDictionary<string, object?>? CopyManaged(IReadOnlyDictionary<string, object?>? values)
        => values is null ? null : new Dictionary<string, object?>(values, StringComparer.Ordinal);
}
