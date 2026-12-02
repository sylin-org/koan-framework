using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Core;

internal sealed partial class EntityInterceptorPipeline<TEntity, TKey>
{
    public IBatchSet<TEntity, TKey> CreateBatch() => new BatchInterceptor(this);

    private sealed class BatchInterceptor : IBatchSet<TEntity, TKey>
    {
        /// <summary>The native position of a queued delete that the caller's scope cannot see.</summary>
        private const int NotDispatched = -1;

        private readonly EntityInterceptorPipeline<TEntity, TKey> _outer;
        private IBatchSet<TEntity, TKey>? _native;
        private readonly List<TEntity> _adds = new();
        private readonly List<TEntity> _updates = new();
        private readonly List<TKey> _deletes = new();
        private readonly List<(TKey id, Action<TEntity> mutate)> _mutations = new();
        private readonly List<(BatchOperation Operation, int LocalIndex)> _logicalOperations = new();
        private bool _savingOrSaved;

        public BatchInterceptor(EntityInterceptorPipeline<TEntity, TKey> outer)
        {
            _outer = outer;
        }

        private IBatchSet<TEntity, TKey> NativeBatch()
            // Native construction is lazy so a forbidden source still rejects at Guard before its inner
            // repository is touched. Once inspected or saved, retain the one plan that was described.
            => _native ??= _outer._inner.CreateBatch()
                ?? throw new InvalidOperationException(
                    $"Repository for {typeof(TEntity).Name} returned a null batch set.");

        public BatchExecutionCapabilities ExecutionCapabilities
        {
            get
            {
                var capabilities = NativeBatch().ExecutionCapabilities;
                if (!DataCaps.Describe(_outer._inner, _outer._inner.GetType().Name)
                        .Has(DataCaps.Write.AtomicBatch))
                    capabilities &= ~BatchExecutionCapabilities.Atomic;
                if (_outer._deleteOverride is not null && _deletes.Count != 0)
                    capabilities &= ~(BatchExecutionCapabilities.Atomic |
                                      BatchExecutionCapabilities.CompleteItemOutcomes);
                return capabilities;
            }
        }

        public IBatchSet<TEntity, TKey> Add(TEntity entity)
        {
            _logicalOperations.Add((BatchOperation.Add, _adds.Count));
            _adds.Add(entity);
            return this;
        }

        public IBatchSet<TEntity, TKey> Update(TEntity entity)
        {
            _logicalOperations.Add((BatchOperation.Update, _updates.Count));
            _updates.Add(entity);
            return this;
        }

        public IBatchSet<TEntity, TKey> Delete(TKey id)
        {
            _logicalOperations.Add((BatchOperation.Delete, _deletes.Count));
            _deletes.Add(id);
            return this;
        }

        public IBatchSet<TEntity, TKey> Update(TKey id, Action<TEntity> mutate)
        {
            _logicalOperations.Add((BatchOperation.Mutate, _mutations.Count));
            _mutations.Add((id, mutate));
            return this;
        }

        public IBatchSet<TEntity, TKey> Clear()
        {
            _adds.Clear();
            _updates.Clear();
            _deletes.Clear();
            _mutations.Clear();
            _logicalOperations.Clear();
            return this;
        }

        public async Task<BatchResult> Save(BatchOptions? options = null, CancellationToken ct = default)
        {
            if (_deletes.Count != 0) _outer.DemandDeleteAdmissible("entity batch");
            await using var onDeleteHorizon = _deletes.Count == 0
                ? Routing.DataMultiOperationLease.Empty
                : await _outer.EnterOnDeleteHorizonIfNeeded("entity batch", ct);
            await using var operationScope = await _outer.Guard(DataOperationEffect.Write, "entity batch", ct);
            var scope = operationScope.Scope;
            if (_savingOrSaved)
                throw new InvalidOperationException("A batch can be saved once. Create a new Entity batch for later work.");
            _savingOrSaved = true;

            var operationCount = checked(_adds.Count + _updates.Count + _mutations.Count + _deletes.Count);
            var explicitUpdateCount = _updates.Count;
            if (options?.MaxItems is <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), "BatchOptions.MaxItems must be positive when specified.");
            if (options?.MaxItems is { } maxItems && operationCount > maxItems)
                throw new InvalidOperationException(
                    $"The batch contains {operationCount} operations, exceeding its explicit limit of {maxItems}. " +
                    "Split the work into smaller batches.");
            if (!string.IsNullOrWhiteSpace(options?.IdempotencyKey))
                throw new NotSupportedException(
                    "Entity batches do not yet expose a proved idempotency contract. Remove IdempotencyKey; a dispatched batch is never replayed.");

