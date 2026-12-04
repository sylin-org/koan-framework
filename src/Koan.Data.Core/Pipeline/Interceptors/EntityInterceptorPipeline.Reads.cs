using System.Collections;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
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
    private async Task<TEntity?> ReadOne(TKey id, DataOperationContext scope, CancellationToken ct)
    {
        var context = TransformContextFor(scope);
        var managed = ReadScopeFilter(scope);
        if (managed is null) return Reverse(await _path.Get(scope, id, ct), in context);
        var result = await _path.Query(scope, ScopedById(id, managed), ct);
        return Reverse(result.Items.Count > 0 ? result.Items[0] : null, in context);
    }

    private async Task<IReadOnlyList<TEntity?>> ReadMany(
        IReadOnlyList<TKey> ids,
        DataOperationContext scope,
        CancellationToken ct)
    {
        var context = TransformContextFor(scope);
        var managed = ReadScopeFilter(scope);
        IReadOnlyList<TEntity?> raw;
        if (managed is null)
        {
            raw = await _path.GetMany(scope, ids, ct);
        }
        else
        {
            raw = (await ScopedRows(ids, managed, scope, ct)).Cast<TEntity?>().ToArray();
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
        if (Lifecycle is { HasLoad: true } && query.HasSelect)
            query = query.WithSelect(null);
        var support = _path.Capabilities.Tokens.Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None;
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
            ProjectionHandled = result.ProjectionHandled,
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
        if (Lifecycle is { HasLoad: true } && query.HasSelect)
            query = query.WithSelect(null);
        if (Filter.HasCounterpart(query.Filter))
        {
            var counterpartResult = await ExecuteCounterpartRead(query, scope, async bound =>
            {
                var result = await _path.Query(scope, bound.Query, ct);
                QueryReceiptValidator.Validate(bound.Query, result);
                result.ReadEvidence = bound.Evidence(result.Items);
                return result;
            }, ct);
            return Reverse(counterpartResult, in context);
        }
        var managed = ReadScopeFilter(scope);
        var nonIsoResidual = FoldNonIsolationScope(scope);
        if (nonIsoResidual is not null && query.HasSelect &&
            FilterSplitter.Split(nonIsoResidual, _filterCaps, typeof(TEntity)).Residual is { } nonIsoSplitResidual)
        {
            query = FilterPushdownCoordinator.EnsureProjectionFields(query, nonIsoSplitResidual, typeof(TEntity));
        }
        var effectiveQuery = managed is null ? query : ApplyManaged(query, managed);
        var raw = await _path.Query(scope, effectiveQuery, ct);
        if (nonIsoResidual is not null && raw.Items.Count > 0)
        {
            if (FilterSplitter.Split(nonIsoResidual, _filterCaps, typeof(TEntity)).Residual is not null)
            {
                var pred = InMemoryFilterEvaluator.Compile<TEntity>(nonIsoResidual);
                raw = new RepositoryQueryResult<TEntity>
                {
                    Items = raw.Items.Where(pred).ToArray(),
                    FilterHandled = raw.FilterHandled,
                    TotalCount = raw.TotalCount,
                    IsEstimate = raw.IsEstimate,
                    CountExecution = raw.CountExecution,
                    SortHandled = raw.SortHandled,
                    PaginationHandled = raw.PaginationHandled,
                    ProjectionHandled = raw.ProjectionHandled,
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

    async IAsyncEnumerable<TEntity> IDataQueryBoundary<TEntity, TKey>.UnorderedStream(
        QueryDefinition query,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var partition = EntityContext.With(partition: query.Partition);
        query = query with { Filter = Filter.Snapshot(query.Filter), Sort = Array.Empty<Koan.Data.Abstractions.Sorting.SortSpec>() };

        // A legacy adapter with provider-bounded paging uses the established ordered stream, which is a stronger
        // contract than this internal caller needs. The primitive path alone can expose its genuinely lazy Scan.
        if (!_path.Capabilities.Primitive || Filter.HasCounterpart(query.Filter))
        {
            var facts = _services?.GetService(typeof(IKoanRuntimeFactRecorder)) as IKoanRuntimeFactRecorder;
            var provider = _sourcePlan.Adapter ?? _path.Capabilities.Name;
            await foreach (var item in QueryStreamCoordinator.Execute<TEntity, TKey>(
                               this, query, provider, requestedBatchSize: 128, facts,
                               enterContext: static () => AggregateNoOpDisposable.Instance, ct)
                           .WithCancellation(ct).ConfigureAwait(false))
                yield return item;
            yield break;
        }

        await using var operationScope = await Guard(DataOperationEffect.Read, "entity unordered stream", ct);
        var scope = operationScope.Scope;
        var context = TransformContextFor(scope);
        var managed = ReadScopeFilter(scope);
        var nonIsolation = FoldNonIsolationScope(scope);
        var transformUserFilter = (_fieldTransform.HasTransforms || _isEntityFamily) && query.Filter is not null;
        var userPredicate = transformUserFilter ? InMemoryFilterEvaluator.Compile<TEntity>(query.Filter!) : null;
        if (transformUserFilter) query = query with { Filter = null };
        if (managed is not null) query = ApplyManaged(query, managed);
        var nonIsolationResidual = nonIsolation is null
            ? null
            : FilterSplitter.Split(nonIsolation, _filterCaps, typeof(TEntity)).Residual;
        var residualPredicate = nonIsolationResidual is null
            ? null
            : InMemoryFilterEvaluator.Compile<TEntity>(nonIsolationResidual);

        await foreach (var candidate in _path.Scan(scope, query, ct).WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            var entity = Reverse(candidate, in context);
            if (entity is null || (userPredicate is not null && !userPredicate(entity)) ||
                (residualPredicate is not null && !residualPredicate(entity))) continue;
            await MaterializeVisible(entity, ct).ConfigureAwait(false);
            yield return entity;
        }
    }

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
                bound => _path.Count(operationScope.Scope, bound.Query, ct), ct);
        }
        var scope = operationScope.Scope;
        var managed = ReadScopeFilter(scope);
        var nonIso = FoldNonIsolationScope(scope);
        if (nonIso is not null && FilterSplitter.Split(nonIso, _filterCaps, typeof(TEntity)).Residual is not null)
        {
            var effective = managed is null ? query : ApplyManaged(query, managed);
            var candidates = await _path.Query(scope, effective.WithoutPagination().WithCountStrategy(null), ct);
            var pred = InMemoryFilterEvaluator.Compile<TEntity>(nonIso);
            var count = candidates.Items.LongCount(pred);
            return CountResult.Exact(count);
        }
        return await _path.Count(scope, managed is null ? query : ApplyManaged(query, managed), ct);
    }

    public async Task<object?> Aggregate(
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(resultType);

        Querying.ProjectionExpressionAnalyzer.ValidateFieldPolicy(typeof(TEntity), field);
        var resolved = FieldPathResolver.Resolve(typeof(TEntity), field);
        var canonicalField = resolved.CanonicalPath ?? field;

        using var partition = EntityContext.With(partition: query.Partition);
        var snapshotFilter = Filter.Snapshot(query.Filter);

        bool canPush;
        Filter? effectiveFilter;
        {
            await using var operationScope = await Guard(DataOperationEffect.Read, "entity aggregate", ct);
            var scope = operationScope.Scope;
            var managed = ReadScopeFilter(scope);
            effectiveFilter = Filter.And(snapshotFilter, managed);
            canPush = _path.Capabilities.Aggregate
                && !_fieldTransform.HasTransforms
                && !Filter.HasCounterpart(effectiveFilter)
                && (effectiveFilter is null || FilterSplitter.Split(effectiveFilter, _filterCaps, typeof(TEntity)).Residual is null);

            if (canPush)
            {
                var pushQuery = query
                    .Where(effectiveFilter)
                    .WithSort(Array.Empty<Abstractions.Sorting.SortSpec>())
                    .WithoutPagination()
                    .WithCountStrategy(null)
                    .WithSelect(null);
                return await _path
                    .Aggregate(scope, pushQuery, kind, canonicalField, resultType, ct)
                    .ConfigureAwait(false);
            }
        }

        var fallbackQuery = query
            .Where(snapshotFilter)
            .WithSort(Array.Empty<Abstractions.Sorting.SortSpec>())
            .WithoutPagination()
            .WithCountStrategy(null);
        fallbackQuery = !_fieldTransform.HasTransforms && Lifecycle is not { HasLoad: true }
            ? fallbackQuery.WithSelect([FieldPath.Of(_idField), canonicalField])
            : fallbackQuery.WithSelect(null);

        var accumulator = new ScalarAccumulator(kind, resultType);
        var innerCaps = _path.Capabilities.Tokens;
        if (innerCaps.Has(DataCaps.Query.ProviderBoundedPaging) &&
            QueryStreamCoordinator.IsProviderStableIdentifierType(typeof(TKey)))
        {
            var facts = _services?.GetService(typeof(IKoanRuntimeFactRecorder)) as IKoanRuntimeFactRecorder;
            var provider = _sourcePlan.Adapter ?? _path.Capabilities.Name;
            await foreach (var entity in QueryStreamCoordinator.Execute<TEntity, TKey>(
                               this,
                               fallbackQuery,
                               provider,
                               requestedBatchSize: null,
                               facts,
                               enterContext: static () => AggregateNoOpDisposable.Instance,
                               ct).WithCancellation(ct).ConfigureAwait(false))
            {
                accumulator.Add(resolved.GetValue(entity));
            }
        }
        else
        {
            var result = await Query(fallbackQuery, ct).ConfigureAwait(false);
            foreach (var entity in result.Items)
            {
                accumulator.Add(resolved.GetValue(entity));
            }
        }

        QueryFallbackFacts.Record<TEntity>(filter: false, sort: false, pagination: false, materialized: true, aggregate: true);
        return accumulator.Complete();
    }

    private sealed class AggregateNoOpDisposable : IDisposable
    {
        public static readonly AggregateNoOpDisposable Instance = new();
        public void Dispose() { }
    }

    private struct ScalarAccumulator
    {
        private readonly ScalarAggregateKind _kind;
        private readonly Type _baseResultType;
        private long _count;
        private long _intSum;
        private double _doubleSum;
        private decimal _decimalSum;
        private object? _best;
        private bool _hasValue;

        public ScalarAccumulator(ScalarAggregateKind kind, Type resultType)
        {
            _kind = kind;
            _baseResultType = Nullable.GetUnderlyingType(resultType) ?? resultType;
        }

        public void Add(object? value)
        {
            if (value is null) return;
            _hasValue = true;
            _count++;

            switch (_kind)
            {
                case ScalarAggregateKind.Sum:
                case ScalarAggregateKind.Average:
                    if (_baseResultType == typeof(decimal))
                    {
                        _decimalSum += Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else if (_kind == ScalarAggregateKind.Sum && (_baseResultType == typeof(int) || _baseResultType == typeof(long)))
                    {
                        _intSum = checked(_intSum + Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        _doubleSum += Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
                    }
                    break;

                case ScalarAggregateKind.Min:
                    if (_best is null || Comparer.Default.Compare(value, _best) < 0)
                        _best = value;
                    break;

                case ScalarAggregateKind.Max:
                    if (_best is null || Comparer.Default.Compare(value, _best) > 0)
                        _best = value;
                    break;
            }
        }

        public object? Complete()
        {
            if (!_hasValue)
                return null;

            return _kind switch
            {
                ScalarAggregateKind.Sum => _baseResultType == typeof(decimal)
                    ? _decimalSum
                    : _baseResultType == typeof(int)
                        ? checked((int)_intSum)
                        : _baseResultType == typeof(long)
                            ? _intSum
                            : _baseResultType == typeof(float)
                                ? (float)_doubleSum
                                : _doubleSum,
                ScalarAggregateKind.Average => _baseResultType == typeof(decimal)
                    ? _decimalSum / _count
                    : _baseResultType == typeof(float)
                        ? (float)(_doubleSum / _count)
                        : _doubleSum / _count,
                ScalarAggregateKind.Min or ScalarAggregateKind.Max => _best,
                _ => null
            };
        }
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
            if (!_path.Capabilities.BoundedCandidates)
                throw new NotSupportedException("The selected connector cannot bound counterpart query candidates.");
            var counterpartResult = await ExecuteCounterpartRead(query, scope, async bound =>
            {
                var result = await _path.QueryBoundedCandidates(scope, bound.Query, maxCandidates, ct);
                if (result.Items.Count > maxCandidates)
                    throw new InvalidOperationException("The connector exceeded the counterpart candidate bound.");
                return result with { ReadEvidence = bound.Evidence(result.Items) };
            }, ct);
            ReverseItems(counterpartResult.Items, in context);
            return counterpartResult;
        }
        var managed = ReadScopeFilter(scope);
        if (!_path.Capabilities.BoundedCandidates)
            throw new NotSupportedException(
                $"The adapter backing {typeof(TEntity).Name} does not support provider-enforced bounded candidate reads.");
        var result = await _path.QueryBoundedCandidates(
            scope,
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
        if (!_path.Capabilities.RawQuery)
            throw new NotSupportedException($"The adapter backing {typeof(TEntity).Name} does not support raw queries.");
        var context = TransformContextFor(scope);
        var result = Reverse(await _path.QueryRaw(scope, query, parameters, shaping, ct), in context);
        await ApplyLoadLifecycle(result.Items, ct);
        return result;
    }

    public async Task<CountResult> CountRaw(string query, object? parameters, CancellationToken ct = default)
    {
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity raw count", ct);
        var scope = operationScope.Scope;
        GuardRawAgainstActiveScope(scope);
        return _path.Capabilities.RawQuery
            ? await _path.CountRaw(scope, query, parameters, ct)
            : throw new NotSupportedException($"The adapter backing {typeof(TEntity).Name} does not support raw queries.");
    }

    // --- counterpart query binding ---

    private async Task<TResult> ExecuteCounterpartRead<TResult>(
        QueryDefinition query, DataOperationContext scope,
        Func<BoundCounterpartRead, Task<TResult>> execute, CancellationToken ct)
    {
        query = query with { Filter = Filter.Snapshot(query.Filter), Sort = query.Sort.ToArray() };
        var capabilities = _path.Capabilities.Tokens;
        var support = capabilities.Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None;
        if (!support.SupportsSameIdIn || _path.Capabilities.Counterpart is not { } native)
            throw new NotSupportedException("The selected connector cannot execute native counterpart predicates.");
        if (_routeBinding is null || _routeIsCurrent is null)
            throw new NotSupportedException("Counterpart reads require a host-bound Data route.");

        var outer = CaptureCounterpartScope(scope);
        if (outer.Filter is not null) RequireScopeForRead(outer.Filter);
        var outerPartition = scope.Partition ?? string.Empty;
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
                // A partition is not a route input, so the operand's route is this binding's while the authority keeps it.
                if (!_routeIsCurrent(_routeBinding))
                    throw new NotSupportedException("A counterpart partition cannot change the resolved Data source, adapter, or route generation.");
                var lease = await Guard(DataOperationEffect.Read, "entity counterpart read", ct, ensureReadiness: false);
                leases.Add(lease);
                var target = CaptureCounterpartScope(lease.Scope);
                if (outer.Bindings.Count != target.Bindings.Count || outer.Bindings.Any(pair =>
                        !target.Bindings.TryGetValue(pair.Key, out var value) || !Filter.EquivalentValue(pair.Value, value)))
                    throw new NotSupportedException("A counterpart partition cannot change isolation bindings. Keep the same tenant and managed scope for both operands.");
                if (target.Filter is not null) RequireScopeForRead(target.Filter);
                var targetBinding = native.BindCounterpartTarget();
                stamps.Add(new(lease.Scope.Partition ?? string.Empty, target, targetBinding));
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

    private CounterpartScope CaptureCounterpartScope(DataOperationContext scope)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (scope.Bound.Values is not null)
            foreach (var pair in scope.Bound.Values) values.Add("scope:" + pair.Key, pair.Value);
        var result = Filter.And(scope.Bound.ReadFilter, _isolationContributors.Length == 0
            ? null
            : ReadScopeFold.Fold(_isolationContributors, scope.ReadScope(_descriptor)));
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
            if (!_routeIsCurrent!(_routeBinding!)) return false;
            var scope = CaptureCounterpartScope(Capture("entity counterpart evidence"));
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
