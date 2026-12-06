using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Polymorphism;

namespace Koan.Data.Core.Stores;

internal sealed partial class PrimitivePath<TEntity, TKey>
{
    private StoredRecord<TEntity> Record(TEntity model, IReadOnlyDictionary<string, object?>? managed)
        => new(model, managed, ResolveExpiresAt(model));

    private DateTimeOffset? ResolveExpiresAt(TEntity model)
    {
        if (_ttl is null) return null;
        var raw = _ttl.Get(model);
        return raw switch
        {
            DateTimeOffset dto when dto != default => dto,
            DateTime dt when dt != default => dt.Kind == DateTimeKind.Utc
                ? new DateTimeOffset(dt, TimeSpan.Zero)
                : new DateTimeOffset(dt.ToUniversalTime(), TimeSpan.Zero),
            _ => null
        };
    }

    private Task WriteSingle(
        DataOperationContext operation, RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
        => Call(operation, DataOperationEffect.Write, () =>
            record.ExpiresAt is not null && _nativeExpiry is { } expiry
                ? expiry.WriteExpiring(key, record, container, ct)
                : _store.Write(key, record, container, ct));

    public Task<TEntity> Upsert(DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => WriteLocked(async () =>
        {
            var container = Container(operation);
            var key = Key(model.Id);
            var record = Record(model, call.Effective);
            if (call.Values is { Count: > 0 } values)
                await WriteScoped(operation, key, record, container, values, ct).ConfigureAwait(false);
            else
                await WriteSingle(operation, key, record, container, ct).ConfigureAwait(false);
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
                if (_profile.SingleWriterProcess && _bulkWrite is { } bulkScoped)
                {
                    foreach (var chunk in DataBatching.Chunk(models.Select(model =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return (Key: Key(model.Id), Record: Record(model, managed));
                    }), bulkScoped.MaxItems))
                    {
                        ct.ThrowIfCancellationRequested();
                        await AssertBatchOwned(operation, container, chunk.Select(static e => e.Key), scoped, ct)
                            .ConfigureAwait(false);
                        await Call(operation, DataOperationEffect.Write, () => bulkScoped.WriteMany(chunk, container, ct))
                            .ConfigureAwait(false);
                        written += chunk.Length;
                    }
                    return written;
                }

                if (!_profile.SingleWriterProcess && _bulkWrite is { } guardedBulk)
                {
                    var scopeGuard = ScopeGuard(scoped);
                    var items = models.Select(model =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return (Key: Key(model.Id), Record: Record(model, managed));
                    }).ToArray();
                    if (items.Length == 0) return 0;

                    if (guardedBulk.MaxItems is { } maxItems)
                    {
                        using var enumerator = DataBatching.Chunk(items, maxItems).GetEnumerator();
                        if (enumerator.MoveNext() && guardedBulk.WriteMany(enumerator.Current, scopeGuard, container, ct) is { } firstTask)
                        {
                            await Call(operation, DataOperationEffect.Write, () => firstTask).ConfigureAwait(false);
                            written += enumerator.Current.Length;
                            while (enumerator.MoveNext())
                            {
                                ct.ThrowIfCancellationRequested();
                                var chunk = enumerator.Current;
                                var task = guardedBulk.WriteMany(chunk, scopeGuard, container, ct)
                                    ?? throw new InvalidOperationException("Guarded bulk write became unavailable mid-batch.");
                                await Call(operation, DataOperationEffect.Write, () => task).ConfigureAwait(false);
                                written += chunk.Length;
                            }
                            return written;
                        }
                    }
                    else if (guardedBulk.WriteMany(items, scopeGuard, container, ct) is { } bulkTask)
                    {
                        await Call(operation, DataOperationEffect.Write, () => bulkTask).ConfigureAwait(false);
                        return items.Length;
                    }
                }

                foreach (var model in models)
                {
                    ct.ThrowIfCancellationRequested();
                    await WriteScoped(operation, Key(model.Id), Record(model, managed), container, scoped, ct)
                        .ConfigureAwait(false);
                    written++;
                }
                return written;
            }

            if (_bulkWrite is { } bulk)
            {
                var items = models.Select(model =>
                {
                    ct.ThrowIfCancellationRequested();
                    return (Key(model.Id), Record(model, managed));
                });
                if (bulk.MaxItems is { } maxItems)
                {
                    foreach (var chunk in DataBatching.Chunk(items, maxItems))
                    {
                        ct.ThrowIfCancellationRequested();
                        await Call(operation, DataOperationEffect.Write, () => bulk.WriteMany(chunk, container, ct)).ConfigureAwait(false);
                        written += chunk.Length;
                    }
                }
                else
                {
                    var all = items.ToArray();
                    if (all.Length > 0)
                    {
                        await Call(operation, DataOperationEffect.Write, () => bulk.WriteMany(all, container, ct)).ConfigureAwait(false);
                        written = all.Length;
                    }
                }
                return written;
            }

            foreach (var model in models)
            {
                ct.ThrowIfCancellationRequested();
                await WriteSingle(operation, Key(model.Id), Record(model, managed), container, ct)
                    .ConfigureAwait(false);
                written++;
            }
            return written;
        }, ct);

    public Task<MutationResult<TEntity, TKey>> Insert(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => WriteLocked(async () =>
        {
            var container = Container(operation);
            var isDefaultKey = EqualityComparer<TKey>.Default.Equals(model.Id, default!);
            if (isDefaultKey && (_identity is null || !await _identity.IdentityIsStoreGenerated(container, ct).ConfigureAwait(false)))
                throw new NotSupportedException("Insert-only requires a non-default identity. Assign the Entity identity before insertion.");
            var key = Key(model.Id);
            var record = Record(model, call.Effective);
            var native = _insert ?? throw Unsupported("insert-only");
            var inserted = await Call(operation, DataOperationEffect.Write, () => native.Insert(key, record, container, ct)).ConfigureAwait(false);
            return new MutationResult<TEntity, TKey>(record.Entity.Id,
                inserted ? MutationOutcome.Inserted : MutationOutcome.Conflict,
                inserted ? record.Entity : null,
                inserted ? DataCommitOutcome.Committed : DataCommitOutcome.NotCommitted);
        }, ct);

    public Task<MutationResult<TEntity, TKey>> UpsertWithOutcome(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => WriteLocked(async () =>
        {
            var container = Container(operation);
            var key = Key(model.Id);
            var record = Record(model, call.Effective);
            MutationOutcome outcome;
            if (call.Values is { Count: > 0 } values)
            {
                outcome = await WriteScopedWithOutcome(operation, key, record, container, values, ct).ConfigureAwait(false);
            }
            else if (_identity is not null && await _identity.IdentityIsStoreGenerated(container, ct).ConfigureAwait(false))
            {
                var isDefault = EqualityComparer<TKey>.Default.Equals(model.Id, default!);
                await WriteSingle(operation, key, record, container, ct).ConfigureAwait(false);
                outcome = isDefault ? MutationOutcome.Inserted : MutationOutcome.Updated;
            }
            else if (_insert is { } insert)
            {
                var inserted = await Call(operation, DataOperationEffect.Write, () => insert.Insert(key, record, container, ct)).ConfigureAwait(false);
                if (inserted)
                {
                    outcome = MutationOutcome.Inserted;
                }
                else
                {
                    await WriteSingle(operation, key, record, container, ct).ConfigureAwait(false);
                    outcome = MutationOutcome.Updated;
                }
            }
            else
            {
                var existing = await Call(operation, DataOperationEffect.Read, () => _store.Read(key, container, ct)).ConfigureAwait(false);
                await WriteSingle(operation, key, record, container, ct).ConfigureAwait(false);
                outcome = existing is not null ? MutationOutcome.Updated : MutationOutcome.Inserted;
            }

            return new MutationResult<TEntity, TKey>(record.Entity.Id, outcome, record.Entity, DataCommitOutcome.Committed);
        }, ct);

    public async Task<bool> ConditionalReplace(
        DataOperationContext operation, StoreCall call, TEntity model, Filter guard, CancellationToken ct)
    {
        var key = Key(model.Id);
        var record = Record(model, call.Effective);
        var container = Container(operation);
        if (call.Values is { Count: > 0 } values)
            guard = Filter.All(guard, ScopeGuard(values));

        if (_replace is { } native)
            return await Call(operation, DataOperationEffect.Write, () => native.Replace(key, record, guard, container, ct)).ConfigureAwait(false);

        if (_revisioned is { } rev)
            return await Call(operation, DataOperationEffect.Write,
                () => RevisionRetry.ReplaceConditional(rev, key, record, guard, container, ct: ct)).ConfigureAwait(false);

        throw Unsupported("conditional replacement");
    }

    public Task<bool> Patch(
        DataOperationContext operation, StoreCall call, TKey id, IReadOnlyDictionary<string, object?> members, Filter? guard, CancellationToken ct)
        => WriteLocked(async () =>
        {
            ArgumentNullException.ThrowIfNull(members);
            var key = Key(id);
            var container = Container(operation);
            if (call.Values is { Count: > 0 } values)
                guard = guard is null ? ScopeGuard(values) : Filter.All(guard, ScopeGuard(values));

            if (_partialWrite is { } partial)
                return await Call(operation, DataOperationEffect.Write, () => partial.Patch(key, members, guard, container, ct)).ConfigureAwait(false);

            var existing = await Call(operation, DataOperationEffect.Read, () => _store.Read(key, container, ct)).ConfigureAwait(false);
            if (existing is null) return false;
            if (guard is not null && !StoredRecordFilter.Compile<TEntity>(guard, exact: true)(existing))
                return false;

            var document = EntityJsonSerialization.SerializeDocumentObject(existing.Entity);
            foreach (var (member, value) in members)
            {
                var property = document
                    .FirstOrDefault(p => string.Equals(p.Key, member, StringComparison.OrdinalIgnoreCase)).Key ?? member;
                document[property] = value is null ? null : JsonSerializer.SerializeToNode(value, EntityJsonSerialization.DocumentOptions);
            }

            var updated = EntityJsonSerialization.MaterializeStored(document, typeof(TEntity)) as TEntity
                ?? throw new InvalidDataException($"Patched document could not materialize '{typeof(TEntity).FullName}'.");
            var record = new StoredRecord<TEntity>(updated, call.Effective ?? existing.Managed, existing.ExpiresAt);
            if (_replace is { } replace && guard is not null)
                return await Call(operation, DataOperationEffect.Write, () => replace.Replace(key, record, guard, container, ct)).ConfigureAwait(false);
            await WriteSingle(operation, key, record, container, ct).ConfigureAwait(false);
            return true;
        }, ct);

    public Task<bool> Delete(DataOperationContext operation, StoreCall call, TKey id, CancellationToken ct)
        => WriteLocked(() => Call(operation, DataOperationEffect.Write, () => _store.Remove(Key(id), Container(operation), ct)), ct);

    public Task<int> DeleteMany(DataOperationContext operation, StoreCall call, IEnumerable<TKey> ids, CancellationToken ct)
        => WriteLocked(async () =>
        {
            var container = Container(operation);
            var keys = ids.Select(Key);
            var affected = 0;
            if (_bulkRemove is { } bulk)
            {
                if (bulk.MaxItems is { } maxItems)
                {
                    foreach (var chunk in DataBatching.Chunk(keys, maxItems))
                        affected += await Call(operation, DataOperationEffect.Write, () => bulk.RemoveMany(chunk, container, ct)).ConfigureAwait(false);
                }
                else
                {
                    var all = keys.ToArray();
                    if (all.Length > 0)
                        affected = await Call(operation, DataOperationEffect.Write, () => bulk.RemoveMany(all, container, ct)).ConfigureAwait(false);
                }
            }
            else
            {
                foreach (var key in keys)
                    if (await Call(operation, DataOperationEffect.Write, () => _store.Remove(key, container, ct)).ConfigureAwait(false)) affected++;
            }
            return affected;
        }, ct);

    public Task<bool> ConditionalDelete(DataOperationContext operation, StoreCall call, TKey id, Filter guard, CancellationToken ct)
        => ConditionalDeleteCore(operation, Key(id), guard, Container(operation), ct);

    public Task<int> ConditionalDeleteMany(
        DataOperationContext operation, StoreCall call, IReadOnlyList<TKey> ids, Filter guard, CancellationToken ct)
        => WriteLocked(async () =>
        {
            if (ids.Count == 0) return 0;
            var container = Container(operation);

            if (_profile.SingleWriterProcess && _bulkRemove is { } bulkRemove)
            {
                var matches = StoredRecordFilter.Compile<TEntity>(guard);
                var keys = ids.Select(Key).ToArray();
                var toRemove = new List<RecordKey<TKey>>();

                if (_bulkRead is { } bulkRead)
                {
                    foreach (var keyChunk in DataBatching.Chunk(keys, bulkRead.MaxKeys))
                    {
                        ct.ThrowIfCancellationRequested();
                        var existing = await Call(operation, DataOperationEffect.Read,
                            () => bulkRead.ReadMany(keyChunk, container, ct)).ConfigureAwait(false);
                        for (var i = 0; i < keyChunk.Length && i < existing.Count; i++)
                            if (existing[i] is { } record && matches(record))
                                toRemove.Add(keyChunk[i]);
                    }
                }
                else
                {
                    foreach (var key in keys)
                    {
                        ct.ThrowIfCancellationRequested();
                        var existing = await Call(operation, DataOperationEffect.Read,
                            () => _store.Read(key, container, ct)).ConfigureAwait(false);
                        if (existing is { } record && matches(record))
                            toRemove.Add(key);
                    }
                }

                if (toRemove.Count == 0) return 0;
                var removed = 0;
                foreach (var chunk in DataBatching.Chunk(toRemove, bulkRemove.MaxItems))
                    removed += await Call(operation, DataOperationEffect.Write, () => bulkRemove.RemoveMany(chunk, container, ct))
                        .ConfigureAwait(false);
                return removed;
            }

            if (!_profile.SingleWriterProcess && _bulkRemove is { } guardedBulkRemove)
            {
                var keys = ids.Select(Key).ToArray();
                if (guardedBulkRemove.MaxItems is { } maxItems)
                {
                    using var enumerator = DataBatching.Chunk(keys, maxItems).GetEnumerator();
                    if (enumerator.MoveNext() && guardedBulkRemove.RemoveMany(enumerator.Current, guard, container, ct) is { } firstTask)
                    {
                        var removedTotal = await Call(operation, DataOperationEffect.Write, () => firstTask).ConfigureAwait(false);
                        while (enumerator.MoveNext())
                        {
                            ct.ThrowIfCancellationRequested();
                            var chunk = enumerator.Current;
                            var task = guardedBulkRemove.RemoveMany(chunk, guard, container, ct)
                                ?? throw new InvalidOperationException("Guarded bulk remove became unavailable mid-batch.");
                            removedTotal += await Call(operation, DataOperationEffect.Write, () => task).ConfigureAwait(false);
                        }
                        return removedTotal;
                    }
                }
                else if (guardedBulkRemove.RemoveMany(keys, guard, container, ct) is { } bulkTask)
                {
                    return await Call(operation, DataOperationEffect.Write, () => bulkTask).ConfigureAwait(false);
                }
            }

            var affected = 0;
            foreach (var id in ids)
                if (await ConditionalDeleteCore(operation, Key(id), guard, container, ct).ConfigureAwait(false)) affected++;
            return affected;
        }, ct);

    private async Task<bool> ConditionalDeleteCore(DataOperationContext operation, RecordKey<TKey> key, Filter guard, ContainerName container, CancellationToken ct)
    {
        if (_remove is { } native)
            return await Call(operation, DataOperationEffect.Write, () => native.Remove(key, guard, container, ct)).ConfigureAwait(false);

        if (_revisioned is { } rev)
            return await Call(operation, DataOperationEffect.Write,
                () => RevisionRetry.RemoveConditional(rev, key, guard, container, ct: ct)).ConfigureAwait(false);

        throw Unsupported("conditional deletion");
    }

    public async Task<int> DeleteAll(DataOperationContext operation, StoreCall call, CancellationToken ct)
        => checked((int)await RemoveAll(operation, call, RemoveStrategy.Optimized, ct).ConfigureAwait(false));

    public Task<long> RemoveAll(DataOperationContext operation, StoreCall call, RemoveStrategy strategy, CancellationToken ct)
        => WriteLocked(async () =>
        {
            var container = Container(operation);
            if (strategy == RemoveStrategy.Fast)
            {
                if (_fastClear is { } fast)
                    return await Call(operation, DataOperationEffect.SchemaOrAdmin, () => fast.ClearFast(container, ct)).ConfigureAwait(false) ?? -1;
                return await Call(operation, DataOperationEffect.SchemaOrAdmin, () => _store.Clear(container, ct)).ConfigureAwait(false) ?? -1;
            }

            // Drain keys first so stores holding a single-operation connection/transaction across Scan finish before Remove acts.
            var keys = new List<RecordKey<TKey>>();
            await foreach (var record in ScanRecords(operation, new ScanRequest(KeysOnly: true), container, ct)
                               .WithCancellation(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                keys.Add(Key(record.Entity.Id));
            }

            if (keys.Count == 0) return 0;
            if (_bulkRemove is { } bulk)
            {
                long bulkRemoved = 0;
                foreach (var chunk in DataBatching.Chunk(keys, bulk.MaxItems))
                    bulkRemoved += await Call(operation, DataOperationEffect.Write, () => bulk.RemoveMany(chunk, container, ct)).ConfigureAwait(false);
                return bulkRemoved;
            }

            long removed = 0;
            foreach (var key in keys)
            {
                ct.ThrowIfCancellationRequested();
                if (await Call(operation, DataOperationEffect.Write, () => _store.Remove(key, container, ct)).ConfigureAwait(false)) removed++;
            }
            return removed;
        }, ct);

    private Task WriteScoped(
        DataOperationContext operation, RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container,
        IReadOnlyDictionary<string, object?> values, CancellationToken ct)
        => WriteScopedWithOutcome(operation, key, record, container, values, ct);

    private async Task<MutationOutcome> WriteScopedWithOutcome(
        DataOperationContext operation, RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container,
        IReadOnlyDictionary<string, object?> values, CancellationToken ct)
    {
        if (_insert is { } insert && _replace is { } replace)
        {
            // Different live bindings can address the same container. Carry ownership into the native mutation as well.
            var guard = ScopeGuard(values);
            for (var attempt = 0; attempt < RevisionRetry.DefaultMaxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var exists = await ReadOwned(operation, key, container, values, ct).ConfigureAwait(false);
                var accepted = await Call(operation, DataOperationEffect.Write, () => exists
                    ? replace.Replace(key, record, guard, container, ct)
                    : insert.Insert(key, record, container, ct)).ConfigureAwait(false);
                if (accepted) return exists ? MutationOutcome.Updated : MutationOutcome.Inserted;
            }

            throw new InvalidOperationException(
                $"Scoped write for '{typeof(TEntity).Name}' key '{key.Text}' did not complete after {RevisionRetry.DefaultMaxAttempts} attempts due to concurrent mutations.");
        }

        if (_revisioned is { } revisioned)
        {
            return await Call(operation, DataOperationEffect.Write, async () =>
            {
                for (var attempt = 0; attempt < RevisionRetry.DefaultMaxAttempts; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    var observed = await revisioned.ReadWithRevision(key, container, ct).ConfigureAwait(false);
                    if (observed is { } existing)
                    {
                        RevisionRetry.AssertOwned(existing.Record, values);
                        if (await revisioned.ReplaceIfRevision(key, record, existing.Revision, container, ct).ConfigureAwait(false))
                            return MutationOutcome.Updated;
                    }
                    else if (_insert is not null)
                    {
                        if (await _insert.Insert(key, record, container, ct).ConfigureAwait(false))
                            return MutationOutcome.Inserted;
                    }
                    else
                    {
                        await WriteSingle(operation, key, record, container, ct).ConfigureAwait(false);
                        return MutationOutcome.Inserted;
                    }
                }

                throw new InvalidOperationException(
                    $"Scoped write for '{typeof(TEntity).Name}' key '{key.Text}' did not complete after {RevisionRetry.DefaultMaxAttempts} attempts due to concurrent mutations.");
            }).ConfigureAwait(false);
        }

        if (_profile.SingleWriterProcess)
        {
            var existed = await ReadOwned(operation, key, container, values, ct).ConfigureAwait(false);
            await WriteSingle(operation, key, record, container, ct).ConfigureAwait(false);
            return existed ? MutationOutcome.Updated : MutationOutcome.Inserted;
        }

        throw Unsupported("shared-row writes guarded across bindings");
    }

    private async Task AssertBatchOwned(
        DataOperationContext operation,
        ContainerName container,
        IEnumerable<RecordKey<TKey>> keys,
        IReadOnlyDictionary<string, object?> values,
        CancellationToken ct)
    {
        if (_bulkRead is { } bulkRead)
        {
            foreach (var keyChunk in DataBatching.Chunk(keys, bulkRead.MaxKeys))
            {
                ct.ThrowIfCancellationRequested();
                var existing = await Call(operation, DataOperationEffect.Read,
                    () => bulkRead.ReadMany(keyChunk, container, ct)).ConfigureAwait(false);
                foreach (var record in existing)
                    if (record is not null)
                        RevisionRetry.AssertOwned(record, values);
            }
            return;
        }

        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            await ReadOwned(operation, key, container, values, ct).ConfigureAwait(false);
        }
    }

    private async Task<bool> ReadOwned(
        DataOperationContext operation, RecordKey<TKey> key, ContainerName container, IReadOnlyDictionary<string, object?> values, CancellationToken ct)
    {
        if (await Call(operation, DataOperationEffect.Read, () => _store.Read(key, container, ct)).ConfigureAwait(false) is not { } existing) return false;
        RevisionRetry.AssertOwned(existing, values);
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

    public IBatchSet<TEntity, TKey> CreateBatch() =>
        new PrimitiveBatch(_atomicBatch is not null, _atomicBatch?.ReportsItemOutcomes ?? false);

    public async Task<BatchResult> SaveBatch(
        DataOperationContext operation, StoreCall call, IBatchSet<TEntity, TKey> batch, BatchOptions? options,
        CancellationToken ct)
    {
        var work = (PrimitiveBatch)batch;
        var hasScopedValues = call.Values is { Count: > 0 };
        var canUseAtomic = _atomicBatch is not null &&
            (!hasScopedValues || (work.Adds.Count == 0 && work.Updates.Count == 0) || (_insert is not null && _replace is not null));
        if (canUseAtomic && _atomicBatch is { } atomic)
        {
            var scopeGuard = hasScopedValues ? ScopeGuard(call.Values!) : null;
            var mutations = new List<AtomicBatchMutation<TEntity, TKey>>(
                work.Adds.Count + work.Updates.Count + work.Deletes.Count + work.GuardedDeletes.Count);
            foreach (var add in work.Adds)
                mutations.Add(new(BatchOperation.Add, Key(add.Id), Record(add, call.Effective), Guard: scopeGuard));
            foreach (var update in work.Updates)
                mutations.Add(new(BatchOperation.Update, Key(update.Id), Record(update, call.Effective), Guard: scopeGuard));
            foreach (var id in work.Deletes)
                mutations.Add(new(BatchOperation.Delete, Key(id), Guard: scopeGuard));
            foreach (var (id, guard) in work.GuardedDeletes)
                mutations.Add(new(BatchOperation.Delete, Key(id), Guard: guard));
            return await Call(operation, DataOperationEffect.Write, () => atomic.WriteAtomic(mutations, Container(operation), ct)).ConfigureAwait(false);
        }

        var adds = work.Adds.Count == 0 ? 0 : await UpsertMany(operation, call, work.Adds, ct).ConfigureAwait(false);
        var updates = work.Updates.Count == 0 ? 0 : await UpsertMany(operation, call, work.Updates, ct).ConfigureAwait(false);
        var deletes = work.Deletes.Count == 0 ? 0 : await DeleteMany(operation, call, work.Deletes, ct).ConfigureAwait(false);
        foreach (var (id, guard) in work.GuardedDeletes)
            if (await ConditionalDelete(operation, call, id, guard, ct).ConfigureAwait(false)) deletes++;
        return new(adds, updates, deletes);
    }

    private sealed class PrimitiveBatch(bool isAtomic, bool reportsItemOutcomes) : IBatchSet<TEntity, TKey>, IConditionalBatchDelete<TEntity, TKey>
    {
        public bool IsAtomic => isAtomic;
        public bool ReportsItemOutcomes => reportsItemOutcomes;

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