            // Qualify the retained native batch before deferred loads or Lifecycle callbacks. Construction is a
            // pure execution-plan step; a provider must not open a resource or dispatch work from CreateBatch().
            var native = NativeBatch();
            var nativeCapabilities = native.ExecutionCapabilities;
            if (options?.RequireAtomic == true)
            {
                var advertised = DataCaps.Describe(_outer._inner, _outer._inner.GetType().Name)
                    .Has(DataCaps.Write.AtomicBatch);
                if (!advertised || !nativeCapabilities.HasFlag(BatchExecutionCapabilities.Atomic))
                    throw new NotSupportedException(
                        $"The adapter backing {typeof(TEntity).Name} does not expose a proved native atomic batch boundary. " +
                        "Remove RequireAtomic or route the Entity to an adapter that advertises and executes atomic batches.");
                if (_outer._deleteOverride is not null && _deletes.Count != 0)
                    throw new NotSupportedException(
                        $"Atomic batch removal is not available for soft-deleted entity '{typeof(TEntity).Name}'. " +
                        "Use a non-atomic batch or a native transaction that explicitly composes the updates.");
            }

            if (_mutations.Count != 0)
            {
                for (var mutationIndex = 0; mutationIndex < _mutations.Count; mutationIndex++)
                {
                    var (id, mutate) = _mutations[mutationIndex];
                    ct.ThrowIfCancellationRequested();
                    // Managed-scoped load (IDOR): a mutate-by-id never loads (and so never re-stamps) another scope's row.
                    var current = await _outer.ReadOne(id, scope, ct);
                    if (current is null)
                        throw new BatchMutationTargetNotFoundException(
                            typeof(TEntity).FullName ?? typeof(TEntity).Name,
                            mutationIndex);
                    mutate(current);
                    _updates.Add(current);
                }
            }

            var addContexts = new List<EntityLifecycleContext<TEntity>>(_adds.Count);
            var updateContexts = new List<EntityLifecycleContext<TEntity>>(_updates.Count);
            if (_outer.Lifecycle is { HasUpsert: true })
            {
                foreach (var entity in _adds)
                    addContexts.Add(await _outer.Lifecycle.BeginUpsert(
                        entity,
                        token => _outer.ReadPrior(entity, scope, token),
                        ct));
                foreach (var entity in _updates)
                    updateContexts.Add(await _outer.Lifecycle.BeginUpsert(
                        entity,
                        token => _outer.ReadPrior(entity, scope, token),
                        ct));
            }

