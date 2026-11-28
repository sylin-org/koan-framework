using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Execution;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Scope;

namespace Koan.Data.Core;

internal sealed partial class EntityInterceptorPipeline<TEntity, TKey>
{
    // Raw pipeline reads used by lifecycle Prior/remove preparation. They retain every Data-owned
    // guard, isolation, and field-transform decision already established by the caller, but do not
    // recursively emit a Load lifecycle while another lifecycle operation is in progress.
    private async Task<TEntity?> ReadOne(TKey id, DataScopeBinding scope, CancellationToken ct)
    {
        var context = TransformContextFor(scope);
        var managed = ReadScopeFilter(scope);
        if (managed is null) return Reverse(await _inner.Get(id, ct), in context);
        var result = await RequireQuery().Query(ScopedById(id, managed), ct);
        return Reverse(result.Items.Count > 0 ? result.Items[0] : null, in context);
    }

    private async Task<IReadOnlyList<TEntity?>> ReadMany(
        IReadOnlyList<TKey> ids,
        DataScopeBinding scope,
        CancellationToken ct)
    {
        var context = TransformContextFor(scope);
        var managed = ReadScopeFilter(scope);
        IReadOnlyList<TEntity?> raw;
        if (managed is null)
        {
            raw = await _inner.GetMany(ids, ct);
        }
        else
        {
            raw = (await ScopedRows(ids, managed, ct)).Cast<TEntity?>().ToArray();
        }
        return Reverse(NormalizeGetMany(ids, raw), in context);
    }

    private static IReadOnlyList<TEntity?> NormalizeGetMany(
        IReadOnlyList<TKey> ids,
        IReadOnlyList<TEntity?> returned)
    {
        // The conforming hot path is allocation-free: validate positional identity and return it unchanged.
        if (returned.Count == ids.Count)
        {
            var positional = true;
            for (var i = 0; i < ids.Count; i++)
            {
                var entity = returned[i];
                if (entity is not null && !EqualityComparer<TKey>.Default.Equals(entity.Id, ids[i]))
                {
                    positional = false;
                    break;
                }
            }
            if (positional) return returned;
        }

        var requested = new HashSet<TKey>(ids);
        var byId = new Dictionary<TKey, TEntity>();
        foreach (var entity in returned)
        {
            if (entity is null) continue;
            if (!requested.Contains(entity.Id))
                throw new GetManyReceiptRejectedException(typeof(TEntity).FullName ?? typeof(TEntity).Name);
            byId.TryAdd(entity.Id, entity);
        }

        var normalized = new TEntity?[ids.Count];
        for (var i = 0; i < ids.Count; i++)
            if (byId.TryGetValue(ids[i], out var entity)) normalized[i] = entity;
        return normalized;
    }

    private async Task ApplyLoadLifecycle(IReadOnlyList<TEntity> entities, CancellationToken ct)
    {
        if (Lifecycle is not { HasLoad: true }) return;
        foreach (var entity in entities)
        {
            ct.ThrowIfCancellationRequested();
            await Lifecycle.ApplyLoad(entity, ct);
        }
    }

    public async Task<TEntity?> Get(TKey id, CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity get", ct);
        var scope = operationScope.Scope;
        var entity = await ReadOne(id, scope, ct);
        if (entity is not null && Lifecycle is { HasLoad: true })
            await Lifecycle.ApplyLoad(entity, ct);
        return entity;
    }

