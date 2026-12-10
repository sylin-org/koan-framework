using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Execution;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Pipeline.Reads;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;

namespace Koan.Data.Core;

/// <summary>
/// The one executor of an Entity read (card RW4): the continuation machine of READ-WINDOW §3 running the read plan.
/// <c>Ready → Read (store) → Finish (Koan stages) → Emit → Advance</c>, then <c>Read</c> again or <c>Done</c>.
///
/// <para>The executor decides nothing. The plan names where each filter class runs, who judges the comparison and the
/// take, and how the read continues; the executor sends the store the part the plan gives it, runs Koan's stages in their
/// fixed order (reverse, scope filter, residual, comparison, take, load, evidence) on what comes back, and continues by
/// seek where the plan says so: after the last <i>candidate</i> the store returned, ending only on the store's short
/// batch. The store's receipt is checked for lies (an ignored seek, an oversized batch, a misreported window), which is
/// input validation of an external party, not a second decision.</para>
/// </summary>
internal sealed partial class EntityInterceptorPipeline<TEntity, TKey>
{
    // The members whose stored form is not the value the application reads: every member but the identity when the Entity
    // has a field transform, since a transform does not say which members it rewrites. A filter on one is Koan's (§4 h).
    private IReadOnlySet<string>? _transformedMembers;
    // The last fact recorded for each read subject, so a read shape that keeps its answer records it once.
    private readonly ConcurrentDictionary<string, string> _readFacts = new(StringComparer.Ordinal);

