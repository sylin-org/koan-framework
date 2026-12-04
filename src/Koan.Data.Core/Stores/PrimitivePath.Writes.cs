using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Core.Stores;

internal sealed partial class PrimitivePath<TEntity, TKey>
{
    public Task<TEntity> Upsert(DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => WriteLocked(async () =>
        {
            var container = Container(operation);
            var key = Key(model.Id);
            var record = new StoredRecord<TEntity>(model, call.Effective);
            if (call.Values is { Count: > 0 } values)
                await WriteScoped(key, record, container, values, ct).ConfigureAwait(false);
            else
                await _store.Write(key, record, container, ct).ConfigureAwait(false);
            return model;
        }, ct);

    public Task<int> UpsertMany(DataOperationContext operation, StoreCall call, IEnumerable<TEntity> models, CancellationToken ct)
        => WriteLocked(async () =>
        {
            var container = Container(operation);
            var managed = call.Effective;
            var written = 0;

            if (call.Values is { Count: > 0 } scoped)
            {
                foreach (var model in models)
                {
                    ct.ThrowIfCancellationRequested();
                    await WriteScoped(Key(model.Id), new StoredRecord<TEntity>(model, managed), container, scoped, ct)
                        .ConfigureAwait(false);
                    written++;
                }
                return written;
            }

            if (_bulkWrite is { } bulk)
            {
                var batchSize = bulk.MaxItems is > 0
                    ? bulk.MaxItems.Value
                    : Infrastructure.Constants.Defaults.UnboundedLoopPageSize;
                foreach (var chunk in models.Select(model =>
                {
                    ct.ThrowIfCancellationRequested();
                    return (Key(model.Id), new StoredRecord<TEntity>(model, managed));
                }).Chunk(batchSize))
                {
                    ct.ThrowIfCancellationRequested();
                    await bulk.WriteMany(chunk, container, ct).ConfigureAwait(false);
                    written += chunk.Length;
                }
                return written;
            }

            foreach (var model in models)
            {
                ct.ThrowIfCancellationRequested();
                await _store.Write(Key(model.Id), new StoredRecord<TEntity>(model, managed), container, ct)
                    .ConfigureAwait(false);
                written++;
            }
            return written;
        }, ct);

    public Task<MutationResult<TEntity, TKey>> Insert(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => WriteLocked(async () =>
        {
            if (EqualityComparer<TKey>.Default.Equals(model.Id, default!))
                throw new NotSupportedException("Insert-only requires a non-default identity. Assign the Entity identity before insertion.");
            var container = Container(operation);
            var key = Key(model.Id);
            var record = new StoredRecord<TEntity>(model, call.Effective);
            var native = _insert ?? throw Unsupported("insert-only");
            var inserted = await native.Insert(key, record, container, ct).ConfigureAwait(false);
            return new MutationResult<TEntity, TKey>(model.Id,
                inserted ? MutationOutcome.Inserted : MutationOutcome.Conflict,
                inserted ? model : null,
                inserted ? DataCommitOutcome.Committed : DataCommitOutcome.NotCommitted);
        }, ct);

    public Task<MutationResult<TEntity, TKey>> UpsertWithOutcome(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => throw Unsupported("upsert outcomes");

    public Task<bool> ConditionalReplace(
        DataOperationContext operation, StoreCall call, TEntity model, Filter guard, CancellationToken ct)
    {
        var native = _replace ?? throw Unsupported("conditional replacement");
        if (call.Values is { Count: > 0 } values)
            guard = Filter.All(guard, ScopeGuard(values));
        return native.Replace(Key(model.Id), new StoredRecord<TEntity>(model, call.Effective), guard, Container(operation), ct);
    }

    public Task<bool> Delete(DataOperationContext operation, StoreCall call, TKey id, CancellationToken ct)
        => WriteLocked(() => _store.Remove(Key(id), Container(operation), ct), ct);

    public Task<int> DeleteMany(DataOperationContext operation, StoreCall call, IEnumerable<TKey> ids, CancellationToken ct)
        => WriteLocked(async () =>
        {
            var container = Container(operation);
            var keys = ids.Select(Key);
            var affected = 0;
            if (_bulkRemove is { } bulk)
            {
                var batchSize = bulk.MaxItems is > 0
                    ? bulk.MaxItems.Value
                    : Infrastructure.Constants.Defaults.UnboundedLoopPageSize;
                foreach (var chunk in keys.Chunk(batchSize))
                    affected += await bulk.RemoveMany(chunk, container, ct).ConfigureAwait(false);
            }
            else
            {
                foreach (var key in keys)
                    if (await _store.Remove(key, container, ct).ConfigureAwait(false)) affected++;
            }
            return affected;
        }, ct);

    public Task<bool> ConditionalDelete(DataOperationContext operation, StoreCall call, TKey id, Filter guard, CancellationToken ct)
        => (_remove ?? throw Unsupported("conditional deletion")).Remove(Key(id), guard, Container(operation), ct);

    public async Task<int> ConditionalDeleteMany(
        DataOperationContext operation, StoreCall call, IReadOnlyList<TKey> ids, Filter guard, CancellationToken ct)
    {
        var native = _remove ?? throw Unsupported("conditional deletion");
        var container = Container(operation);
        var affected = 0;
        foreach (var id in ids)
            if (await native.Remove(Key(id), guard, container, ct).ConfigureAwait(false)) affected++;
        return affected;
    }

    public async Task<int> DeleteAll(DataOperationContext operation, StoreCall call, CancellationToken ct)
        => checked((int)await RemoveAll(operation, call, RemoveStrategy.Optimized, ct).ConfigureAwait(false));

    public Task<long> RemoveAll(DataOperationContext operation, StoreCall call, RemoveStrategy strategy, CancellationToken ct)
        => WriteLocked(async () =>
        {
            var container = Container(operation);
            if (strategy == RemoveStrategy.Fast)
                return await _store.Clear(container, ct).ConfigureAwait(false) ?? -1;

            long removed = 0;
            await foreach (var record in _store.Scan(new ScanRequest(KeysOnly: true), container, ct)
                               .WithCancellation(ct).ConfigureAwait(false))
            {
                if (await _store.Remove(Key(record.Entity.Id), container, ct).ConfigureAwait(false)) removed++;
            }
            return removed;
        }, ct);

    private async Task WriteScoped(
        RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container,
        IReadOnlyDictionary<string, object?> values, CancellationToken ct)
    {
        if (_insert is not { } insert || _replace is not { } replace)
            throw Unsupported("shared-row writes guarded across bindings");

        // Different live bindings can address the same container. Carry ownership into the native mutation as well.
        const int maxAttempts = 5;
        var guard = ScopeGuard(values);
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var exists = await ReadOwned(key, container, values, ct).ConfigureAwait(false);
            var accepted = exists
                ? await replace.Replace(key, record, guard, container, ct).ConfigureAwait(false)
                : await insert.Insert(key, record, container, ct).ConfigureAwait(false);
            if (accepted) return;
        }

        throw new InvalidOperationException(
            $"Scoped write for '{typeof(TEntity).Name}' key '{key.Text}' did not complete after {maxAttempts} attempts due to concurrent mutations.");
    }

    private async Task<bool> ReadOwned(
        RecordKey<TKey> key, ContainerName container, IReadOnlyDictionary<string, object?> values, CancellationToken ct)
    {
        if (await _store.Read(key, container, ct).ConfigureAwait(false) is not { } existing) return false;
        foreach (var (name, required) in values)
        {
            var actual = existing.Managed is { } managed && managed.TryGetValue(name, out var value) ? value : null;
            if (!Equals(actual, required)) throw new CrossScopeWriteException(typeof(TEntity).Name);
        }
        return true;
    }

    private static Filter ScopeGuard(IReadOnlyDictionary<string, object?> values) =>
        Filter.All(values.Select(pair => Filter.On(
            FieldPath.Managed(pair.Key, pair.Value?.GetType() ?? typeof(object)),
            FilterOperator.Eq,
            FilterValue.Of(pair.Value))).ToArray());

    private async Task<TResult> WriteLocked<TResult>(Func<Task<TResult>> write, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_writeGate is null) return await write().ConfigureAwait(false);
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try { return await write().ConfigureAwait(false); }
        finally { _writeGate.Release(); }
    }

    public IBatchSet<TEntity, TKey> CreateBatch() => new PrimitiveBatch();

    public async Task<BatchResult> SaveBatch(
        DataOperationContext operation, StoreCall call, IBatchSet<TEntity, TKey> batch, BatchOptions? options,
        CancellationToken ct)
    {
        var work = (PrimitiveBatch)batch;
        var adds = work.Adds.Count == 0 ? 0 : await UpsertMany(operation, call, work.Adds, ct).ConfigureAwait(false);
        var updates = work.Updates.Count == 0 ? 0 : await UpsertMany(operation, call, work.Updates, ct).ConfigureAwait(false);
        var deletes = work.Deletes.Count == 0 ? 0 : await DeleteMany(operation, call, work.Deletes, ct).ConfigureAwait(false);
        foreach (var (id, guard) in work.GuardedDeletes)
            if (await ConditionalDelete(operation, call, id, guard, ct).ConfigureAwait(false)) deletes++;
        return new(adds, updates, deletes);
    }

    private sealed class PrimitiveBatch : IBatchSet<TEntity, TKey>, IConditionalBatchDelete<TEntity, TKey>
    {
        internal List<TEntity> Adds { get; } = [];
        internal List<TEntity> Updates { get; } = [];
        internal List<TKey> Deletes { get; } = [];
        internal List<(TKey Id, Filter Guard)> GuardedDeletes { get; } = [];

        public IBatchSet<TEntity, TKey> Add(TEntity entity) { Adds.Add(entity); return this; }
        public IBatchSet<TEntity, TKey> Update(TEntity entity) { Updates.Add(entity); return this; }
        public IBatchSet<TEntity, TKey> Delete(TKey id) { Deletes.Add(id); return this; }
        public IBatchSet<TEntity, TKey> DeleteIf(TKey id, Filter guard) { GuardedDeletes.Add((id, guard)); return this; }

        public IBatchSet<TEntity, TKey> Clear()
        {
            Adds.Clear();
            Updates.Clear();
            Deletes.Clear();
            GuardedDeletes.Clear();
            return this;
        }

        // The pipeline resolves mutate-by-key and dispatches the plan with an explicit operation and StoreCall.
        public IBatchSet<TEntity, TKey> Update(TKey id, Action<TEntity> mutate)
            => throw new InvalidOperationException("Resolve keyed mutations in the Entity batch before dispatch.");

        public Task<BatchResult> Save(BatchOptions? options, CancellationToken ct)
            => throw new InvalidOperationException("Dispatch this plan through the store path with its operation context.");
    }
}
