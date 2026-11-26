using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Execution;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Sorting;

namespace Koan.Data.Core;

internal sealed partial class EntityInterceptorPipeline<TEntity, TKey>
{
    // --- operation-semantics override (ARCH-0101 §4) — the soft-delete plane ---

    /// <summary>The delete override for a single keyed delete, or <c>null</c> when none is registered OR this exact
    /// entity is being hard-deleted (a target-scoped <c>.HardDelete()</c> bypass). The mass-delete paths use
    /// <see cref="_deleteOverride"/> directly — there is no batch hard-delete, so they always apply the override.
    /// Either way the read-scoping (IDOR) below is RETAINED — the bypass is plane-specific.</summary>
    private OperationOverrideDescriptor? DeleteOverrideFor(TKey id)
        => _deleteOverride is not null && !OperationOverrideBypass.IsBypassedFor(typeof(TEntity), id)
            ? _deleteOverride
            : null;

    /// <summary>
    /// The rows a soft delete can still change: those not already in the override's state (field absent or different).
    /// A soft delete selects only these, so it counts what it changed, and a mass delete inside a scope that shows
    /// deleted rows (<c>WithDeleted</c>) still runs out of rows instead of rewriting the same page forever (NK-100).
    /// </summary>
    private static Filter NotYetOverridden(OperationOverrideDescriptor ov) => Filter.Any(
        Filter.On(FieldPath.Of(ov.Field), FilterOperator.Exists, FilterValue.Of(false)),
        Filter.On(FieldPath.Of(ov.Field), FilterOperator.Ne, FilterValue.Of(ov.OnDeleteValue)));

    /// <summary>
    /// Re-persist a VISIBLE (already read-scoped) row with the override's state field set (e.g. <c>__deleted=true</c>),
    /// through the UNGUARDED operation-override write channel so the mutable field is injected but never conflict-guarded.
    /// The isolation stamp (tenant) stays GUARDED. The row round-trips through the field transform (plaintext → re-encrypt)
    /// only when one exists (else both are no-ops).
    /// </summary>
    private async Task OverrideUpsert(
        TEntity row,
        OperationOverrideDescriptor ov,
        DataScopeBinding scope,
        CancellationToken ct)
    {
        var context = TransformContextFor(scope);
        Reverse(row, in context);            // ensure plaintext before re-encrypting on write (no-op without a transform)
        WritePlanFor(row).ApplyAll(row);    // identity + [Timestamp(OnSave)] — the override IS a write
        var overrides = new Dictionary<string, object?>(StringComparer.Ordinal) { [ov.Field] = ov.OnDeleteValue };
        var values = CurrentManagedValues(scope);
        var payload = WritePayload(row, in context);
        if (values is null)
            using (ManagedFieldWriteScope.EnterOverrides(overrides)) await _inner.Upsert(payload, ct);
        else
            using (ManagedFieldWriteScope.Enter(values, overrides)) await _inner.Upsert(payload, ct);
    }