    private IReadOnlySet<string> TransformedMembers
        => _transformedMembers ??= !_fieldTransform.HasTransforms
            ? new HashSet<string>(StringComparer.Ordinal)
            : typeof(TEntity).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(static property => property.Name)
                .Where(name => !string.Equals(name, _descriptor.Identity.Property.Name, StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);

    private string ReadProvider => _sourcePlan.Adapter ?? _path.Capabilities.Name;

    /// <summary>A read compiled under one operation scope: its plan, what the store receives (no window), and Koan's filters.</summary>
    private sealed record PreparedRead(
        ReadPlan Plan,
        QueryDefinition Store,
        Func<TEntity, bool>? KoanScope,
        Func<TEntity, bool>? KoanResidual,
        Func<TEntity, bool>? Admit)
    {
        public bool KoanFilters => KoanScope is not null || KoanResidual is not null || Admit is not null;
    }

    /// <summary>What the store declares for this host shape. An order the store judges names members of the Entity it stores;
    /// an order over a variant's own member (a variant read through its root) or over a transformed member (the store holds another form) is Koan's.</summary>
    private StoreReadDeclaration DeclarationFor(IReadOnlyList<SortSpec> order)
    {
        var bound = _path.Capabilities.Bound;
        var transformed = TransformedMembers;
        var window = order.All(term => term.Path.Members.Count > 0 &&
                                       term.Path.Members[0].DeclaringType is { } declaring &&
                                       declaring.IsAssignableFrom(typeof(TEntity)) &&
                                       !transformed.Contains(term.Path.Members[0].Name))
            ? bound.Window
            : WindowSupport.None;
        return new StoreReadDeclaration(bound.Query, _filterCaps, window);
    }

    private PreparedRead Prepare(ReadVerb verb, QueryDefinition query, DataOperationContext scope, Func<TEntity, bool>? admit, int? cap,
        bool lapsed = false)
    {
        var isolation = FoldIsolationScope(scope);
        if (isolation is not null) RequireScopeForRead(isolation);
        var shape = new ReadShape(typeof(TEntity), verb)
        {
            Order = query.Sort,
            Filter = query.Filter,
            PinnedScope = isolation,
            // A purge feed reads the rows the movable scope (not-expired) hides; the isolation scope is never dropped.
            MovableScope = lapsed ? null : FoldNonIsolationScope(scope),
            TransformedMembers = TransformedMembers,
            ExaminationCap = cap,
            KoanPredicate = admit is not null,
        };
        var plan = ReadPlan.Compile(shape, DeclarationFor(query.Sort));
        RecordRead(plan);
        if (plan.Refusal is not null) throw new NotSupportedException(plan.Refusal);

        var store = query.WithoutWindow().Where(plan.StoreFilter).WithCountStrategy(null);
        if (store.HasSelect)
            store = admit is not null
                ? store.WithSelect(null)
                : StoreProjection.Ensure(store.WithSort(plan.Order), Filter.And(plan.KoanScopeFilter, plan.KoanResidual), typeof(TEntity))
                    .WithSort(Array.Empty<SortSpec>());
        return new PreparedRead(
            plan,
            store,
            plan.KoanScopeFilter is { } scopeFilter ? InMemoryFilterEvaluator.Compile<TEntity>(scopeFilter) : null,
            plan.KoanResidual is { } residual ? InMemoryFilterEvaluator.Compile<TEntity>(residual) : null,
            admit);
    }

    /// <summary>The one fact for the read, recorded when its answer changes (R82: one subject per read shape).</summary>
    private void RecordRead(ReadPlan plan)
    {
        if (_services?.GetService(typeof(IKoanRuntimeFactRecorder)) is not IKoanRuntimeFactRecorder facts) return;
        var fact = plan.Fact(ReadProvider);
        var said = $"{fact.State}|{fact.ReasonCode}|{fact.Summary}";
        if (_readFacts.TryGetValue(fact.Subject, out var previous) && previous == said) return;
        _readFacts[fact.Subject] = said;
        facts.Record(fact);
    }

    /// <summary>Refuse a stream and say so on the read's own fact: every refusal is a fact (S1R).</summary>
    private QueryStreamRejectedException RefuseStream(ReadPlan? plan, string reason, string correction, int? batchSize)
    {
        var entity = typeof(TEntity).FullName ?? typeof(TEntity).Name;
        if (_services?.GetService(typeof(IKoanRuntimeFactRecorder)) is IKoanRuntimeFactRecorder facts)
        {
            var subject = plan?.Fact(ReadProvider).Subject ?? $"read:{entity}:stream";
            _readFacts.TryRemove(subject, out _);
            facts.Record(new KoanFactDescriptor(
                Infrastructure.Constants.Diagnostics.Codes.ReadPlan,
                KoanFactKind.Capability,
                KoanFactState.Rejected,
                subject,
                $"Refused a stream of {typeof(TEntity).Name} on {ReadProvider}: {correction}",
                reason,
                correction,
                "Koan.Data.Core.Pipeline.Reads",
                $"{ReadProvider}:{entity}"));
        }
        return new QueryStreamRejectedException(entity, ReadProvider, reason, correction, batchSize);
    }

    // --- one store call ---

    /// <summary>One store call: the counterpart is bound to its target and scope, and the receipt is checked for lies. The
    /// read's own isolation scope is the one the plan folded, so a counterpart read captures it once.</summary>
    private async Task<RepositoryQueryResult<TEntity>> CallStore(ReadPlan plan, QueryDefinition call, DataOperationContext scope, CancellationToken ct)
    {
        if (Filter.HasCounterpart(call.Filter))
            return await ExecuteCounterpartRead(call, scope, plan.Shape.PinnedScope, async bound =>
            {
                var result = await _path.Query(scope, bound.Query, ct);
                QueryReceiptValidator.Validate(bound.Query, result);
                result.ReadEvidence = bound.Evidence(result.Items);
                return result;
            }, ct);
        var answered = await _path.Query(scope, call, ct);
        QueryReceiptValidator.Validate(call, answered);
        return answered;
    }

    /// <summary>Koan's stages after the cut, up to the comparison: reverse, then the movable scope, the residual and the
    /// Koan-only predicate on the value the application reads.</summary>
    private List<TEntity> Finish(IReadOnlyList<TEntity> candidates, PreparedRead read, in FieldTransformContext context)
    {
        var kept = new List<TEntity>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var row = Reverse(candidate, in context);
            if (row is null) continue;
            if (read.KoanScope is { } scope && !scope(row)) continue;
            if (read.KoanResidual is { } residual && !residual(row)) continue;
            if (read.Admit is { } admit && !admit(row)) continue;
            kept.Add(row);
        }
        return kept;
    }