            // A batch delete removes exactly what the single scoped Delete would (DATA-0124). Native deletes match on
            // identity alone, so an id outside the caller's managed or read scope is never dispatched; it reports
            // Missing, as the single Delete reports false. deleteSlots maps each queued delete to its native position.
            // A soft remove is lowered below through the canonical remove path, which scopes each id itself.
            var lowerSoftDeletes = _outer._deleteOverride is not null && _deletes.Count != 0;
            var removeContexts = new List<EntityLifecycleContext<TEntity>>(_deletes.Count);
            var deletes = new List<TKey>(_deletes.Count);
            var deleteSlots = new int[_deletes.Count];
            // DATA-0156: where the native batch can guard a delete, each dispatched delete carries the read scope, so the
            // store removes a row only if it is still in scope and the receipt reports what it removed.
            var deleteScope = lowerSoftDeletes || _deletes.Count == 0 ? null : _outer.ReadScopeFilter(scope);
            var guardedNative = deleteScope is not null && _outer.StoreScoped(deleteScope) is not null
                ? native as IConditionalBatchDelete<TEntity, TKey>
                : null;
            if (_outer.Lifecycle is { HasRemove: true })
            {
                for (var i = 0; i < _deletes.Count; i++)
                {
                    var entity = await _outer.ReadOne(_deletes[i], scope, ct);
                    if (entity is null)
                    {
                        deleteSlots[i] = NotDispatched;
                        continue;
                    }
                    var context = await _outer.Lifecycle.BeginRemove(entity, ct);
                    removeContexts.Add(context);
                    deleteSlots[i] = deletes.Count;
                    deletes.Add(context.Current.Id);
                }
            }
            else
            {
                // A guarded delete needs no visibility read: an id outside the scope deletes nothing and reports Missing.
                var visible = deleteScope is null || guardedNative is not null
                    ? null
                    : (await _outer.VisibleIds(_deletes, deleteScope, ct)).ToHashSet();
                for (var i = 0; i < _deletes.Count; i++)
                {
                    if (visible is not null && !visible.Contains(_deletes[i]))
                    {
                        deleteSlots[i] = NotDispatched;
                        continue;
                    }
                    deleteSlots[i] = deletes.Count;
                    deletes.Add(_deletes[i]);
                }
            }

            var adds = addContexts.Count == 0 ? _adds : addContexts.Select(context => context.Current).ToList();
            var updates = updateContexts.Count == 0 ? _updates : updateContexts.Select(context => context.Current).ToList();

            // A batch is still an Entity write: apply the same compiled identity/timestamp contributors and validation as Upsert.
            foreach (var entity in adds) { ct.ThrowIfCancellationRequested(); _outer.WritePlanFor(entity).ApplyAll(entity); _outer.ValidateModel(entity); }
            foreach (var entity in updates) { ct.ThrowIfCancellationRequested(); _outer.WritePlanFor(entity).ApplyAll(entity); _outer.ValidateModel(entity); }

            // Partition adds/updates into native batch writes vs non-initial [Version] updates (which require CAS verification).
            var casUpdates = new List<(TEntity Entity, Model.VersionTokenSpec Token, object? Expected, object Next, bool IsAdd, int ListIndex)>();
            var nativeVersionRestores = new List<(TEntity Entity, Model.VersionTokenSpec Token, object? Expected, bool IsAdd, int NativeIndex)>();
            var addSlots = new int[adds.Count];
            var updateSlots = new int[updates.Count];
            var nativeAdds = new List<TEntity>(adds.Count);
            var nativeUpdates = new List<TEntity>(updates.Count);

            for (var i = 0; i < adds.Count; i++)
            {
                var entity = adds[i];
                var token = _outer.VersionTokenFor(entity);
                if (token is not null)
                {
                    var (isInitial, expected, next) = AdvanceVersionToken(token, entity);
                    if (!isInitial)
                    {
                        _ = _outer.RequireVersionedCasRepository();
                        addSlots[i] = NotDispatched;
                        casUpdates.Add((entity, token, expected, next, true, i));
                        continue;
                    }
                    token.SetBoxed(entity, next);
                    nativeVersionRestores.Add((entity, token, expected, true, nativeAdds.Count));
                }
                addSlots[i] = nativeAdds.Count;
                nativeAdds.Add(entity);
            }

            for (var i = 0; i < updates.Count; i++)
            {
                var entity = updates[i];
                var token = _outer.VersionTokenFor(entity);
                if (token is not null)
                {
                    var (isInitial, expected, next) = AdvanceVersionToken(token, entity);
                    if (!isInitial)
                    {
                        _ = _outer.RequireVersionedCasRepository();
                        updateSlots[i] = NotDispatched;
                        casUpdates.Add((entity, token, expected, next, false, i));
                        continue;
                    }
                    token.SetBoxed(entity, next);
                    nativeVersionRestores.Add((entity, token, expected, false, nativeUpdates.Count));
                }
                updateSlots[i] = nativeUpdates.Count;
                nativeUpdates.Add(entity);
            }

