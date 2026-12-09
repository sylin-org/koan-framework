using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koan.Cache.Abstractions.Policies;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Entity;
using Koan.Cache.Stores;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Stores;
using Koan.Data.Core.Transactions;
using Microsoft.Extensions.Logging;

namespace Koan.Cache.Decorators;

/// <summary>
/// The Entity cache on the store path (adapter convergence D5c1): it answers an identity read from the cache and keeps
/// the entries true after each write, and forwards every other store call untouched. It reads the operation it is
/// handed, never the ambient: the cache behaviour and the uncommitted scope are the ones captured at the operation's
/// entry.
/// </summary>
internal sealed class CachedPath<TEntity, TKey> : IStorePath<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly IStorePath<TEntity, TKey> _inner;
    private readonly CacheClient _cacheClient;
    private readonly CachePolicyDescriptor _entityPolicy;
    private readonly EntityCachePlan.Resolution _plan;
    private readonly ILogger<CachedPath<TEntity, TKey>> _logger;
    private readonly string _entityName;
    private readonly string? _routeNamespace;
    private readonly string _entityTag;

    public CachedPath(
        IStorePath<TEntity, TKey> inner,
        CacheClient cacheClient,
        EntityCachePlan.Resolution plan,
        DataRepositoryDecorationContext decorationContext,
        ILogger<CachedPath<TEntity, TKey>> logger)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _cacheClient = cacheClient ?? throw new ArgumentNullException(nameof(cacheClient));
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        ArgumentNullException.ThrowIfNull(decorationContext);
        _routeNamespace = string.IsNullOrWhiteSpace(decorationContext.RouteNamespace)
            ? null
            : decorationContext.RouteNamespace;
        _entityPolicy = plan.Policy;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _entityName = plan.EntityName;
        // NK-040: every entry this cache writes for the entity carries one entity tag, so a mass delete can retire them
        // all without enumerating ids. The tag is bound to the active segmentation exactly like the entry keys.
        _entityTag = $"koan:entity:{_routeNamespace ?? "default"}:{_entityName}";
    }

    /// <summary>The policy's entry options plus the entity tag every cached entry carries.</summary>
    private CacheEntryOptions EntryOptions() => _entityPolicy.ToOptions().WithTags(_entityTag);

    /// <summary>
    /// Retire every cached entry of the entity. Mass deletes and row-changing instructions cannot name the ids they
    /// removed, so they flush the entity tag rather than leave deleted rows served until their TTL (NK-040).
    /// </summary>
    private async ValueTask FlushEntity(DataOperationContext operation, CancellationToken ct)
    {
        if (_entityPolicy.Strategy is CacheStrategy.NoCache) return;
        if (operation.Uncommitted is { } scope)
        {
            CacheCommitRetirement.For(scope).EnqueueTag(_cacheClient, typeof(TEntity), _entityTag);
            return;
        }
        await _cacheClient.FlushTags([_entityTag], typeof(TEntity), ct);
    }

    private async Task<T> FlushingAfter<T>(DataOperationContext operation, Func<Task<T>> call, CancellationToken ct)
    {
        T result;
        try
        {
            result = await call();
        }
        catch
        {
            // A failed mass delete may still have removed rows; never leave them cached.
            await FlushEntity(operation, CancellationToken.None);
            throw;
        }
        await FlushEntity(operation, ct);
        return result;
    }

    private static bool ChangesRows(Instruction instruction) =>
        instruction.Name is not (DataInstructions.EnsureCreated or RelationalInstructions.SchemaEnsureCreated or
            RelationalInstructions.SchemaValidate) &&
        instruction.EffectiveEffect() != Koan.Data.Abstractions.Sources.DataOperationEffect.Read;

    public StorePathCapabilities<TEntity> Capabilities => _inner.Capabilities;

    public IDisposable? Enter(DataOperationContext operation) => _inner.Enter(operation);

    public Task EnsureReady(DataOperationContext operation, CancellationToken ct) => _inner.EnsureReady(operation, ct);

    public CounterpartQueryTarget BindCounterpartTarget(DataOperationContext operation)
        => _inner.BindCounterpartTarget(operation);

    public ValueTask<bool> IdentityIsStoreGenerated(DataOperationContext operation, CancellationToken ct)
        => _inner.IdentityIsStoreGenerated(operation, ct);

    public bool TryComposeAnalytics(
        DataOperationContext operation,
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        Filter? scope,
        out AnalyticsSql sql,
        out string? corrective)
        => _inner.TryComposeAnalytics(operation, question, parameterValues, scope, out sql, out corrective);

    // --- reads ---

    public async Task<TEntity?> Get(DataOperationContext operation, TKey id, CancellationToken ct)
    {
        // The cache sits below Data's canonical read fold. A dynamic request predicate therefore has to bypass the
        // global id entry here, before a cache hit can short-circuit the scoped store read. The rows of a held
        // transaction, or of an atomic commit dispatching its operations, are visible to its own flow alone and may yet
        // roll back (DATA-0166), so the shared cache does not answer for them either.
        if (_plan.IsReadScoped(operation.ReadScope(EntityDescriptor.For<TEntity>())) || operation.Uncommitted is not null)
        {
            return await _inner.Get(operation, id, ct);
        }

        var effectiveStrategy = EffectiveReadStrategy(operation);
        if (effectiveStrategy is not (CacheStrategy.GetOrSet or CacheStrategy.GetOnly) ||
            !TryBuildEntityKey(operation, null, id, out var key))
        {
            return await _inner.Get(operation, id, ct);
        }

        var options = EntryOptions();
        if (effectiveStrategy is CacheStrategy.GetOrSet)
        {
            return await _cacheClient.GetOrAdd<TEntity>(
                key, async innerCt => await _inner.Get(operation, id, innerCt), options, typeof(TEntity), ct);
        }

        return await _cacheClient.Get<TEntity>(key, options, typeof(TEntity), ct)
            ?? await _inner.Get(operation, id, ct);
    }

    /// <summary>
    /// The read-side strategy: the policy's declared one, unless the operation captured a per-request cache behaviour
    /// (R72). Writes always follow the policy and are unaffected by this.
    /// </summary>
    private CacheStrategy EffectiveReadStrategy(DataOperationContext operation)
        => operation.Ambient?.CacheBehavior switch
        {
            CacheBehavior.Bypass => CacheStrategy.NoCache,
            CacheBehavior.Refresh => CacheStrategy.SetOnly,
            CacheBehavior.ReadOnly => CacheStrategy.GetOnly,
            _ => _entityPolicy.Strategy
        };

    // The id-keyed entity cache cannot satisfy a set read, a filter, an aggregate or a search: each passes through.

    public Task<IReadOnlyList<TEntity?>> GetMany(DataOperationContext operation, IEnumerable<TKey> ids, CancellationToken ct)
        => _inner.GetMany(operation, ids, ct);

    public Task<RepositoryQueryResult<TEntity>> Query(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        => _inner.Query(operation, query, ct);

    public Task<CountResult> Count(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        => _inner.Count(operation, query, ct);

    public Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        DataOperationContext operation, QueryDefinition query, int maxCandidates, CancellationToken ct)
        => _inner.QueryBoundedCandidates(operation, query, maxCandidates, ct);

    public IAsyncEnumerable<TEntity> Scan(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        => _inner.Scan(operation, query, ct);

    public Task<object?> Aggregate(
        DataOperationContext operation,
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        CancellationToken ct)
        => _inner.Aggregate(operation, query, kind, field, resultType, ct);

    public Task<RepositoryQueryResult<TEntity>> QueryRaw(
        DataOperationContext operation, string query, object? parameters, QueryDefinition shaping, CancellationToken ct)
        => _inner.QueryRaw(operation, query, parameters, shaping, ct);

    public Task<CountResult> CountRaw(DataOperationContext operation, string query, object? parameters, CancellationToken ct)
        => _inner.CountRaw(operation, query, parameters, ct);

    public Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        DataOperationContext operation, LexicalQuery query, Filter? scope, CancellationToken ct)
        => _inner.Search(operation, query, scope, ct);

    public Task<long> Rebuild(DataOperationContext operation, CancellationToken ct) => _inner.Rebuild(operation, ct);

    public Task<LexicalIndexStatus> Status(DataOperationContext operation, CancellationToken ct) => _inner.Status(operation, ct);

    public Task<TResult> Execute<TResult>(DataOperationContext operation, Instruction instruction, CancellationToken ct)
        => ChangesRows(instruction)
            ? FlushingAfter(operation, () => _inner.Execute<TResult>(operation, instruction, ct), ct)
            : _inner.Execute<TResult>(operation, instruction, ct);

    // --- writes ---

    public async Task<TEntity> Upsert(DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
    {
        var result = await _inner.Upsert(operation, call, model, ct);
        await HandleWrite(operation, result, ct);
        return result;
    }

    public async Task<int> UpsertMany(DataOperationContext operation, StoreCall call, IEnumerable<TEntity> models, CancellationToken ct)
    {
        var materialized = models as IList<TEntity> ?? models.ToList();
        int updated;
        try
        {
            updated = await _inner.UpsertMany(operation, call, materialized, ct);
        }
        catch
        {
            await InvalidateIds(operation, materialized.Select(static e => e.Id));
            throw;
        }
        foreach (var entity in materialized) await HandleWrite(operation, entity, ct);
        return updated;
    }

    public async Task<MutationResult<TEntity, TKey>> Insert(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
    {
        var submittedKey = model.Id;
        var result = await _inner.Insert(operation, call, model, ct);
        // Invalidate only a proven successful identity. Do not seed cached values from a provider
        // receipt before the outer Data facade has accepted it or expose a conflicting stored row.
        if (result.Outcome == MutationOutcome.Inserted && result.CommitOutcome == DataCommitOutcome.Committed &&
            result.Entity is not null && EqualityComparer<TKey>.Default.Equals(result.Key, model.Id) &&
            EqualityComparer<TKey>.Default.Equals(result.Entity.Id, result.Key) &&
            (IsDefaultKey(submittedKey) || EqualityComparer<TKey>.Default.Equals(submittedKey, result.Key)) &&
            !IsDefaultKey(result.Key))
            await Remove(operation, result.Key, ct);
        return result;
    }

    public async Task<MutationResult<TEntity, TKey>> UpsertWithOutcome(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
    {
        var result = await _inner.UpsertWithOutcome(operation, call, model, ct);
        // As for an insertion: retire the entry rather than seed it from a receipt the Data facade has yet to accept.
        if (!IsDefaultKey(result.Key)) await Remove(operation, result.Key, ct);
        return result;
    }

    public async Task<bool> ConditionalReplace(
        DataOperationContext operation, StoreCall call, TEntity model, Filter guard, CancellationToken ct)
    {
        // Capture the existing canonical cache identity before any native await; never seed from a write payload.
        CacheKey? key = _entityPolicy.Strategy != CacheStrategy.NoCache && TryBuildEntityKey(operation, null, model.Id, out var captured)
            ? captured : (CacheKey?)null;
        var replaced = await _inner.ConditionalReplace(operation, call, model, guard, ct);
        if (replaced && key is { } committedKey)
            await RemoveKey(operation, committedKey, ct);
        return replaced;
    }

    public async Task<bool> Delete(DataOperationContext operation, StoreCall call, TKey id, CancellationToken ct)
    {
        var deleted = await _inner.Delete(operation, call, id, ct);
        if (deleted) await Remove(operation, id, ct);
        return deleted;
    }

    public async Task<int> DeleteMany(DataOperationContext operation, StoreCall call, IEnumerable<TKey> ids, CancellationToken ct)
    {
        var materialized = ids as IList<TKey> ?? ids.ToList();
        int count;
        try
        {
            count = await _inner.DeleteMany(operation, call, materialized, ct);
        }
        catch
        {
            await InvalidateIds(operation, materialized);
            throw;
        }
        if (count > 0)
            foreach (var id in materialized) await Remove(operation, id, ct);
        return count;
    }

    public async Task<bool> ConditionalDelete(
        DataOperationContext operation, StoreCall call, TKey id, Filter guard, CancellationToken ct)
    {
        var deleted = await _inner.ConditionalDelete(operation, call, id, guard, ct);
        if (deleted) await Remove(operation, id, ct);
        return deleted;
    }

    public async Task<int> ConditionalDeleteMany(
        DataOperationContext operation, StoreCall call, IReadOnlyList<TKey> ids, Filter guard, CancellationToken ct)
    {
        int deleted;
        try
        {
            deleted = await _inner.ConditionalDeleteMany(operation, call, ids, guard, ct);
        }
        catch
        {
            await InvalidateIds(operation, ids);
            throw;
        }
        if (deleted > 0)
            foreach (var id in ids) await Remove(operation, id, ct);
        return deleted;
    }

    public Task<int> DeleteAll(DataOperationContext operation, StoreCall call, CancellationToken ct)
        => FlushingAfter(operation, () => _inner.DeleteAll(operation, call, ct), ct);

    public Task<long> RemoveAll(DataOperationContext operation, StoreCall call, RemoveStrategy strategy, CancellationToken ct)
        => FlushingAfter(operation, () => _inner.RemoveAll(operation, call, strategy, ct), ct);

    public IBatchSet<TEntity, TKey> CreateBatch()
    {
        var batch = _inner.CreateBatch()
            ?? throw new InvalidOperationException($"Repository for {_entityName} returned a null batch set.");
        return batch is IConditionalBatchDelete<TEntity, TKey> guarded
            ? new GuardedTrackedBatch(batch, guarded)
            : new TrackedBatch(batch);
    }

    public async Task<BatchResult> SaveBatch(
        DataOperationContext operation,
        StoreCall call,
        IBatchSet<TEntity, TKey> batch,
        BatchOptions? options,
        CancellationToken ct)
    {
        if (batch is not TrackedBatch tracked)
            throw new InvalidOperationException($"The batch for {_entityName} was not created by this store path.");

        BatchResult result;
        try
        {
            result = await _inner.SaveBatch(operation, call, tracked.Native, options, ct);
        }
        catch
        {
            await InvalidateIds(operation, tracked.Upserts.Select(static e => e.Id).Concat(tracked.Deletes).Concat(tracked.Mutations));
            throw;
        }
        foreach (var entity in tracked.Upserts) await HandleWrite(operation, entity, ct);
        foreach (var id in tracked.Deletes) await Remove(operation, id, ct);
        foreach (var id in tracked.Mutations) await Remove(operation, id, ct);
        tracked.Forget();
        return result;
    }

    private async ValueTask InvalidateIds(DataOperationContext operation, IEnumerable<TKey> ids)
    {
        if (_entityPolicy.Strategy is CacheStrategy.NoCache) return;
        foreach (var id in ids)
        {
            if (IsDefaultKey(id)) continue;
            try { await Remove(operation, id, CancellationToken.None).ConfigureAwait(false); }
            catch { /* best-effort cleanup must not mask the store failure */ }
        }
    }

    private async ValueTask HandleWrite(DataOperationContext operation, TEntity entity, CancellationToken ct)
    {
        if (_entityPolicy.Strategy is CacheStrategy.NoCache)
        {
            return;
        }

        // Never seed a globally keyed cache from a request-scoped write, or from one that is not committed yet. Remove a
        // possible older entry instead: every other flow is right to read the committed value until the commit.
        if (_plan.IsReadScoped(operation.ReadScope(EntityDescriptor.For<TEntity>())) || operation.Uncommitted is not null)
        {
            if (!IsDefaultKey(entity.Id)) await Remove(operation, entity.Id, ct);
            return;
        }

        var key = ResolveKey(operation, entity);
        if (key is null)
        {
            return;
        }

        switch (_entityPolicy.Strategy)
        {
            case CacheStrategy.GetOrSet:
            case CacheStrategy.SetOnly:
                await _cacheClient.Set(key.Value, entity, EntryOptions(), typeof(TEntity), ct);
                break;
            case CacheStrategy.GetOnly:
            case CacheStrategy.Invalidate:
                await _cacheClient.Remove(key.Value, typeof(TEntity), ct);
                break;
        }
    }

    private async ValueTask Remove(DataOperationContext operation, TKey id, CancellationToken ct)
    {
        if (_entityPolicy.Strategy is CacheStrategy.NoCache)
        {
            return;
        }

        if (!TryBuildEntityKey(operation, null, id, out var key))
        {
            return;
        }

        await RemoveKey(operation, key, ct);
    }

    private async ValueTask RemoveKey(DataOperationContext operation, CacheKey key, CancellationToken ct)
    {
        if (operation.Uncommitted is { } scope)
        {
            CacheCommitRetirement.For(scope).EnqueueKey(_cacheClient, typeof(TEntity), key);
            return;
        }

        await _cacheClient.Remove(key, typeof(TEntity), ct);
    }

    private CacheKey? ResolveKey(DataOperationContext operation, TEntity entity)
    {
        var id = entity.Id;
        if (IsDefaultKey(id))
        {
            _logger.LogDebug("Entity of type {Entity} produced a default key; skipping cache interaction.", _entityName);
            return null;
        }

        return TryBuildEntityKey(operation, entity, id, out var key) ? key : (CacheKey?)null;
    }

    private bool TryBuildEntityKey(DataOperationContext operation, TEntity? entity, object? id, out CacheKey key)
    {
        if (!_plan.TryBuildKey(entity, id, operation.Ambient, _routeNamespace, out key))
        {
            _logger.LogDebug(
                "Cache policy for {Entity} could not resolve key template '{Template}'. Skipping cache interaction.",
                _entityName,
                _entityPolicy.KeyTemplate);
            return false;
        }
        return true;
    }

    private static bool IsDefaultKey(TKey key)
        => EqualityComparer<TKey>.Default.Equals(key, default!);

    /// <summary>A tracked batch over a native batch that guards deletes: a guarded delete still retires its entry.</summary>
    private sealed class GuardedTrackedBatch(IBatchSet<TEntity, TKey> native, IConditionalBatchDelete<TEntity, TKey> guarded)
        : TrackedBatch(native), IConditionalBatchDelete<TEntity, TKey>
    {
        public IBatchSet<TEntity, TKey> DeleteIf(TKey id, Filter guard)
        {
            Deletes.Add(id);
            guarded.DeleteIf(id, guard);
            return this;
        }
    }

    /// <summary>
    /// The store's native batch plus the identities it touches, so <see cref="SaveBatch"/> can keep their entries true
    /// once the store has saved it. It is saved through the path only.
    /// </summary>
    private class TrackedBatch(IBatchSet<TEntity, TKey> native) : IBatchSet<TEntity, TKey>
    {
        public IBatchSet<TEntity, TKey> Native => native;
        public List<TEntity> Upserts { get; } = new();
        public List<TKey> Deletes { get; } = new();
        public HashSet<TKey> Mutations { get; } = new();

        public bool IsAtomic => native.IsAtomic;
        public bool ReportsItemOutcomes => native.ReportsItemOutcomes;

        public IBatchSet<TEntity, TKey> Add(TEntity entity)
        {
            Upserts.Add(entity);
            native.Add(entity);
            return this;
        }

        public IBatchSet<TEntity, TKey> Update(TEntity entity)
        {
            Upserts.Add(entity);
            native.Update(entity);
            return this;
        }

        public IBatchSet<TEntity, TKey> Delete(TKey id)
        {
            Deletes.Add(id);
            native.Delete(id);
            return this;
        }

        public IBatchSet<TEntity, TKey> Update(TKey id, Action<TEntity> mutate)
        {
            Mutations.Add(id);
            native.Update(id, mutate);
            return this;
        }

        public IBatchSet<TEntity, TKey> Clear()
        {
            Forget();
            native.Clear();
            return this;
        }

        public void Forget()
        {
            Upserts.Clear();
            Deletes.Clear();
            Mutations.Clear();
        }

        public Task<BatchResult> Save(BatchOptions? options = null, CancellationToken ct = default)
            => throw new InvalidOperationException(
                $"A {typeof(TEntity).Name} batch is saved through its store path, which carries the operation.");
    }
}

/// <summary>
/// Coalesces all key removals and entity-tag flushes across all writes in one transaction into a single post-commit batch flush.
/// Nothing is flushed or seeded if the transaction rolls back or throws mid-commit.
/// </summary>
internal sealed class CacheCommitRetirement
{
    private static readonly object ResourceKey = new();

    private readonly object _gate = new();
    private readonly Dictionary<(CacheClient Client, Type Subject), HashSet<CacheKey>> _keys = new();
    private readonly Dictionary<(CacheClient Client, Type Subject), HashSet<string>> _tags = new();

    private CacheCommitRetirement() { }

    public static CacheCommitRetirement For(ITransactionCoordinator scope)
        => scope.GetOrAddCommitResource(ResourceKey, static coordinator =>
        {
            var retirement = new CacheCommitRetirement();
            coordinator.AfterCommit(retirement.Flush);
            return retirement;
        });

    public void EnqueueKey(CacheClient client, Type subject, CacheKey key)
    {
        lock (_gate)
        {
            if (!_keys.TryGetValue((client, subject), out var set))
            {
                _keys[(client, subject)] = set = new HashSet<CacheKey>();
            }
            set.Add(key);
        }
    }

    public void EnqueueTag(CacheClient client, Type subject, string tag)
    {
        lock (_gate)
        {
            if (!_tags.TryGetValue((client, subject), out var set))
            {
                _tags[(client, subject)] = set = new HashSet<string>(StringComparer.Ordinal);
            }
            set.Add(tag);
        }
    }

    private async Task Flush(CancellationToken ct)
    {
        List<((CacheClient Client, Type Subject) Target, CacheKey[] Keys)> keys;
        List<((CacheClient Client, Type Subject) Target, string[] Tags)> tags;
        lock (_gate)
        {
            keys = _keys.Select(static kv => (kv.Key, kv.Value.ToArray())).ToList();
            tags = _tags.Select(static kv => (kv.Key, kv.Value.ToArray())).ToList();
            _keys.Clear();
            _tags.Clear();
        }

        var flushedTargets = new HashSet<(CacheClient Client, Type Subject)>();
        foreach (var (target, targetTags) in tags)
        {
            await target.Client.FlushTags(targetTags, target.Subject, ct).ConfigureAwait(false);
            flushedTargets.Add(target);
        }

        foreach (var (target, targetKeys) in keys)
        {
            if (flushedTargets.Contains(target)) continue;
            foreach (var key in targetKeys)
            {
                await target.Client.Remove(key, target.Subject, ct).ConfigureAwait(false);
            }
        }
    }
}