    /// <summary>Koan judges the comparison: the seek and the order over the rows that passed every filter, nulls low as Koan's
    /// own order places them (the plan's <see cref="ReadPlan.Nulls"/> where Koan judges).</summary>
    private static IReadOnlyList<TEntity> Compare(IReadOnlyList<TEntity> rows, IReadOnlyList<SortSpec> order, WindowSeek? after)
    {
        IEnumerable<TEntity> seeked = after is null
            ? rows
            : rows.Where(InMemoryFilterEvaluator.Compile<TEntity>(WindowSeek.Predicate(order, after.Key, NullPlacement.Low)));
        return order.Count == 0 ? seeked.ToArray() : InMemorySorter.Apply(seeked, order);
    }

    /// <summary>The place of <paramref name="row"/> in <paramref name="order"/>, read from the candidate as the store returned it.</summary>
    private static WindowSeek KeyOf(TEntity row, IReadOnlyList<SortSpec> order)
    {
        var values = new object?[order.Count];
        for (var index = 0; index < order.Count; index++)
        {
            object? value = row;
            foreach (var member in order[index].Path.Members)
                value = value is null ? null : member switch
                {
                    PropertyInfo property => property.GetValue(value),
                    FieldInfo field => field.GetValue(value),
                    _ => null,
                };
            values[index] = value;
        }
        return new WindowSeek(values);
    }

    // --- list, page, keyset page, top ---

    async Task<WindowRead<TEntity>> IDataQueryBoundary<TEntity, TKey>.Read(WindowRequest request, Func<TEntity, bool>? admit, CancellationToken ct)
        => await ReadWindow(request, admit, ct);

    private async Task<WindowRead<TEntity>> ReadWindow(WindowRequest request, Func<TEntity, bool>? admit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var query = request.Query;
        using var partition = EntityContext.With(partition: query.Partition);
        query = query with { Filter = Filter.Snapshot(query.Filter), Sort = query.Sort.ToArray() };
        // Whoever loads the rows (here or the caller afterwards) needs whole rows.
        if (Lifecycle is { HasLoad: true } && query.HasSelect)
            query = query.WithSelect(null);

        WindowRead<TEntity> read;
        var countLater = false;
        {
            await using var operationScope = await Guard(DataOperationEffect.Read, "entity query", ct);
            var scope = operationScope.Scope;
            var context = TransformContextFor(scope);
            var prepared = Prepare(request.Verb, query, scope, admit, request.ExaminationCap);
            var plan = prepared.Plan;
            if (request.BoundedRequired && (plan.Comparison != ReadJudge.Store || plan.ReadsWhole))
                throw new NotSupportedException(
                    $"The adapter {ReadProvider} backing {typeof(TEntity).Name} does not judge this keyset order's window in bounded store calls, " +
                    "and the caller marked bounded paging Required, so the page is not taken in memory over the candidates read whole. " +
                    "Use a provider that compares and orders these members in its store, or drop the requirement to have Koan judge the order.");

            (read, countLater) = request.ExaminationCap is { } cap && request.Verb == ReadVerb.List
                ? await ReadCapped(prepared, query, cap, scope, context, ct)
                : plan.Continuation == ReadContinuation.Seek
                    ? await ReadBySeek(prepared, query, scope, context, request.ExaminationCap, ct)
                    : await ReadOnce(prepared, query, scope, context, ct, request.ExaminationCap);
        }

        if (countLater && query.CountStrategy is not null)
        {
            var counted = await CountWindow(query, admit, ct);
            read = read with { Total = counted.Value, IsEstimate = counted.IsEstimate, CountExecution = counted.Execution };
        }
        if (request.Load) await ApplyLoadLifecycle(read.Items, ct);
        DataQueryExecution<TEntity, TKey>.ValidateEvidence(read.Evidence, read.Items);
        return read;
    }