            if (options?.RequireAtomic == true && casUpdates.Count > 0 &&
                (casUpdates.Count > 1 || nativeAdds.Count != 0 || nativeUpdates.Count != 0 || deletes.Count != 0))
            {
                foreach (var entry in nativeVersionRestores)
                    entry.Token.SetBoxed(entry.Entity, entry.Expected);
                throw new NotSupportedException(
                    $"Atomic batch execution is not available when combining multiple operations with [Version] optimistic concurrency on '{typeof(TEntity).Name}'. " +
                    "Use a held transaction (EntityContext.Hold) or a non-atomic batch.");
            }

            // Field transform (ARCH-0098 Blocker 1): the native batch persists transformed CLONES, so a batch write —
            // unlike a [Timestamp] stamp — never lands plaintext at rest. The caller's add/update instances stay plaintext.
            var transformContext = TransformContextFor(scope);
            var addPayloads = new List<TEntity>(nativeAdds.Count);
            var updatePayloads = new List<TEntity>(nativeUpdates.Count);
            foreach (var entity in nativeAdds)
            {
                var payload = _outer.WritePayload(entity, in transformContext);
                addPayloads.Add(payload);
                native.Add(payload);
            }
            foreach (var entity in nativeUpdates)
            {
                var payload = _outer.WritePayload(entity, in transformContext);
                updatePayloads.Add(payload);
                native.Update(payload);
            }

            // A soft remove is an update, not a native delete. Lower it through the canonical remove path so
            // operation overrides, managed scope and Lifecycle retain exactly the same meaning as Entity.Remove().
            // This necessarily spans multiple writes; fail closed when the caller explicitly requires atomicity.
            if (deletes.Count > 0 && Model.EntityShape<TEntity>.Current.HasOnDeletePolicies && !Transfers.TransferFidelityScope.IsExact)
            {
                var visibleDeletes = deleteScope is not null && guardedNative is not null
                    ? await _outer.VisibleIds(deletes, deleteScope, ct)
                    : deletes;
                if (visibleDeletes.Count > 0)
                    await _outer.EnforceOnDeletePolicies(visibleDeletes, scope, ct);
            }

            IReadOnlyList<TEntity?>? deletePriors = null;
            if (removeContexts.Count == 0 && deletes.Count > 0 &&
                _outer._changeSinks.Length > 0 && !Transfers.TransferFidelityScope.IsExact && _outer.StreamsChangesFor(null))
            {
                deletePriors = await _outer.ReadMany(deletes, scope, ct);
            }

            if (!lowerSoftDeletes)
                foreach (var id in deletes)
                    if (guardedNative is not null) guardedNative.DeleteIf(id, deleteScope!);
                    else native.Delete(id);

            var casUpdated = 0;
            if (casUpdates.Count > 0)
            {
                try
                {
                    foreach (var entry in casUpdates)
                    {
                        await _outer.ExecuteVersionedConditionalReplaceAsync(
                            entry.Entity, entry.Token, entry.Expected, entry.Next, scope, ct).ConfigureAwait(false);
                        casUpdated++;
                    }
                }
                catch
                {
                    foreach (var entry in nativeVersionRestores)
                        entry.Token.SetBoxed(entry.Entity, entry.Expected);
                    throw;
                }
            }

            var hasNativeOps = nativeAdds.Count != 0 || nativeUpdates.Count != 0 || (!lowerSoftDeletes && deletes.Count != 0);
            var values = _outer.CurrentManagedValues(scope);
            BatchResult result;
            if (!hasNativeOps && casUpdated > 0)
            {
                result = new BatchResult(Added: 0, Updated: casUpdated, Deleted: 0)
                {
                    CommitOutcome = DataCommitOutcome.Committed,
                    Atomicity = casUpdated == 1 ? BatchAtomicity.Atomic : BatchAtomicity.NotGuaranteed
                };
            }
            else
            {
                try
                {
                    if (values is null) result = await native.Save(options, ct);
                    else
                    {
                        // Stamp-AND-verify the whole batch under one scope (all rows share the ambient managed value).
                        using (ManagedFieldWriteScope.Enter(values))
                            result = await native.Save(options, ct);
                    }
                }
                catch (Exception error) when (_outer.UniqueConflict(error, out var conflict))
                {
                    foreach (var entry in nativeVersionRestores)
                        entry.Token.SetBoxed(entry.Entity, entry.Expected);
                    throw conflict;
                }
                catch
                {
                    foreach (var entry in nativeVersionRestores)
                        entry.Token.SetBoxed(entry.Entity, entry.Expected);
                    throw;
                }
            }