    public async Task<IReadOnlyList<TEntity?>> GetMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity get many", ct);
        var scope = operationScope.Scope;
        var idList = ids as IReadOnlyList<TKey> ?? ids.ToList();
        var entities = await ReadMany(idList, scope, ct);
        if (Lifecycle is { HasLoad: true })
            foreach (var entity in entities)
                if (entity is not null) await Lifecycle.ApplyLoad(entity, ct);
        return entities;
    }

    // --- structured query ---

    public async Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, CancellationToken ct = default)
    {
        using var partition = EntityContext.With(partition: query.Partition);
        query = query with { Filter = Filter.Snapshot(query.Filter), Sort = query.Sort.ToArray() };
        var support = DataCaps.Describe(_inner, _inner.GetType().Name).Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None;
        var (adapterQuery, residual) = FilterPushdownCoordinator.Plan(query, support, typeof(TEntity));
        var result = await QueryCandidates(adapterQuery, ct);
        var finalized = FilterPushdownCoordinator.Finalize(query, adapterQuery, residual, result);
        await ApplyLoadLifecycle(finalized.Page, ct);
        DataQueryExecution<TEntity, TKey>.ValidateEvidence(result.ReadEvidence, finalized.Page);
        return new RepositoryQueryResult<TEntity>
        {
            Items = finalized.Page,
            FilterHandled = true,
            SortHandled = query.Sort.ToHashSet(),
            PaginationHandled = query.HasPagination,
            TotalCount = query.CountStrategy is null ? null : finalized.TotalCount,
            CountExecution = query.CountStrategy is null ? CountExecutionKind.None :
                finalized.IsEstimate ? CountExecutionKind.Fast : CountExecutionKind.Exact,
            IsEstimate = query.CountStrategy is not null && finalized.IsEstimate,
            MaterializedAllCandidates = result.MaterializedAllCandidates || finalized.FellBackInMemory,
            ReadEvidence = result.ReadEvidence
        };
    }

    private async Task<RepositoryQueryResult<TEntity>> QueryCandidates(
        QueryDefinition query,
        CancellationToken ct)
    {
        using var partition = EntityContext.With(partition: query.Partition);
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity query", ct);
        var scope = operationScope.Scope;
        var context = TransformContextFor(scope);
        if (Filter.HasCounterpart(query.Filter))
        {
            var counterpartResult = await ExecuteCounterpartRead(query, scope, async bound =>
            {
                var result = await RequireQuery().Query(bound.Query, ct);
                QueryReceiptValidator.Validate(bound.Query, result);
                result.ReadEvidence = bound.Evidence(result.Items);
                return result;
            }, ct);
            return Reverse(counterpartResult, in context);
        }
        var managed = ReadScopeFilter(scope);
        var effectiveQuery = managed is null ? query : ApplyManaged(query, managed);
        var raw = await RequireQuery().Query(effectiveQuery, ct);
        if (_nonIsolationContributors.Length > 0 && raw.Items.Count > 0)
        {
            var nonIso = FoldNonIsolationScope();
            if (nonIso is not null && FilterSplitter.Split(nonIso, _filterCaps, typeof(TEntity)).Residual is not null)
            {
                var pred = InMemoryFilterEvaluator.Compile<TEntity>(nonIso);
                raw = new RepositoryQueryResult<TEntity>
                {
                    Items = raw.Items.Where(pred).ToArray(),
                    FilterHandled = raw.FilterHandled,
                    TotalCount = raw.TotalCount,
                    IsEstimate = raw.IsEstimate,
                    CountExecution = raw.CountExecution,
                    SortHandled = raw.SortHandled,
                    PaginationHandled = raw.PaginationHandled,
                    MaterializedAllCandidates = raw.MaterializedAllCandidates,
                    ReadEvidence = raw.ReadEvidence
                };
            }
        }
        return Reverse(raw, in context);
    }

    Task<RepositoryQueryResult<TEntity>> IDataQueryBoundary<TEntity, TKey>.QueryCandidates(
        QueryDefinition query,
        CancellationToken ct)
        => QueryCandidates(query, ct);

    Task IDataQueryBoundary<TEntity, TKey>.MaterializeVisible(
        IReadOnlyList<TEntity> entities,
        CancellationToken ct)
        => ApplyLoadLifecycle(entities, ct);

    ValueTask IDataQueryBoundary<TEntity, TKey>.MaterializeVisible(
        TEntity entity,
        CancellationToken ct)
        => MaterializeVisible(entity, ct);

    private async ValueTask MaterializeVisible(TEntity entity, CancellationToken ct)
    {
        if (Lifecycle is not { HasLoad: true }) return;
        _ = await Lifecycle.ApplyLoad(entity, ct);
    }

    public async Task<CountResult> Count(QueryDefinition query, CancellationToken ct = default)
    {
        using var partition = EntityContext.With(partition: query.Partition);
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity count", ct);
        if (Filter.HasCounterpart(query.Filter))
        {
            return await ExecuteCounterpartRead(query, operationScope.Scope,
                bound => RequireQuery().Count(bound.Query, ct), ct);
        }
        var scope = operationScope.Scope;
        var managed = ReadScopeFilter(scope);
        var nonIso = _nonIsolationContributors.Length > 0 ? FoldNonIsolationScope() : null;
        if (nonIso is not null && FilterSplitter.Split(nonIso, _filterCaps, typeof(TEntity)).Residual is not null)
        {
            var effective = managed is null ? query : ApplyManaged(query, managed);
            var candidates = await RequireQuery().Query(effective.WithoutPagination().WithCountStrategy(null), ct);
            var pred = InMemoryFilterEvaluator.Compile<TEntity>(nonIso);
            var count = candidates.Items.LongCount(pred);
            return CountResult.Exact(count);
        }
        return await RequireQuery().Count(managed is null ? query : ApplyManaged(query, managed), ct);
    }

    public async Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        QueryDefinition query,
        int maxCandidates,
        CancellationToken ct = default)
    {
        using var partition = EntityContext.With(partition: query.Partition);
        var result = await QueryBoundedCandidatesRaw(query, maxCandidates, ct);
        await ApplyLoadLifecycle(result.Items, ct);
        DataQueryExecution<TEntity, TKey>.ValidateEvidence(result.ReadEvidence, result.Items);
        return result;
    }

    private async Task<BoundedQueryResult<TEntity>> QueryBoundedCandidatesRaw(
        QueryDefinition query,
        int maxCandidates,
        CancellationToken ct)
    {
        using var partition = EntityContext.With(partition: query.Partition);
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity bounded query", ct);
        var scope = operationScope.Scope;
        var context = TransformContextFor(scope);
        if (Filter.HasCounterpart(query.Filter))
        {
            var native = _inner as IBoundedQueryRepository<TEntity, TKey>
                ?? throw new NotSupportedException("The selected connector cannot bound counterpart query candidates.");
            var counterpartResult = await ExecuteCounterpartRead(query, scope, async bound =>
            {
                var result = await native.QueryBoundedCandidates(bound.Query, maxCandidates, ct);
                if (result.Items.Count > maxCandidates)
                    throw new InvalidOperationException("The connector exceeded the counterpart candidate bound.");
                return result with { ReadEvidence = bound.Evidence(result.Items) };
            }, ct);
            ReverseItems(counterpartResult.Items, in context);
            return counterpartResult;
        }
        var managed = ReadScopeFilter(scope);
        var bounded = _inner as IBoundedQueryRepository<TEntity, TKey>
            ?? throw new NotSupportedException(
                $"The adapter backing {typeof(TEntity).Name} does not support provider-enforced bounded candidate reads.");
        var result = await bounded.QueryBoundedCandidates(
            managed is null ? query : ApplyManaged(query, managed),
            maxCandidates,
            ct);
        ReverseItems(result.Items, in context);
        return result;
    }

    Task<BoundedQueryResult<TEntity>> IDataQueryBoundary<TEntity, TKey>.QueryBoundedCandidatesRaw(
        QueryDefinition query,
        int maxCandidates,
        CancellationToken ct)
        => QueryBoundedCandidatesRaw(query, maxCandidates, ct);

    // --- raw query escape hatch ---
    // The managed predicate CANNOT cover an opaque raw query (DATA-0105 §3.5): RLS is the backstop. With no
    // RLS capability, a managed-scoped raw read fails closed under an active scope rather than leak cross-scope.

    public async Task<RepositoryQueryResult<TEntity>> QueryRaw(string query, object? parameters, QueryDefinition shaping, CancellationToken ct = default)
    {
        Filter.RequireRowOnly(shaping.Filter, "A raw query");
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity raw query", ct);
        var scope = operationScope.Scope;
        GuardRawAgainstActiveScope(scope);
        if (_inner is not IRawQueryRepository<TEntity, TKey> raw)
            throw new NotSupportedException($"The adapter backing {typeof(TEntity).Name} does not support raw queries.");
        var context = TransformContextFor(scope);
        var result = Reverse(await raw.QueryRaw(query, parameters, shaping, ct), in context);
        await ApplyLoadLifecycle(result.Items, ct);
        return result;
    }

    public async Task<CountResult> CountRaw(string query, object? parameters, CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity raw count", ct);
        var scope = operationScope.Scope;
        GuardRawAgainstActiveScope(scope);
        return _inner is IRawQueryRepository<TEntity, TKey> raw
            ? await raw.CountRaw(query, parameters, ct)
            : throw new NotSupportedException($"The adapter backing {typeof(TEntity).Name} does not support raw queries.");
    }

    // --- counterpart query binding ---

    private async Task<TResult> ExecuteCounterpartRead<TResult>(
        QueryDefinition query, DataScopeBinding scope,
        Func<BoundCounterpartRead, Task<TResult>> execute, CancellationToken ct)
    {
        query = query with { Filter = Filter.Snapshot(query.Filter), Sort = query.Sort.ToArray() };
        var capabilities = DataCaps.Describe(_inner, _inner.GetType().Name);
        var support = capabilities.Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None;
        if (!support.SupportsSameIdIn || _inner is not ICounterpartQueryRepository native)
            throw new NotSupportedException("The selected connector cannot execute native counterpart predicates.");
        if (_routeBinding is null || _resolveRoute is null)
            throw new NotSupportedException("Counterpart reads require a host-bound Data route.");

        var outer = CaptureCounterpartScope(scope);
        if (outer.Filter is not null) RequireScopeForRead(outer.Filter);
        var outerPartition = EntityContext.Current?.Partition ?? string.Empty;
        var stamps = new List<CounterpartScopeStamp>
        {
            new(outerPartition, outer, native.BindCounterpartTarget())
        };
        var full = Filter.And(query.Filter, outer.Filter)!;
        var nodes = new List<SameIdInFilter>();
        Collect(full, nodes);
        var replacements = new Dictionary<SameIdInFilter, BoundSameIdInFilter>(SameCounterpartComparer.Instance);
        var leases = new List<GuardedOperation>();
        try
        {
            foreach (var group in nodes.Distinct(SameCounterpartComparer.Instance).GroupBy(
                node => node.Partition is null ? outerPartition : string.IsNullOrWhiteSpace(node.Partition) ? string.Empty : node.Partition,
                StringComparer.Ordinal))
            {
                if (group.Any(node => node.EntityType != typeof(TEntity) || Filter.HasCounterpart(node.Predicate)))
                    throw new NotSupportedException("Counterpart queries require the same Entity type and cannot contain nested counterparts.");
                using var targetContext = EntityContext.With(partition: group.Key);
                var targetRoute = _resolveRoute();
                if (targetRoute is null || targetRoute.RepositoryIdentity != _routeBinding.RepositoryIdentity ||
                    targetRoute.Plan.RouteIdentity != _routeBinding.Plan.RouteIdentity)
                    throw new NotSupportedException("A counterpart partition cannot change the resolved Data source, adapter, or route generation.");
                var lease = await Guard(DataOperationEffect.Read, "entity counterpart read", ct, ensureReadiness: false);
                leases.Add(lease);
                var target = CaptureCounterpartScope(lease.Scope);
                if (outer.Bindings.Count != target.Bindings.Count || outer.Bindings.Any(pair =>
                        !target.Bindings.TryGetValue(pair.Key, out var value) || !Filter.EquivalentValue(pair.Value, value)))
                    throw new NotSupportedException("A counterpart partition cannot change isolation bindings. Keep the same tenant and managed scope for both operands.");
                if (target.Filter is not null) RequireScopeForRead(target.Filter);
                var targetBinding = native.BindCounterpartTarget();
                stamps.Add(new(EntityContext.Current?.Partition ?? string.Empty, target, targetBinding));
                foreach (var node in group)
                {
                    var predicate = Filter.And(node.Predicate, target.Filter)!;
                    if (Filter.HasCounterpart(predicate) || FilterSplitter.Split(predicate, support, typeof(TEntity)).Residual is not null)
                        throw new NotSupportedException("The complete counterpart predicate and read scopes must be natively translatable without nested counterparts.");
                    replacements.Add(node, new BoundSameIdInFilter(predicate, targetBinding));
                }
            }

            var bound = Rewrite(full, replacements);
            if (FilterSplitter.Split(bound, support, typeof(TEntity)).Residual is not null)
                throw new NotSupportedException("The complete counterpart query must be native; CLR residuals are not supported.");
            return await execute(new BoundCounterpartRead(query.Where(bound), outerPartition,
                () => CounterpartScopeStillMatches(stamps, native)));
        }
        finally
        {
            DisposeCounterpartLeases(leases);
        }
    }

    private CounterpartScope CaptureCounterpartScope(DataScopeBinding scope)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (scope.Values is not null)
            foreach (var pair in scope.Values) values.Add("scope:" + pair.Key, pair.Value);
        Filter? result = scope.ReadFilter;
        foreach (var contributor in _isolationContributors)
        {
            if (contributor is not ManagedEqualityReadContributor)
            {
                result = Filter.And(result, contributor.ReadFilter(typeof(TEntity)));
                continue;
            }
            foreach (var descriptor in _managed.Where(static field => field.AutoReadFilter))
            {
                var value = descriptor.ValueProvider();
                if (value is not null && value is not string && !value.GetType().IsValueType)
                    throw new NotSupportedException("Counterpart isolation requires immutable scalar managed equality bindings.");
                values.Add("managed:" + descriptor.StorageName, value);
                if (value is not null) result = Filter.And(result, Filter.Eq(descriptor.StorageName, value));
            }
        }
        return new(Filter.Snapshot(result, requireImmutableValues: true), values);
    }

    private sealed record CounterpartScope(Filter? Filter, Dictionary<string, object?> Bindings);
    private sealed record CounterpartScopeStamp(string Partition, CounterpartScope Scope, CounterpartQueryTarget Target);

    private sealed class SameCounterpartComparer : IEqualityComparer<SameIdInFilter>
    {
        public static SameCounterpartComparer Instance { get; } = new();
        public bool Equals(SameIdInFilter? left, SameIdInFilter? right) => Filter.Equivalent(left, right);
        public int GetHashCode(SameIdInFilter node) => HashCode.Combine(node.EntityType, node.Partition);
    }

    private bool CounterpartScopeStillMatches(List<CounterpartScopeStamp> stamps, ICounterpartQueryRepository native)
    {
        foreach (var stamp in stamps)
        {
            using var context = EntityContext.With(partition: stamp.Partition);
            if (_resolveRoute!()?.RepositoryIdentity != _routeBinding!.RepositoryIdentity) return false;
            var scope = CaptureCounterpartScope(_scope.Bind("entity counterpart evidence"));
            if (!Equals(native.BindCounterpartTarget(), stamp.Target) ||
                !Filter.Equivalent(scope.Filter, stamp.Scope.Filter) ||
                scope.Bindings.Count != stamp.Scope.Bindings.Count || scope.Bindings.Any(pair =>
                    !stamp.Scope.Bindings.TryGetValue(pair.Key, out var value) || !Filter.EquivalentValue(pair.Value, value))) return false;
        }
        return true;
    }

    private static void Collect(Filter filter, List<SameIdInFilter> nodes)
    {
        switch (filter)
        {
            case SameIdInFilter same: nodes.Add(same); break;
            case BoundSameIdInFilter: throw new NotSupportedException("Only Data may bind counterpart query targets.");
            case AllOf all: foreach (var operand in all.Operands) Collect(operand, nodes); break;
            case AnyOf any: foreach (var operand in any.Operands) Collect(operand, nodes); break;
            case Not not: Collect(not.Operand, nodes); break;
        }
    }

    private static Filter Rewrite(Filter filter, Dictionary<SameIdInFilter, BoundSameIdInFilter> replacements)
        => filter switch
        {
            SameIdInFilter same => replacements[same],
            AllOf all => new AllOf(all.Operands.Select(operand => Rewrite(operand, replacements)).ToArray()),
            AnyOf any => new AnyOf(any.Operands.Select(operand => Rewrite(operand, replacements)).ToArray()),
            Not not => new Not(Rewrite(not.Operand, replacements)),
            _ => filter
        };

    // GuardedOperation forwards the synchronous DataOperationLease disposal. Keep stack changes in
    // this caller's execution context, including when a target bind fails halfway through the tree.
    private static void DisposeCounterpartLeases(List<GuardedOperation> leases)
    {
        for (var i = leases.Count - 1; i >= 0; i--) leases[i].DisposeAsync().GetAwaiter().GetResult();
    }

    private sealed class BoundCounterpartRead(QueryDefinition query,
        string partition, Func<bool> isCurrentScope)
    {
        public QueryDefinition Query { get; } = query;
        public IQueryReadEvidence Evidence(IReadOnlyList<TEntity> rows)
            => new CounterpartReadEvidence(partition, rows, isCurrentScope);
    }

    private sealed class CounterpartReadEvidence(string partition,
        IReadOnlyList<TEntity> rows, Func<bool> isCurrentScope) : IQueryReadEvidence
    {
        private readonly Dictionary<object, TKey> _rows = rows.ToDictionary(row => (object)row, row => row.Id, ReferenceEqualityComparer.Instance);
        public Type EntityType => typeof(TEntity);
        public Type KeyType => typeof(TKey);
        public string? Partition => partition;
        public bool CoversRows(IEnumerable<object> candidates)
            => candidates.All(row => row is TEntity entity && _rows.TryGetValue(row, out var id) &&
                EqualityComparer<TKey>.Default.Equals(id, entity.Id));
        public bool IsCurrentScope() => isCurrentScope();
    }
}