    /// <summary>One store call answers the read: the store takes the result, or returns its candidates (in its order where it
    /// judges the comparison) for Koan to finish.</summary>
    private async Task<(WindowRead<TEntity> Read, bool CountLater)> ReadOnce(
        PreparedRead prepared, QueryDefinition query, DataOperationContext scope, FieldTransformContext context,
        CancellationToken ct, int? examinationCap = null)
    {
        var plan = prepared.Plan;
        var take = query.HasPagination ? query.EffectivePageSize() : (int?)null;
        var offset = query.HasPagination ? query.EffectiveOffset() : 0;
        var after = query.Seek;
        var call = prepared.Store;
        if (plan.Comparison == ReadJudge.Store && plan.Order.Count > 0)
            call = call.WithSort(plan.Order).After(plan.Seek(after));
        if (plan.StoreTake == WindowTake.Result)
            call = call.WithPagination(query.EffectivePage(), take!.Value);
        var storeCounts = query.CountStrategy is not null && !prepared.KoanFilters && (plan.StoreTake == WindowTake.Result || take is null);
        if (storeCounts) call = call.WithCountStrategy(query.CountStrategy);

        // A page the store does not take is read whole and sliced here: the examination cap bounds the candidates it reads: a scan-only store stops at the cap (bounded candidates), a store with a query engine is refused past it.
        // A request for one page is never refused for the collection's size: the cap bounds only the candidates Koan itself filters in memory.
        var bound = examinationCap is not null && take is not null && plan.StoreTake != WindowTake.Result && prepared.KoanFilters ? examinationCap : null;
        RepositoryQueryResult<TEntity>? result = null;
        IReadOnlyList<TEntity> candidates;
        IQueryReadEvidence? readEvidence;
        var projectionHandled = false;
        if (bound is { } examine && !_path.Capabilities.Bound.Query)
        {
            var bounded = await CallBounded(plan, call, examine == int.MaxValue ? int.MaxValue : examine + 1, scope, ct);
            if (bounded.CandidateLimitExceeded || bounded.CandidatesExamined > examine)
                return (ExceededRead(bounded.CandidatesExamined), false);
            if (call.HasWindow && !bounded.WindowApplied)
                throw new QueryReceiptRejectedException(typeof(TEntity).FullName ?? typeof(TEntity).Name, QueryReceiptAxis.Window,
                    "The adapter received a window for an order it declares it judges and did not apply it.");
            candidates = bounded.Items;
            readEvidence = bounded.ReadEvidence;
        }
        else
        {
            result = await CallStore(plan, call, scope, ct);
            if (bound is { } cap && result.Items.Count > cap)
                return (ExceededRead(result.Items.Count), false);
            candidates = result.Items;
            readEvidence = result.ReadEvidence;
            projectionHandled = result.ProjectionHandled;
        }
        IReadOnlyList<TEntity> rows = Finish(candidates, prepared, in context);
        if (plan.Comparison == ReadJudge.Koan) rows = Compare(rows, plan.Order, after);
        long? total = storeCounts
            ? result!.TotalCount
            : query.CountStrategy is not null && after is null ? rows.Count : null;
        if (take is { } size && plan.StoreTake != WindowTake.Result)
            rows = rows.Skip(offset).Take(size).ToArray();
        return (new WindowRead<TEntity>(rows)
        {
            Total = total,
            IsEstimate = storeCounts && result!.IsEstimate,
            CountExecution = storeCounts ? result!.CountExecution : total is null ? CountExecutionKind.None : CountExecutionKind.Exact,
            Evidence = readEvidence,
            Projected = projectionHandled,
        }, query.CountStrategy is not null && total is null);
    }