            if (result.Added < 0 || result.Updated < 0 || result.Deleted < 0)
                throw new BatchReceiptRejectedException(
                    typeof(TEntity).FullName ?? typeof(TEntity).Name,
                    "Affected counts cannot be negative.",
                    DataCommitOutcome.Unknown);
            if (result.CommitOutcome != DataCommitOutcome.Committed)
                throw new BatchReceiptRejectedException(
                    typeof(TEntity).FullName ?? typeof(TEntity).Name,
                    "A successfully returned batch must report CommitOutcome=Committed.",
                    result.CommitOutcome);
            if (options?.RequireAtomic == true && result.Atomicity != BatchAtomicity.Atomic)
                throw new BatchReceiptRejectedException(
                    typeof(TEntity).FullName ?? typeof(TEntity).Name,
                    "A required atomic execution must return Atomicity=Atomic.",
                    DataCommitOutcome.Unknown);
            if (result.HasCompleteItemOutcomes &&
                !nativeCapabilities.HasFlag(BatchExecutionCapabilities.CompleteItemOutcomes))
                throw new BatchReceiptRejectedException(
                    typeof(TEntity).FullName ?? typeof(TEntity).Name,
                    "Complete item outcomes were reported by a batch that did not qualify that execution seam.",
                    DataCommitOutcome.Unknown);

            for (var i = 0; i < nativeAdds.Count; i++)
                _outer.PropagateGeneratedIdentity(nativeAdds[i], addPayloads[i]);
            for (var i = 0; i < nativeUpdates.Count; i++)
                _outer.PropagateGeneratedIdentity(nativeUpdates[i], updatePayloads[i]);

            var completedRemoves = removeContexts;
            BatchItemResult[]? completeNativeItems = null;
            if ((hasNativeOps || casUpdated == 0) && nativeCapabilities.HasFlag(BatchExecutionCapabilities.CompleteItemOutcomes) && !lowerSoftDeletes)
            {
                ValidateCompleteOutcomes(result, nativeAdds.Count, nativeUpdates.Count, deletes.Count);
                var byNativeIndex = new BatchItemResult[result.Items.Count];
                foreach (var item in result.Items) byNativeIndex[item.Index] = item;
                completeNativeItems = byNativeIndex;
                foreach (var entry in nativeVersionRestores)
                {
                    var nativeIdx = entry.IsAdd ? entry.NativeIndex : nativeAdds.Count + entry.NativeIndex;
                    if (byNativeIndex[nativeIdx].Outcome != BatchItemOutcome.Applied)
                        entry.Token.SetBoxed(entry.Entity, entry.Expected);
                }
                // A dispatched delete the store reports Missing (removed concurrently) removed nothing, so its
                // AfterRemove does not run — the single Delete completes only when the row was removed.
                if (removeContexts.Count != 0)
                    completedRemoves = removeContexts
                        .Where((_, slot) =>
                            byNativeIndex[nativeAdds.Count + nativeUpdates.Count + slot].Outcome == BatchItemOutcome.Applied)
                        .ToList();
                result = result with
                {
                    Updated = result.Updated + casUpdated,
                    Atomicity = casUpdated > 0 ? BatchAtomicity.NotGuaranteed : result.Atomicity,
                    HasCompleteItemOutcomes = true,
                    Items = RemapCompleteOutcomes(byNativeIndex, explicitUpdateCount, nativeAdds.Count, nativeUpdates.Count, addSlots, updateSlots, deleteSlots)
                };
            }
            else if (hasNativeOps && casUpdated > 0)
            {
                result = result with
                {
                    Updated = result.Updated + casUpdated,
                    Atomicity = BatchAtomicity.NotGuaranteed
                };
            }