    /// <summary>
    /// <see cref="OverrideUpsert"/> for a set: every row is prepared first, then written in ONE native bulk upsert, so a
    /// mass soft delete is atomic wherever the adapter's bulk upsert is and never stops part-way through a loop of
    /// single writes (NK-289). A receipt that does not account for every row is refused with an unknown outcome.
    /// </summary>
    private async Task<int> OverrideUpsertMany(
        IReadOnlyList<TEntity> rows,
        OperationOverrideDescriptor ov,
        DataScopeBinding scope,
        CancellationToken ct)
    {
        if (rows.Count == 0) return 0;
        var context = TransformContextFor(scope);
        var payloads = new List<TEntity>(rows.Count);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            Reverse(row, in context);
            WritePlanFor(row).ApplyAll(row);
            payloads.Add(WritePayload(row, in context));
        }
        var overrides = new Dictionary<string, object?>(StringComparer.Ordinal) { [ov.Field] = ov.OnDeleteValue };
        var values = CurrentManagedValues(scope);
        int reported;
        using (values is null
                   ? ManagedFieldWriteScope.EnterOverrides(overrides)
                   : ManagedFieldWriteScope.Enter(values, overrides))
            reported = await _inner.UpsertMany(payloads, ct);
        if (reported != rows.Count)
            throw new BulkMutationReceiptRejectedException(
                typeof(TEntity).FullName ?? typeof(TEntity).Name,
                rows.Count,
                reported,
                DataCommitOutcome.Unknown);
        return reported;
    }

    // --- writes ---

    private ValueTask<TEntity?> ReadPrior(
        TEntity entity,
        DataScopeBinding scope,
        CancellationToken ct)
        => EqualityComparer<TKey>.Default.Equals(entity.Id, default!)
            ? new ValueTask<TEntity?>((TEntity?)null)
            : new ValueTask<TEntity?>(ReadOne(entity.Id, scope, ct));

    /// <summary>Persist an Upsert under the current managed write scope (the shared tenant/managed-field path).</summary>
    private async Task<TEntity> PersistUpsert(
        TEntity payload,
        DataScopeBinding scope,
        CancellationToken ct)
    {
        var values = CurrentManagedValues(scope);
        try
        {
            if (values is null) return await _inner.Upsert(payload, ct);
            using (ManagedFieldWriteScope.Enter(values)) return await _inner.Upsert(payload, ct);
        }
        catch (Exception error) when (UniqueConflict(error, out var conflict)) { throw conflict; }
    }

    private async Task<TEntity> PersistPreparedUpsert(
        TEntity model,
        DataScopeBinding scope,
        CancellationToken ct)
    {
        WritePlanFor(model).ApplyAll(model);
        ValidateModel(model);

        var token = VersionTokenFor(model);
        if (token is not null)
            return await PersistVersionedUpsert(model, token, scope, ct).ConfigureAwait(false);

        var transformContext = TransformContextFor(scope);
        var payload = WritePayload(model, in transformContext);
        if (ReferenceEquals(payload, model)) return await PersistUpsert(model, scope, ct);
        var persisted = await PersistUpsert(payload, scope, ct).ConfigureAwait(false);
        PropagateGeneratedIdentity(model, persisted);
        return model;
    }

    private static (bool IsInitial, object? Expected, object Next) AdvanceVersionToken(
        Model.VersionTokenSpec token,
        object model)
    {
        var current = token.GetBoxed(model);
        if (token.PropertyType == typeof(long))
        {
            var value = current is long l ? l : 0L;
            return value <= 0
                ? (true, value, 1L)
                : (false, value, checked(value + 1L));
        }

        if (token.PropertyType == typeof(int))
        {
            var value = current is int i ? i : 0;
            return value <= 0
                ? (true, value, 1)
                : (false, value, checked(value + 1));
        }

        var text = current as string;
        return string.IsNullOrEmpty(text)
            ? (true, current, Guid.CreateVersion7().ToString("N"))
            : (false, text, Guid.CreateVersion7().ToString("N"));
    }

    private async Task<TEntity> PersistVersionedUpsert(
        TEntity model,
        Model.VersionTokenSpec token,
        DataScopeBinding scope,
        CancellationToken ct)
    {
        var (isInitial, expected, next) = AdvanceVersionToken(token, model);
        if (!isInitial)
        {
            var capabilities = DataCaps.Describe(_inner, _inner.GetType().Name);
            if (!capabilities.Has(DataCaps.Write.ConditionalReplace) ||
                _inner is not IConditionalWriteRepository<TEntity, TKey> cas)
            {
                throw new NotSupportedException(
                    $"Entity '{typeof(TEntity).Name}' uses [Version] optimistic concurrency, " +
                    $"but adapter '{_inner.GetType().Name}' does not announce '{DataCaps.Write.ConditionalReplace.Id}'.");
            }

            token.SetBoxed(model, next);
            var transformContext = TransformContextFor(scope);
            var payload = WritePayload(model, in transformContext);

            var versionGuard = Filter.Eq(token.PropertyName, expected);
            var readScope = ReadScopeFilter(scope);
            var guard = readScope is not null && !Filter.HasCounterpart(readScope)
                ? Filter.All(versionGuard, readScope)
                : versionGuard;

            var values = CurrentManagedValues(scope);
            bool replaced;
            try
            {
                if (values is null)
                {
                    replaced = await cas.ConditionalReplaceAsync(payload, guard, ct);
                }
                else
                {
                    using (ManagedFieldWriteScope.Enter(values))
                        replaced = await cas.ConditionalReplaceAsync(payload, guard, ct);
                }
            }
            catch (Exception error) when (UniqueConflict(error, out var conflict))
            {
                token.SetBoxed(model, expected);
                throw conflict;
            }
            catch
            {
                token.SetBoxed(model, expected);
                throw;
            }

            if (!replaced)
            {
                token.SetBoxed(model, expected);
                throw new Commands.Refusal(Commands.Reason.Conflict(
                    "concurrency",
                    $"Concurrency conflict on '{typeof(TEntity).Name}' ({token.PropertyName}={expected})."));
            }

            if (!ReferenceEquals(payload, model))
                PropagateGeneratedIdentity(model, payload);
            return model;
        }

        token.SetBoxed(model, next);
        try
        {
            var transformContext = TransformContextFor(scope);
            var payload = WritePayload(model, in transformContext);
            if (ReferenceEquals(payload, model)) return await PersistUpsert(model, scope, ct);
            var persisted = await PersistUpsert(payload, scope, ct).ConfigureAwait(false);
            PropagateGeneratedIdentity(model, persisted);
            return model;
        }
        catch
        {
            token.SetBoxed(model, expected);
            throw;
        }
    }

    private async Task<int> PersistPreparedMany(
        IList<TEntity> models,
        DataScopeBinding scope,
        CancellationToken ct)
    {
        if (models.Count == 0) return 0;
        foreach (var model in models)
        {
            ct.ThrowIfCancellationRequested();
            WritePlanFor(model).ApplyAll(model);
            ValidateModel(model);
        }

        var transformContext = TransformContextFor(scope);
        IList<TEntity> payloads;
        if (AnyFieldTransforms(models))
        {
            var cloned = new List<TEntity>(models.Count);
            for (var i = 0; i < models.Count; i++)
                cloned.Add(WritePayload(models[i], in transformContext));
            payloads = cloned;
        }
        else
        {
            payloads = models;
        }

        var values = CurrentManagedValues(scope);
        int reported;
        try
        {
            reported = values is null
                ? await _inner.UpsertMany(payloads, ct)
                : await PersistScoped();
        }
        catch (Exception error) when (UniqueConflict(error, out var conflict)) { throw conflict; }
        if (reported != models.Count)
            throw new BulkMutationReceiptRejectedException(
                typeof(TEntity).FullName ?? typeof(TEntity).Name,
                models.Count,
                reported,
                DataCommitOutcome.Unknown);
        if (!ReferenceEquals(payloads, models))
        {
            for (var i = 0; i < models.Count; i++)
                PropagateGeneratedIdentity(models[i], payloads[i]);
        }
        return reported;

        async Task<int> PersistScoped()
        {
            using (ManagedFieldWriteScope.Enter(values!))
                return await _inner.UpsertMany(payloads, ct);
        }
    }

    public async Task<TEntity> Upsert(TEntity model, CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Write, "entity upsert", ct);
        var scope = operationScope.Scope;
        if (Lifecycle is not { HasUpsert: true })
        {
            var saved = await PersistPreparedUpsert(model, scope, ct);
            await NotifyChanged(EntityChangeKind.Upserted, saved.Id, saved, scope, ct);
            return saved;
        }

        var context = await Lifecycle.BeginUpsert(model, token => ReadPrior(model, scope, token), ct);
        var persisted = await PersistPreparedUpsert(context.Current, scope, ct);
        await Lifecycle.CompleteUpsert(context, persisted);
        await NotifyChanged(EntityChangeKind.Upserted, context.Current.Id, context.Current, scope, ct);
        return context.Current;
    }

    public async Task<MutationResult<TEntity, TKey>> Insert(TEntity model, CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Write, "entity insert", ct, ensureReadiness: false);
        ArgumentNullException.ThrowIfNull(model);
        if (EntityContext.Current?.Deferring is not null)
            throw new NotSupportedException(
                "Atomic insertion cannot run in a deferred coordination scope. Perform the insertion outside that scope.");
        if (!DataCaps.Describe(_inner, _inner.GetType().Name).Has(DataCaps.Write.InsertOnly) ||
            _inner is not IInsertOnlyRepository<TEntity, TKey> inserts)
            throw new NotSupportedException(
                $"The adapter backing {typeof(TEntity).Name} cannot guarantee atomic insertion for this identity shape. " +
                "Select a connector and identity shape that support insert-only writes.");
        if (_sourcePlan.UsesLegacyProvisioningReadiness) await _inner.EnsureReady(ct);

        // An attempted insert has no prior row. Never turn read visibility into an absence proof,
        // and never fetch a hidden collision into lifecycle state.
        EntityLifecycleContext<TEntity>? context = null;
        if (Lifecycle is { HasUpsert: true })
            context = await Lifecycle.BeginUpsert(model, _ => new ValueTask<TEntity?>((TEntity?)null), ct);
        var current = context?.Current ?? model;
        WritePlanFor(current).ApplyAll(current);
        ValidateModel(current);
        var submittedKey = current.Id;
        var transformContext = TransformContextFor(operationScope.Scope);
        var payload = WritePayload(current, in transformContext);
        if (!EqualityComparer<TKey>.Default.Equals(payload.Id, submittedKey))
            throw new InvalidOperationException("A field transform cannot change an insertion's identity. Preserve the submitted identity in the storage payload.");
        var values = CurrentManagedValues(operationScope.Scope);
        MutationResult<TEntity, TKey> result;
        try
        {
            if (values is null) result = await inserts.Insert(payload, ct);
            else
            {
                using (ManagedFieldWriteScope.Enter(values)) result = await inserts.Insert(payload, ct);
            }
        }
        catch (Exception error) when (UniqueConflict(error, out var conflict)) { throw conflict; }

        if (result is null)
            throw new MutationReceiptRejectedException(typeof(TEntity).FullName ?? typeof(TEntity).Name,
                "Insertion must return a commit receipt.", DataCommitOutcome.Unknown);
        var sameKey = EqualityComparer<TKey>.Default.Equals(result.Key, payload.Id) &&
            (EqualityComparer<TKey>.Default.Equals(submittedKey, default!) ||
             EqualityComparer<TKey>.Default.Equals(submittedKey, result.Key));
        if (sameKey && result.Outcome == MutationOutcome.Conflict &&
            result.CommitOutcome == DataCommitOutcome.NotCommitted && result.Entity is null)
            return result;
        if (!sameKey || EqualityComparer<TKey>.Default.Equals(result.Key, default!) ||
            result.Outcome != MutationOutcome.Inserted || result.CommitOutcome != DataCommitOutcome.Committed ||
            result.Entity is null || !EqualityComparer<TKey>.Default.Equals(result.Entity.Id, result.Key))
            throw new MutationReceiptRejectedException(
                typeof(TEntity).FullName ?? typeof(TEntity).Name,
                "Insertion must report the same identity and either Inserted/Committed or Conflict/NotCommitted without an entity.",
                DataCommitOutcome.Unknown);

        // A transformed payload is detached. Copy only the native generated identity back; its
        // encrypted field values must never become the application or lifecycle result.
        if (!EqualityComparer<TKey>.Default.Equals(current.Id, result.Key))
            SetEntityIdentity(current, result.Key);
        if (context is not null) await Lifecycle!.CompleteUpsert(context, current);
        await NotifyChanged(EntityChangeKind.Upserted, current.Id, current, operationScope.Scope, ct);
        return InScope(result with { Entity = current });
    }

    /// <summary>
    /// The receipt's commit fact as the caller can rely on it: inside a held scope the write has happened and nothing is
    /// committed until the scope commits, so only <c>Commit</c> can report <see cref="DataCommitOutcome.Committed"/> (DATA-0166).
    /// </summary>
    private static MutationResult<TEntity, TKey> InScope(MutationResult<TEntity, TKey> result)
        => EntityContext.Current?.TransactionCoordinator is { IsHeld: true }
            ? result with { CommitOutcome = DataCommitOutcome.NotCommitted }
            : result;

    async Task<MutationResult<TEntity, TKey>> IDataMutationOutcomes<TEntity, TKey>.UpsertWithOutcome(
        TEntity model,
        CancellationToken ct)
    {
        await using var operationScope = await Guard(DataOperationEffect.Write, "entity upsert with outcome", ct);
        var scope = operationScope.Scope;
        var capabilities = DataCaps.Describe(_inner, _inner.GetType().Name);
        if (!capabilities.Has(DataCaps.Write.MutationOutcomes) ||
            _inner is not IMutationOutcomeRepository<TEntity, TKey> outcomes)
            throw new NotSupportedException(
                $"The adapter backing {typeof(TEntity).Name} does not expose exact native upsert outcomes. " +
                "Use Save when insert/update distinction is not required, or route to an adapter that advertises mutation outcomes.");

        EntityLifecycleContext<TEntity>? context = null;
        if (Lifecycle is { HasUpsert: true })
            context = await Lifecycle.BeginUpsert(model, token => ReadPrior(model, scope, token), ct);
        var current = context?.Current ?? model;
        WritePlanFor(current).ApplyAll(current);
        ValidateModel(current);
        var submittedKey = current.Id;
        var transformContext = TransformContextFor(scope);
        var payload = WritePayload(current, in transformContext);
        var values = CurrentManagedValues(scope);
        MutationResult<TEntity, TKey> result;
        try
        {
            if (values is null)
            {
                result = await outcomes.UpsertWithOutcome(payload, ct);
            }
            else
            {
                using (ManagedFieldWriteScope.Enter(values))
                    result = await outcomes.UpsertWithOutcome(payload, ct);
            }
        }
        catch (Exception error) when (UniqueConflict(error, out var conflict)) { throw conflict; }

        var isDefaultSubmitted = EqualityComparer<TKey>.Default.Equals(submittedKey, default!);
        var validKey = result is not null && (isDefaultSubmitted
            ? !EqualityComparer<TKey>.Default.Equals(result.Key, default!) &&
              (result.Entity is null || EqualityComparer<TKey>.Default.Equals(result.Entity.Id, result.Key))
            : EqualityComparer<TKey>.Default.Equals(result.Key, submittedKey));

        if (!validKey ||
            result!.Outcome is not (MutationOutcome.Inserted or MutationOutcome.Updated) ||
            result.CommitOutcome != DataCommitOutcome.Committed)
            throw new MutationReceiptRejectedException(
                typeof(TEntity).FullName ?? typeof(TEntity).Name,
                "A successful native upsert must report the same key, Inserted or Updated, and CommitOutcome=Committed.",
                DataCommitOutcome.Unknown);

        if (isDefaultSubmitted)
        {
            if (result.Entity is not null)
                PropagateGeneratedIdentity(current, result.Entity);
            else
                SetEntityIdentity(current, result.Key);
        }

        if (context is not null) await Lifecycle!.CompleteUpsert(context, current);
        await NotifyChanged(EntityChangeKind.Upserted, current.Id, current, scope, ct);
        return InScope(result with { Entity = current });
    }

    async Task<MutationResult<TEntity, TKey>> IDataMutationOutcomes<TEntity, TKey>.DeleteWithOutcome(
        TKey id,
        CancellationToken ct)
    {
        await using var operationScope = await Guard(DataOperationEffect.Write, "entity delete with outcome", ct);
        var scope = operationScope.Scope;
        var entity = await ReadOne(id, scope, ct);
        if (entity is null)
            return new MutationResult<TEntity, TKey>(
                id, MutationOutcome.Missing, null, DataCommitOutcome.NotCommitted);

        EntityLifecycleContext<TEntity>? context = null;
        if (Lifecycle is { HasRemove: true })
            context = await Lifecycle.BeginRemove(entity, ct);
        var current = context?.Current ?? entity;
        var deleted = await DeleteWithoutLifecycle(current.Id, scope, ct);
        if (!deleted)
            return new MutationResult<TEntity, TKey>(
                id, MutationOutcome.Conflict, current, DataCommitOutcome.NotCommitted);
        if (context is not null) await Lifecycle!.CompleteRemove(context);
        await NotifyChanged(EntityChangeKind.Deleted, current.Id, current, scope, ct);
        return InScope(new MutationResult<TEntity, TKey>(
            current.Id, MutationOutcome.Deleted, current, DataCommitOutcome.Committed));
    }

    public async Task<int> UpsertMany(IEnumerable<TEntity> models, CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Write, "entity batch upsert", ct);
        var scope = operationScope.Scope;
        var list = models as IList<TEntity> ?? models.ToList();
        if (Lifecycle is { HasUpsert: true })
        {
            // Prepare the complete set before the first write so a domain rejection never creates a
            // framework-induced partial batch. Provider failures retain their normal non-transactional semantics.
            var contexts = new List<EntityLifecycleContext<TEntity>>(list.Count);
            foreach (var model in list)
            {
                ct.ThrowIfCancellationRequested();
                contexts.Add(await Lifecycle.BeginUpsert(model, token => ReadPrior(model, scope, token), ct));
            }

            var persisted = contexts.Select(context => context.Current).ToList();
            await PersistPreparedMany(persisted, scope, ct);
            for (var i = 0; i < contexts.Count; i++)
                await Lifecycle.CompleteUpsert(contexts[i], persisted[i]);
            foreach (var item in persisted)
                await NotifyChanged(EntityChangeKind.Upserted, item.Id, item, scope, ct);
            return persisted.Count;
        }
        var count = await PersistPreparedMany(list, scope, ct);
        foreach (var item in list)
            await NotifyChanged(EntityChangeKind.Upserted, item.Id, item, scope, ct);
        return count;
    }

    public async Task<bool> Delete(TKey id, CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Write, "entity delete", ct);
        var scope = operationScope.Scope;
        if (Lifecycle is not { HasRemove: true })
        {
            var deleted = await DeleteWithoutLifecycle(id, scope, ct);
            if (deleted) await NotifyChanged(EntityChangeKind.Deleted, id, null, scope, ct);
            return deleted;
        }

        var entity = await ReadOne(id, scope, ct);
        if (entity is null) return false;
        var context = await Lifecycle.BeginRemove(entity, ct);
        var removed = await DeleteWithoutLifecycle(context.Current.Id, scope, ct);
        if (removed)
        {
            await Lifecycle.CompleteRemove(context);
            await NotifyChanged(EntityChangeKind.Deleted, context.Current.Id, context.Current, scope, ct);
        }
        return removed;
    }

    private async Task<bool> DeleteWithoutLifecycle(
        TKey id,
        DataScopeBinding scope,
        CancellationToken ct)
    {
        var managed = ReadScopeFilter(scope);
        var ov = DeleteOverrideFor(id);   // null when this exact entity is being hard-deleted (target-scoped bypass)
        if (ov is not null)
        {
            // Soft-delete: load the VISIBLE (read-scoped) row, re-persist with the override field set. The load is
            // still IDOR-scoped, so a soft-delete can only soft-remove a row the caller can see.
            var scoped = ScopedById(id, Filter.And(managed, _notYetDeleted)!);
            var res = await RequireQuery().Query(scoped, ct);
            if (res.Items.Count == 0) return false;
            await OverrideUpsert(res.Items[0], ov, scope, ct);
            return true;
        }
        if (managed is null) return await _inner.Delete(id, ct);
        // DATA-0156: the scope travels with the delete, so the store removes the row only if it is still in scope.
        if (StoreScoped(managed) is { } store) return await store.ConditionalDeleteAsync(id, managed, ct);
        // check-then-delete: only an owned row may be deleted by id (IDOR). Not atomic; the diagnostics declare it.
        var res2 = await RequireQuery().Query(ScopedById(id, managed), ct);
        if (res2.Items.Count == 0) return false;
        return await _inner.Delete(id, ct);
    }

    public async Task<int> DeleteMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Write, "entity batch delete", ct);
        var scope = operationScope.Scope;
        var idList = ids as IReadOnlyList<TKey> ?? ids.ToList();
        if (Lifecycle is { HasRemove: true })
            return await DeleteManyWithLifecycle(idList, scope, ct);
        return await DeleteManyWithoutLifecycle(idList, scope, ct);
    }

    private async Task<int> DeleteManyWithLifecycle(
        IReadOnlyList<TKey> ids,
        DataScopeBinding scope,
        CancellationToken ct)
    {
        var existing = await ReadMany(ids, scope, ct);
        var contexts = new List<EntityLifecycleContext<TEntity>>(existing.Count);
        foreach (var entity in existing)
        {
            if (entity is null) continue;
            contexts.Add(await Lifecycle!.BeginRemove(entity, ct));
        }

        var completed = new List<EntityLifecycleContext<TEntity>>(contexts.Count);
        var deleted = await DeleteManyWithoutLifecycle(
            contexts.Select(context => context.Current.Id).ToArray(), scope, ct, notifyChanges: false);
        if (deleted != contexts.Count)
            throw new BulkMutationReceiptRejectedException(
                typeof(TEntity).FullName ?? typeof(TEntity).Name,
                contexts.Count,
                deleted,
                DataCommitOutcome.Unknown);
        completed.AddRange(contexts);
        foreach (var context in completed)
        {
            await Lifecycle!.CompleteRemove(context);
            await NotifyChanged(EntityChangeKind.Deleted, context.Current.Id, context.Current, scope, ct);
        }
        return completed.Count;
    }

    private async Task<int> DeleteManyWithoutLifecycle(
        IReadOnlyList<TKey> idList,
        DataScopeBinding scope,
        CancellationToken ct,
        bool notifyChanges = true)
    {
        var managed = ReadScopeFilter(scope);
        var ov = _deleteOverride;   // mass delete: no batch hard-delete exists, so the override always applies
        if (ov is not null)
        {
            var soft = await ScopedRows(idList, Filter.And(managed, _notYetDeleted)!, ct);
            var softDeleted = await OverrideUpsertMany(soft, ov, scope, ct);
            if (notifyChanges)
            {
                foreach (var row in soft)
                    await NotifyChanged(EntityChangeKind.Deleted, row.Id, row, scope, ct);
            }
            return softDeleted;
        }
        var deleted = await PhysicalDeleteMany(idList, managed, ct);
        if (notifyChanges && deleted > 0)
        {
            foreach (var id in idList)
                await NotifyChanged(EntityChangeKind.Deleted, id, null, scope, ct);
        }
        return deleted;
    }

    /// <summary>Removes the rows among <paramref name="idList"/> the read scope can see, physically: an identity-only
    /// delete with no scope; under one, a delete that carries the scope (DATA-0156), or a check-then-delete (IDOR) on an
    /// adapter that cannot carry it.</summary>
    private async Task<int> PhysicalDeleteMany(IReadOnlyList<TKey> idList, Filter? managed, CancellationToken ct)
    {
        if (managed is null) return await _inner.DeleteMany(idList, ct);
        if (StoreScoped(managed) is { } store) return await store.ConditionalDeleteMany(idList, managed, ct);
        var owned = await VisibleIds(idList, managed, ct);
        return owned.Count == 0 ? 0 : await _inner.DeleteMany(owned, ct);
    }

    private async Task<long> DeleteVisibleInBoundedPages(
        DataScopeBinding scope,
        CancellationToken ct)
    {
        if (typeof(TKey) != typeof(string))
            throw new NotSupportedException(
                $"Semantic mass deletion for '{typeof(TEntity).Name}' requires a provider-stable string Entity identity. " +
                "Delete explicit identities or use a provider-native safe removal contract for this key type.");

        var capabilities = DataCaps.Describe(_inner, _inner.GetType().Name);
        if (!capabilities.Has(DataCaps.Query.ProviderBoundedPaging))
            throw new NotSupportedException(
                $"The adapter backing {typeof(TEntity).Name} cannot execute semantic mass deletion with bounded provider pages. " +
                "Delete explicit identities or route to a provider that advertises provider-bounded paging.");

        var queryRepository = RequireQuery();
        var pageSize = Infrastructure.Constants.Defaults.UnboundedLoopPageSize;
        long total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var managed = Filter.And(ReadScopeFilter(scope), _notYetDeleted);
            var query = QueryDefinition.All
                .WithSort<TEntity>(sort => sort.OrderBy(entity => entity.Id))
                .WithPagination(1, pageSize)
                .WithCountStrategy(null);
            if (managed is not null) query = query.Where(managed);

            var page = await queryRepository.Query(query, ct);
            QueryReceiptValidator.Validate(query, page);
            if (!page.PaginationHandled || !page.SortFullyHandled(query))
                throw new QueryReceiptRejectedException(
                    typeof(TEntity).FullName ?? typeof(TEntity).Name,
                    !page.PaginationHandled ? QueryReceiptAxis.Pagination : QueryReceiptAxis.Sort,
                    "Semantic mass deletion requires one provider-bounded, completely ordered page before each mutation step.");
            if (page.Items.Count == 0) return total;

            var ids = page.Items.Select(entity => entity.Id).ToArray();
            var deleted = Lifecycle is { HasRemove: true }
                ? await DeleteManyWithLifecycle(ids, scope, ct)
                : await DeleteManyWithoutLifecycle(ids, scope, ct);
            if (deleted <= 0)
                throw new BulkMutationReceiptRejectedException(
                    typeof(TEntity).FullName ?? typeof(TEntity).Name,
                    ids.Length,
                    deleted,
                    DataCommitOutcome.Unknown);
            total = checked(total + deleted);
        }
    }

    public async Task<int> DeleteAll(CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Write, "entity delete all", ct);
        var scope = operationScope.Scope;
        var managed = ReadScopeFilter(scope);
        if (Lifecycle is { HasRemove: true } || _deleteOverride is not null || managed is not null ||
            _sourcePlan.StorageLifecycle == StorageLifecycle.External)
            return checked((int)await DeleteVisibleInBoundedPages(scope, ct));
        return await _inner.DeleteAll(ct);
    }

    public async Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default)
    {
        if (strategy == RemoveStrategy.Fast && typeof(IRequiresLifecycleEnforcement).IsAssignableFrom(typeof(TEntity)))
            throw new NotSupportedException(
                $"Fast removal for '{typeof(TEntity).Name}' is unavailable because the entity requires lifecycle enforcement. " +
                "Use Safe or Optimized removal so every mutation crosses its semantic guard.");
        var effect = strategy == RemoveStrategy.Fast
            ? DataOperationEffect.SchemaOrAdmin
            : DataOperationEffect.Write;
        await using var operationScope = await Guard(effect, "entity remove all", ct);
        var scope = operationScope.Scope;
        if (_sourcePlan.StorageLifecycle == StorageLifecycle.External && strategy == RemoveStrategy.Optimized)
            strategy = RemoveStrategy.Safe;
        var managed = ReadScopeFilter(scope);
        if (strategy != RemoveStrategy.Fast &&
            (Lifecycle is { HasRemove: true } || _deleteOverride is not null || managed is not null))
            return await DeleteVisibleInBoundedPages(scope, ct);
        if (managed is null) return await _inner.RemoveAll(strategy, ct);
        // Fast removal cannot preserve a managed scope; Guard already rejected External and this branch refuses
        // to disguise a client scan as optimized work.
        throw new NotSupportedException(
            $"Fast removal for scoped entity '{typeof(TEntity).Name}' cannot preserve the active isolation boundary. " +
            "Use RemoveStrategy.Safe or Optimized so Koan can delete bounded visible pages.");
    }

    // One normalized guard enters before readiness or lifecycle awaits. The optional native primitive
    // never inherits an ordinary upsert fallback or changes the identity selected by the caller.
    public async Task<bool> ConditionalReplaceAsync(TEntity model, Filter guard, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(guard);
        ct.ThrowIfCancellationRequested();
        if (!StableConditionalKey(typeof(TKey)) || EqualityComparer<TKey>.Default.Equals(model.Id, default!) ||
            model.Id is string text && string.IsNullOrWhiteSpace(text))
            throw new NotSupportedException("Conditional replacement requires a non-default immutable scalar identity.");
        if (model.GetType() != typeof(TEntity) || EntityRootDescriptor.For(typeof(TEntity)).IsVariant)
            throw new NotSupportedException("Conditional replacement of Entity variants requires an exact native membership guard and is not supported.");
        var submittedKey = model.Id;
        var routing = EntityContext.Current;
        var frozen = Filter.Snapshot(guard, requireImmutableValues: true)!;
        Filter.RequireRowOnly(frozen, "Conditional replacement");
        var capabilities = DataCaps.Describe(_inner, _inner.GetType().Name);
        if (!capabilities.Has(DataCaps.Write.ConditionalReplace) ||
            _inner is not IConditionalWriteRepository<TEntity, TKey> cas)
            throw new NotSupportedException($"The adapter backing {typeof(TEntity).Name} does not support conditional replacement. Select a supporting connector; ordinary Save cannot preserve the guard.");
        var guardSupport = capabilities.Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None;
        if (FilterSplitter.Split(frozen, guardSupport, typeof(TEntity)).Residual is not null)
            throw new NotSupportedException("Conditional replacement requires a complete native row predicate. CLR or residual guards are not supported.");
        DemandConditionalFields(frozen);
        if (routing?.Deferring is not null)
            throw new NotSupportedException("Conditional replacement cannot run in a deferred coordination scope.");

        await using var operationScope = await Guard(DataOperationEffect.Write, "entity conditional replace", ct, ensureReadiness: false);
        DemandUnscopedConditional(operationScope.Scope);
        if (_sourcePlan.UsesLegacyProvisioningReadiness) await _inner.EnsureReady(ct);
        EntityLifecycleContext<TEntity>? context = null;
        if (Lifecycle is { HasUpsert: true })
            context = await Lifecycle.BeginUpsert(model, token => ReadPrior(model, operationScope.Scope, token), ct);

        var current = context?.Current ?? model;
        WritePlanFor(current).ApplyAll(current);
        ValidateModel(current);
        var transformContext = TransformContextFor(operationScope.Scope);
        var payload = WritePayload(current, in transformContext);
        if (current.GetType() != typeof(TEntity) || payload.GetType() != typeof(TEntity))
            throw new NotSupportedException("Conditional replacement cannot substitute a variant during lifecycle or write preparation.");
        if (!Filter.EquivalentValue(submittedKey, current.Id) ||
            !Filter.EquivalentValue(submittedKey, payload.Id))
            throw new InvalidOperationException("Conditional replacement cannot change the submitted identity during lifecycle or write preparation.");
        if (!Equals(routing, EntityContext.Current) ||
            (_resolveRoute is not null && _resolveRoute()?.RepositoryIdentity != _routeBinding?.RepositoryIdentity))
            throw new InvalidOperationException("Conditional replacement routing changed during preparation. Start a new operation in the intended scope.");
        DemandUnscopedConditional(_scope.Bind("entity conditional replace"));
        ct.ThrowIfCancellationRequested();
        bool replaced;
        try { replaced = await cas.ConditionalReplaceAsync(payload, frozen, ct); }
        catch (Exception error) when (UniqueConflict(error, out var conflict)) { throw conflict; }
        if (replaced && context is not null)
            await Lifecycle!.CompleteUpsert(context, current);
        if (replaced)
            await NotifyChanged(EntityChangeKind.Upserted, current.Id, current, operationScope.Scope, ct);
        return replaced;
    }

    public async Task<bool> ConditionalDeleteAsync(TKey id, Filter guard, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(guard);
        ct.ThrowIfCancellationRequested();
        if (!StableConditionalKey(typeof(TKey)) || EqualityComparer<TKey>.Default.Equals(id, default!) ||
            id is string text && string.IsNullOrWhiteSpace(text))
            throw new NotSupportedException("Conditional deletion requires a non-default immutable scalar identity.");
        if (EntityRootDescriptor.For(typeof(TEntity)).IsVariant)
            throw new NotSupportedException("Conditional deletion of Entity variants requires an exact native membership guard and is not supported.");
        var routing = EntityContext.Current;
        var frozen = Filter.Snapshot(guard, requireImmutableValues: true)!;
        Filter.RequireRowOnly(frozen, "Conditional deletion");
        var capabilities = DataCaps.Describe(_inner, _inner.GetType().Name);
        if (!capabilities.Has(DataCaps.Write.ConditionalDelete) ||
            _inner is not IConditionalDeleteRepository<TEntity, TKey> conditional)
            throw new NotSupportedException($"The adapter backing {typeof(TEntity).Name} does not support conditional deletion. Select a supporting connector; ordinary Delete cannot preserve the guard.");
        var guardSupport = capabilities.Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None;
        if (FilterSplitter.Split(frozen, guardSupport, typeof(TEntity)).Residual is not null)
            throw new NotSupportedException("Conditional deletion requires a complete native row predicate. CLR or residual guards are not supported.");
        DemandConditionalFields(frozen);
        if (routing?.Deferring is not null)
            throw new NotSupportedException("Conditional deletion cannot run in a deferred coordination scope.");

        await using var operationScope = await Guard(DataOperationEffect.Write, "entity conditional delete", ct, ensureReadiness: false);
        // DATA-0156: the active read scope joins the caller's guard in the same statement, so a conditional delete under
        // a scope stays atomic instead of being refused. A scope with a counterpart predicate cannot travel and refuses.
        DemandRowScope(ReadScopeFilter(operationScope.Scope));
        if (_sourcePlan.UsesLegacyProvisioningReadiness) await _inner.EnsureReady(ct);
        var entity = await ReadOne(id, operationScope.Scope, ct);
        if (entity is null) return false;
        EntityLifecycleContext<TEntity>? context = null;
        if (Lifecycle is { HasRemove: true }) context = await Lifecycle.BeginRemove(entity, ct);
        if (context is not null && !EqualityComparer<TKey>.Default.Equals(context.Current.Id, id))
            throw new InvalidOperationException("Conditional deletion lifecycle preparation cannot change the submitted identity.");
        if (!Equals(routing, EntityContext.Current) ||
            (_resolveRoute is not null && _resolveRoute()?.RepositoryIdentity != _routeBinding?.RepositoryIdentity))
            throw new InvalidOperationException("Conditional deletion routing changed during preparation. Start a new operation in the intended scope.");
        var scope = DemandRowScope(ReadScopeFilter(_scope.Bind("entity conditional delete")));
        ct.ThrowIfCancellationRequested();
        var deleted = await conditional.ConditionalDeleteAsync(id, scope is null ? frozen : Filter.All(frozen, scope), ct);
        if (deleted && context is not null) await Lifecycle!.CompleteRemove(context);
        if (deleted) await NotifyChanged(EntityChangeKind.Deleted, entity.Id, entity, operationScope.Scope, ct);
        return deleted;
    }

    private static Filter? DemandRowScope(Filter? scope)
        => Filter.HasCounterpart(scope)
            ? throw new NotSupportedException(
                $"Conditional deletion for '{typeof(TEntity).Name}' cannot carry the active read scope, because it holds a " +
                "counterpart predicate. Use Remove, which checks the scope before it deletes.")
            : scope;

    private void DemandUnscopedConditional(DataScopeBinding scope)
    {
        if (IsReadScoped(scope) || (HasLogicalManaged && CurrentManagedValues(scope) is not null))
            throw new NotSupportedException($"Conditional replacement for '{typeof(TEntity).Name}' cannot preserve the active managed or read scope. Use a qualified unscoped source; ordinary Save cannot preserve the guard.");
    }

    private static bool StableConditionalKey(Type type) => type.IsPrimitive || type.IsEnum ||
        type == typeof(string) || type == typeof(decimal) || type == typeof(Guid) ||
        type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan) ||
        type == typeof(DateOnly) || type == typeof(TimeOnly);

    private static void DemandConditionalFields(Filter filter)
    {
        switch (filter)
        {
            case AllOf all:
                foreach (var item in all.Operands) DemandConditionalFields(item);
                break;
            case AnyOf any:
                foreach (var item in any.Operands) DemandConditionalFields(item);
                break;
            case Not not: DemandConditionalFields(not.Operand); break;
            case FieldFilter field:
                var resolved = FieldPathResolver.Resolve(typeof(TEntity), field.Field);
                if (resolved.IsManaged || resolved.Members.Any(member =>
                        member.IsDefined(typeof(Koan.Data.Abstractions.Annotations.ClassifiedAttribute), inherit: true)))
                    throw new NotSupportedException("Conditional guards cannot compare managed or classified fields. Use an ordinary persisted revision field.");
                break;
        }
    }
}