    /// <summary>
    /// The continuation by seek: the store judges the comparison and takes a batch, Koan filters it, and the read continues
    /// after the last candidate the store returned until the result fills or the store returns a short batch (rule 2).
    /// </summary>
    private async Task<(WindowRead<TEntity> Read, bool CountLater)> ReadBySeek(
        PreparedRead prepared, QueryDefinition query, DataOperationContext scope, FieldTransformContext context,
        int? examinationCap, CancellationToken ct)
    {
        var plan = prepared.Plan;
        var take = query.EffectivePageSize();
        var offset = query.EffectiveOffset();
        var need = checked(offset + take);
        var batch = Math.Clamp(need, 1, Infrastructure.Constants.Defaults.UnboundedLoopPageSize);
        var cursor = query.Seek;
        var kept = new List<TEntity>(need);
        var evidence = new List<IQueryReadEvidence>();
        var projected = true;
        long examined = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var call = prepared.Store.WithSort(plan.Order).After(plan.Seek(cursor)).WithPagination(1, batch).AsBatch();
            var result = await CallStore(plan, call, scope, ct);
            projected &= result.ProjectionHandled;
            if (result.ReadEvidence is { } read) evidence.Add(read);
            if (result.Items.Count == 0) break;
            // The cap bounds every candidate the continuation reads, before Koan's filter: a selective filter cannot walk the table.
            examined += result.Items.Count;
            if (examinationCap is { } examine && examined > examine)
                return (ExceededRead(examined), false);
            // A store that ignored the seek hands back the row the read continued from, and the read would never end.
            var next = KeyOf(result.Items[^1], plan.Order);
            if (cursor is not null && result.Items.Any(row => SameKey(KeyOf(row, plan.Order), cursor)))
                throw new QueryReceiptRejectedException(typeof(TEntity).FullName ?? typeof(TEntity).Name, QueryReceiptAxis.Window,
                    "The adapter returned the row the read continued from; it must apply the seek it received.");
            var full = result.Items.Count == batch;
            kept.AddRange(Finish(result.Items, prepared, in context));
            if (kept.Count >= need || !full) break;
            cursor = next;
        }
        return (new WindowRead<TEntity>(kept.Skip(offset).Take(take).ToArray())
        {
            Evidence = ContinuedReadEvidence.Of(evidence),
            Projected = projected && query.HasSelect,
        }, query.CountStrategy is not null);
    }

    /// <summary>An unpaged read bounded by an examination cap: past the cap it reports the safety limit, never a partial set.</summary>
    private async Task<(WindowRead<TEntity> Read, bool CountLater)> ReadCapped(
        PreparedRead prepared, QueryDefinition query, int cap, DataOperationContext scope, FieldTransformContext context,
        CancellationToken ct)
    {
        var plan = prepared.Plan;
        var limit = cap == int.MaxValue ? int.MaxValue : cap + 1;
        if (!prepared.KoanFilters)
        {
            if (query.CountStrategy is { } strategy)
            {
                // A clean count first, then the read.
                var pre = await CountStore(plan, prepared.Store.WithCountStrategy(strategy), scope, ct);
                if (pre.Value > cap)
                    return (new WindowRead<TEntity>([]) { Total = pre.Value, IsEstimate = pre.IsEstimate, Exceeded = true }, false);
                var (whole, later) = await ReadOnce(prepared, query, scope, context, ct);
                return (whole, later);
            }
            // No count asked: one page of the cap and one row past it says whether the read crossed it.
            var paged = query.WithPagination(1, limit) with { Seek = null };
            var probe = await ReadOnce(Prepare(ReadVerb.Page, paged, scope, prepared.Admit, cap), paged, scope, context, ct);
            if (probe.Read.Items.Count > cap)
                return (new WindowRead<TEntity>([]) { Total = probe.Read.Items.Count, Exceeded = true }, false);
            return (probe.Read with { Total = probe.Read.Items.Count, CountExecution = CountExecutionKind.None }, false);
        }

        // Koan filters: the cap bounds the candidates crossing the cut, before Koan's filter (READ-WINDOW §3).
        if (!_path.Capabilities.BoundedCandidates)
            throw new NotSupportedException(
                $"The adapter backing {typeof(TEntity).Name} cannot enforce the requested residual-query safety bound. " +
                "Use a natively pushable filter, explicit provider-bounded paging, or a bounded-capable adapter.");
        var call = prepared.Store;
        if (plan.Comparison == ReadJudge.Store && plan.Order.Count > 0) call = call.WithSort(plan.Order);
        var bounded = await CallBounded(plan, call, limit, scope, ct);
        if (bounded.CandidateLimitExceeded || bounded.CandidatesExamined > limit || bounded.Items.Count > limit)
            return (new WindowRead<TEntity>([]) { Total = limit, Exceeded = true }, false);
        if (call.HasWindow && !bounded.WindowApplied)
            throw new QueryReceiptRejectedException(typeof(TEntity).FullName ?? typeof(TEntity).Name, QueryReceiptAxis.Window,
                "The adapter received a window for an order it declares it judges and did not apply it.");
        IReadOnlyList<TEntity> rows = Finish(bounded.Items, prepared, in context);
        if (plan.Comparison == ReadJudge.Koan) rows = Compare(rows, plan.Order, null);
        return (new WindowRead<TEntity>(rows)
        {
            Total = rows.Count,
            CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
            Evidence = bounded.ReadEvidence,
            Exceeded = rows.Count > cap,
        }, false);
    }

    /// <summary>One bounded candidate call: the store reads at most <paramref name="limit"/> candidates before Koan's filter.</summary>
    private async Task<BoundedQueryResult<TEntity>> CallBounded(
        ReadPlan plan, QueryDefinition call, int limit, DataOperationContext scope, CancellationToken ct)
        => Filter.HasCounterpart(call.Filter)
            ? await ExecuteCounterpartRead(call, scope, plan.Shape.PinnedScope, async bound =>
            {
                var result = await _path.QueryBoundedCandidates(scope, bound.Query, limit, ct);
                return result with { ReadEvidence = bound.Evidence(result.Items) };
            }, ct)
            : await _path.QueryBoundedCandidates(scope, call, limit, ct);

    /// <summary>A paged read that crossed its examination cap: it reports the safety limit with what it saw, never a partial page.</summary>
    private static WindowRead<TEntity> ExceededRead(long seen) => new([]) { Total = seen, Exceeded = true };

    private static bool SameKey(WindowSeek left, WindowSeek right)
    {
        for (var index = 0; index < left.Key.Count; index++)
            if (!Equals(left.Key[index], right.Key[index])) return false;
        return true;
    }

    // --- stream ---

    IAsyncEnumerable<TEntity> IDataQueryBoundary<TEntity, TKey>.Stream(
        QueryDefinition query, int? batchSize, Func<IDisposable>? enter, Func<TEntity, bool>? admit, Action<ReadPlan>? planned,
        CancellationToken ct)
        => StreamWindow(query, batchSize, enter, admit, planned, lapsed: false, ct);

    /// <summary>The mutation feed over rows the movable scope has lapsed (a TTL purge): the same continuation, without the
    /// not-expired scope. The isolation scope still applies.</summary>
    private IAsyncEnumerable<TEntity> StreamLapsed(QueryDefinition query, int batchSize, CancellationToken ct)
        => StreamWindow(query, batchSize, enter: null, admit: null, planned: null, lapsed: true, ct);

    private async IAsyncEnumerable<TEntity> StreamWindow(
        QueryDefinition query,
        int? requestedBatchSize,
        Func<IDisposable>? enter,
        Func<TEntity, bool>? admit,
        Action<ReadPlan>? planned,
        bool lapsed,
        [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        enter ??= static () => NoContext.Instance;
        var batchSize = requestedBatchSize ?? Infrastructure.Constants.Defaults.UnboundedLoopPageSize;
        if (batchSize <= 0)
            throw RefuseStream(null, Infrastructure.Constants.Diagnostics.Reasons.InvalidStreamBatchSize,
                "Use a positive batch size, or omit it to use Koan's bounded default.", batchSize);
        ct.ThrowIfCancellationRequested();
        query = query with { Filter = Filter.Snapshot(query.Filter), Sort = query.Sort.ToArray() };
        query = query.WithoutPagination().WithCountStrategy(null) with { Seek = null };
        if ((Lifecycle is { HasLoad: true } || admit is not null) && query.HasSelect) query = query.WithSelect(null);

        WindowSeek? cursor = null;
        var first = true;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<TEntity> rows;
            IQueryReadEvidence? evidence;
            bool more;
            using (enter())
            {
                using var partition = EntityContext.With(partition: query.Partition);
                await using var operationScope = await Guard(DataOperationEffect.Read, "entity stream", ct);
                var scope = operationScope.Scope;
                var context = TransformContextFor(scope);
                var prepared = Prepare(ReadVerb.Stream, query, scope, admit, null, lapsed);
                var plan = prepared.Plan;
                if (first)
                {
                    first = false;
                    if (plan.Comparison == ReadJudge.Koan &&
                        plan.Order.FirstOrDefault(static term => !TypeClassification.IsSimple(term.Path.ValueType)) is { } unorderable)
                        throw RefuseStream(plan, Infrastructure.Constants.Diagnostics.Reasons.StreamSortNotHandled,
                            DescribeUnorderableKey(unorderable), batchSize);
                    planned?.Invoke(plan);
                }

                RepositoryQueryResult<TEntity> result;
                if (plan.Continuation == ReadContinuation.Seek && plan.Comparison == ReadJudge.Koan)
                {
                    // Koan judges the comparison: the store reads the candidates whole, without the seek, on every call, so a
                    // row deleted ahead of the read is gone and one inserted ahead is there; Koan seeks past the last row it
                    // emitted, orders and takes the batch (READ-WINDOW §3).
                    result = await CallStream(plan, prepared.Store, scope, batchSize, ct);
                    var ordered = Compare(Finish(result.Items, prepared, in context), plan.Order, cursor);
                    more = ordered.Count > batchSize;
                    rows = more ? ordered.Take(batchSize).ToArray() : ordered;
                    // Taken before any row is handed out, so nothing the caller does with a row moves the seek.
                    cursor = rows.Count == 0 ? null : KeyOf(rows[^1], plan.Order);
                }
                else if (plan.Continuation == ReadContinuation.Seek)
                {
                    var call = prepared.Store.WithSort(plan.Order).After(plan.Seek(cursor)).WithPagination(1, batchSize).AsBatch();
                    result = await CallStream(plan, call, scope, batchSize, ct);
                    // A store that ignored the seek hands back the row the stream continued from, and it would never end.
                    if (cursor is not null && result.Items.Any(row => SameKey(KeyOf(row, plan.Order), cursor)))
                        throw RefuseStream(plan, Infrastructure.Constants.Diagnostics.Reasons.InvalidStreamReceipt,
                            "The provider returned the row the stream continued from; it must apply the seek it received.", batchSize);
                    // Taken before any row is handed out, so nothing the caller does with a row moves the seek.
                    cursor = result.Items.Count == 0 ? null : KeyOf(result.Items[^1], plan.Order);
                    more = result.Items.Count == batchSize;
                    rows = Finish(result.Items, prepared, in context);
                }
                else
                {
                    var call = plan.Comparison == ReadJudge.Store ? prepared.Store.WithSort(plan.Order) : prepared.Store;
                    result = await CallStream(plan, call, scope, batchSize, ct);
                    rows = Finish(result.Items, prepared, in context);
                    if (plan.Comparison == ReadJudge.Koan) rows = Compare(rows, plan.Order, null);
                    more = false;
                }
                evidence = result.ReadEvidence;
            }

            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                using (enter())
                {
                    await MaterializeVisible(row, ct).ConfigureAwait(false);
                    DataQueryExecution<TEntity, TKey>.ValidateEvidence(evidence, [row]);
                }
                yield return row;
            }
            if (!more || cursor is null) yield break;
        }
    }

    /// <summary>One store call of a stream: a receipt that misreports the window, or a batch larger than the one taken, is
    /// refused as the stream's own fact.</summary>
    private async Task<RepositoryQueryResult<TEntity>> CallStream(
        ReadPlan plan, QueryDefinition call, DataOperationContext scope, int batchSize, CancellationToken ct)
    {
        RepositoryQueryResult<TEntity> result;
        try
        {
            result = await CallStore(plan, call, scope, ct);
        }
        catch (QueryReceiptRejectedException receipt) when (receipt.Axis == QueryReceiptAxis.Bound)
        {
            throw RefuseStream(plan, Infrastructure.Constants.Diagnostics.Reasons.StreamPageLimitExceeded,
                $"The provider returned more than the requested {batchSize} candidates; correct or replace the adapter.", batchSize);
        }
        catch (QueryReceiptRejectedException receipt)
        {
            throw RefuseStream(plan, Infrastructure.Constants.Diagnostics.Reasons.InvalidStreamReceipt, receipt.Correction, batchSize);
        }
        return result;
    }

    /// <summary>
    /// Explains, in the caller's terms, why a key cannot order a stream. A key naming a whole object has no ordering
    /// anywhere: no store can order by it and neither can Koan, whose sorter would compare <c>ToString()</c> and produce a
    /// stable-looking nonsense. The message names a value inside the object that exists.
    /// </summary>
    private static string DescribeUnorderableKey(SortSpec unordered)
    {
        var type = unordered.Path.ValueType;
        var example = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(static property => property.GetIndexParameters().Length == 0)
            .FirstOrDefault(static property => TypeClassification.IsSimple(property.PropertyType));
        var suggestion = example is null
            ? "a single value rather than a whole object"
            : $"{unordered.Path.DotPath}.{example.Name}";
        return $"'{unordered.Path.DotPath}' is a {type.Name}, which has no ordering of its own — no store " +
               $"can order by a whole object, and neither can Koan. Order by {suggestion} instead.";
    }

    // --- count ---

    Task<CountResult> IDataQueryBoundary<TEntity, TKey>.Count(QueryDefinition query, Func<TEntity, bool>? admit, CancellationToken ct)
        => CountWindow(query, admit, ct);

    private async Task<CountResult> CountWindow(QueryDefinition query, Func<TEntity, bool>? admit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var partition = EntityContext.With(partition: query.Partition);
        query = query with { Filter = Filter.Snapshot(query.Filter), Sort = Array.Empty<SortSpec>() };
        query = query.WithoutWindow().WithSelect(null);
        await using var operationScope = await Guard(DataOperationEffect.Read, "entity count", ct);
        var scope = operationScope.Scope;
        var prepared = Prepare(ReadVerb.Count, query, scope, admit, null);
        if (prepared.Plan.CountJudge == ReadJudge.Store)
            return await CountStore(prepared.Plan, prepared.Store.WithCountStrategy(query.CountStrategy), scope, ct);

        // Koan counts the candidates of the filter the store applies, on the value the application reads.
        var result = await CallStore(prepared.Plan, prepared.Store, scope, ct);
        return CountResult.Exact(Finish(result.Items, prepared, TransformContextFor(scope)).Count);
    }

    private Task<CountResult> CountStore(ReadPlan plan, QueryDefinition call, DataOperationContext scope, CancellationToken ct)
        => Filter.HasCounterpart(call.Filter)
            ? ExecuteCounterpartRead(call, scope, plan.Shape.PinnedScope, bound => _path.Count(scope, bound.Query, ct), ct)
            : _path.Count(scope, call, ct);

    private sealed class NoContext : IDisposable
    {
        public static readonly NoContext Instance = new();
        public void Dispose() { }
    }
}