            if (lowerSoftDeletes)
            {
                completedRemoves = new List<EntityLifecycleContext<TEntity>>(removeContexts.Count);
                if (removeContexts.Count != 0)
                {
                    foreach (var context in removeContexts)
                        if (await _outer.DeleteWithoutLifecycle(context.Current.Id, scope, ct))
                            completedRemoves.Add(context);
                }
                else
                {
                    // One scoped read and one bulk override write for the whole set (NK-289).
                    var deleted = deletes.Count == 0 ? 0 : await _outer.DeleteManyWithoutLifecycle(deletes, scope, ct, notifyChanges: false, enforceOnDelete: false);
                    result = result with
                    {
                        Deleted = deleted,
                        Atomicity = BatchAtomicity.NotGuaranteed,
                        HasCompleteItemOutcomes = false,
                        Items = Array.Empty<BatchItemResult>()
                    };
                }

                if (removeContexts.Count != 0)
                    result = result with
                    {
                        Deleted = completedRemoves.Count,
                        Atomicity = BatchAtomicity.NotGuaranteed,
                        HasCompleteItemOutcomes = false,
                        Items = Array.Empty<BatchItemResult>()
                    };
            }

            if (_outer.Lifecycle is { } lifecycle)
            {
                // The batch is durable: release its leases before AfterUpsert / AfterRemove (dogfood #6, DATA-0184).
                await ReleaseBeforeCompletion(operationScope);
                await ReleaseBeforeCompletion(onDeleteHorizon);
                for (var i = 0; i < addContexts.Count; i++)
                    await lifecycle.CompleteUpsert(addContexts[i], adds[i]);
                for (var i = 0; i < updateContexts.Count; i++)
                    await lifecycle.CompleteUpsert(updateContexts[i], updates[i]);
                // NK-302: without per-item outcomes the count is the only fact. A shortfall cannot say which remove
                // completed, so none completes and the receipt is refused, as DeleteMany refuses the same mismatch.
                if (!result.HasCompleteItemOutcomes && !lowerSoftDeletes &&
                    removeContexts.Count != 0 && result.Deleted != removeContexts.Count)
                    throw new BatchReceiptRejectedException(
                        typeof(TEntity).FullName ?? typeof(TEntity).Name,
                        $"The store deleted {result.Deleted} of {removeContexts.Count} removes and reported no per-item " +
                        "outcomes, so the removes that completed cannot be identified and AfterRemove did not run.",
                        DataCommitOutcome.Unknown);
                foreach (var context in completedRemoves)
                    await lifecycle.CompleteRemove(context);
            }

            if (_outer._changeSinks.Length > 0 && !Transfers.TransferFidelityScope.IsExact)
            {
                for (var i = 0; i < adds.Count; i++)
                {
                    if (addSlots[i] == NotDispatched || completeNativeItems is null || completeNativeItems[addSlots[i]].Outcome == BatchItemOutcome.Applied)
                        await _outer.NotifyChanged(EntityChangeKind.Upserted, adds[i].Id, adds[i], scope, ct);
                }

                for (var i = 0; i < updates.Count; i++)
                {
                    if (updateSlots[i] == NotDispatched || completeNativeItems is null || completeNativeItems[nativeAdds.Count + updateSlots[i]].Outcome == BatchItemOutcome.Applied)
                        await _outer.NotifyChanged(EntityChangeKind.Upserted, updates[i].Id, updates[i], scope, ct);
                }

                if (removeContexts.Count != 0)
                {
                    foreach (var context in completedRemoves)
                        await _outer.NotifyChanged(EntityChangeKind.Deleted, context.Current.Id, context.Current, scope, ct);
                }
                else if (result.Deleted > 0)
                {
                    for (var i = 0; i < deletes.Count; i++)
                    {
                        if (completeNativeItems is null || completeNativeItems[nativeAdds.Count + nativeUpdates.Count + i].Outcome == BatchItemOutcome.Applied)
                        {
                            var prior = deletePriors is not null && i < deletePriors.Count ? deletePriors[i] : null;
                            if (deletePriors is not null && prior is null && completeNativeItems is null) continue;
                            await _outer.NotifyChanged(EntityChangeKind.Deleted, deletes[i], prior, scope, ct);
                        }
                    }
                }
            }

            return EntityContext.Current?.TransactionCoordinator is { IsHeld: true }
                ? result with { CommitOutcome = DataCommitOutcome.NotCommitted }
                : result;
        }

        private IReadOnlyList<BatchItemResult> RemapCompleteOutcomes(
            BatchItemResult[] byNativeIndex,
            int explicitUpdateCount,
            int addCount,
            int updateCount,
            int[] addSlots,
            int[] updateSlots,
            int[] deleteSlots)
        {
            var logical = new BatchItemResult[_logicalOperations.Count];
            for (var logicalIndex = 0; logicalIndex < _logicalOperations.Count; logicalIndex++)
            {
                var (operation, localIndex) = _logicalOperations[logicalIndex];
                var outcome = operation switch
                {
                    BatchOperation.Add => addSlots[localIndex] == NotDispatched
                        ? BatchItemOutcome.Applied
                        : byNativeIndex[addSlots[localIndex]].Outcome,
                    BatchOperation.Update => updateSlots[localIndex] == NotDispatched
                        ? BatchItemOutcome.Applied
                        : byNativeIndex[addCount + updateSlots[localIndex]].Outcome,
                    BatchOperation.Mutate => updateSlots[explicitUpdateCount + localIndex] == NotDispatched
                        ? BatchItemOutcome.Applied
                        : byNativeIndex[addCount + updateSlots[explicitUpdateCount + localIndex]].Outcome,
                    BatchOperation.Delete => deleteSlots[localIndex] == NotDispatched
                        ? BatchItemOutcome.Missing
                        : byNativeIndex[addCount + updateCount + deleteSlots[localIndex]].Outcome,
                    _ => throw new ArgumentOutOfRangeException(nameof(operation))
                };
                logical[logicalIndex] = new BatchItemResult(logicalIndex, operation, outcome);
            }
            return logical;
        }

        private static void ValidateCompleteOutcomes(
            BatchResult result,
            int addCount,
            int updateCount,
            int deleteCount)
        {
            var nativeOperationCount = checked(addCount + updateCount + deleteCount);
            // A batch whose every operation was out of scope dispatches nothing; an empty native receipt is complete.
            if (nativeOperationCount == 0 && result.Items.Count == 0 &&
                result.Added == 0 && result.Updated == 0 && result.Deleted == 0)
                return;
            if (!result.HasCompleteItemOutcomes || result.Items.Count != nativeOperationCount)
                throw Rejected("A complete-outcome batch must return one item for every native operation.");

            var seen = new bool[nativeOperationCount];
            var added = 0;
            var updated = 0;
            var deleted = 0;
            foreach (var item in result.Items)
            {
                if (item.Index < 0 || item.Index >= nativeOperationCount || seen[item.Index])
                    throw Rejected("Batch item indexes must be unique, contiguous native-operation positions.");
                seen[item.Index] = true;
                if (item.Outcome == BatchItemOutcome.Unknown)
                    throw Rejected("A successful complete-outcome batch cannot contain Unknown item outcomes.");
                var expectedOperation = item.Index < addCount
                    ? BatchOperation.Add
                    : item.Index < addCount + updateCount
                        ? BatchOperation.Update
                        : BatchOperation.Delete;
                if (item.Operation != expectedOperation)
                    throw Rejected("Batch item operations must match the qualified native add/update/delete positions.");
                if (item.Outcome != BatchItemOutcome.Applied) continue;
                switch (item.Operation)
                {
                    case BatchOperation.Add: added++; break;
                    case BatchOperation.Update:
                    case BatchOperation.Mutate: updated++; break;
                    case BatchOperation.Delete: deleted++; break;
                }
            }

            if (added != result.Added || updated != result.Updated || deleted != result.Deleted)
                throw Rejected("Affected counts must equal the applied per-operation outcomes.");
            return;

            static BatchReceiptRejectedException Rejected(string correction)
                => new(
                    typeof(TEntity).FullName ?? typeof(TEntity).Name,
                    correction,
                    DataCommitOutcome.Unknown);
        }
    }
}
