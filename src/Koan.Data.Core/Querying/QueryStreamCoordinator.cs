using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Sorting;

namespace Koan.Data.Core.Querying;

/// <summary>
/// The one Entity stream algorithm. An identity-ordered stream reads one batch at a time and continues after the last
/// identity; any other order, or an identity whose order no two stores are proven to share, is read once. Koan finishes
/// whatever the store did not do (the filter, the order, the batch); it refuses only a store that misreports what it did.
/// The seek and the order are always judged on one side: the store judges both, or Koan judges both.
/// </summary>
internal static class QueryStreamCoordinator
{
    public static async IAsyncEnumerable<TEntity> Execute<TEntity, TKey>(
        IDataRepository<TEntity, TKey> repository,
        QueryDefinition query,
        string provider,
        int? requestedBatchSize,
        IKoanRuntimeFactRecorder? facts,
        Func<IDisposable> enterContext,
        [EnumeratorCancellation] CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(enterContext);

        var batchSize = requestedBatchSize ?? Infrastructure.Constants.Defaults.UnboundedLoopPageSize;
        if (batchSize <= 0)
            throw Reject<TEntity>(facts, provider,
                Infrastructure.Constants.Diagnostics.Reasons.InvalidStreamBatchSize,
                "Use a positive batch size, or omit it to use Koan's bounded default.", batchSize);

        // A variant is a view over its root's pipeline that serves no set read of its own. Until the read executor serves
        // a variant read through the root (RW4), the stream says so before it reads anything.
        if (repository is not EntityInterceptorPipeline<TEntity, TKey> pipeline)
            throw Reject<TEntity>(facts, provider,
                Infrastructure.Constants.Diagnostics.Reasons.UnsupportedVariantStream,
                Model.EntityDescriptor.For(typeof(TEntity)) is { IsVariant: true } variant
                    ? $"Stream the root Entity '{variant.RootType.Name}' and keep the rows that are {typeof(TEntity).Name}; a variant stream is not served until card RW4."
                    : $"Stream {typeof(TEntity).Name} through its Entity root; a repository outside the Entity pipeline is not streamed.",
                batchSize);

        ct.ThrowIfCancellationRequested();

        var support = pipeline.FilterSupport;
        var ordered = EnsureTotalOrder<TEntity, TKey>(query.WithoutPagination().WithCountStrategy(null));
        var identity = Model.EntityDescriptor.For(typeof(TEntity)).Identity.Property;
        var leadsWithIdentity = ordered.Sort.Count > 0 && IsEntityIdentifier<TEntity, TKey>(ordered.Sort[0].Path);
        var seek = leadsWithIdentity && IsProviderStableIdentifierType(identity.PropertyType)
            ? Keyset<TEntity>.IdentityFirst(ordered.Sort, IsEntityIdentifier<TEntity, TKey>)
            : null;

        if (seek is null)
        {
            await foreach (var item in ReadOnce(pipeline, ordered, support, provider, batchSize, facts, enterContext,
                               leadsWithIdentity
                                   ? $"{typeof(TEntity).Name} is keyed by {identity.PropertyType.Name}, whose order is proven alike only for string, Guid, int and long identities (DATA-0107), so Koan read the candidates once and ordered them"
                                   : $"the order leads with '{ordered.Sort[0].Path.DotPath}', which a stream cannot yet continue from, so Koan read the candidates once and ordered them",
                               leadsWithIdentity
                                   ? "Key the Entity by a string, Guid, int or long to stream it in bounded batches."
                                   : "Order by the identity to stream in bounded batches; a stream in another order continues in batches from card RW7 (R79).",
                               ct).ConfigureAwait(false))
                yield return item;
            yield break;
        }

        // Who judges the comparison (seek and order). The store does when it can compare the identity and, as its receipt
        // shows, applies the order; otherwise Koan reads the candidates without the seek and judges both itself. A store
        // that compares in its own collation while Koan orders ordinally would skip or repeat rows, so the two never mix.
        var koanJudges = !seek.Pushes(support);
        var koanJudgesBecause = koanJudges
            ? ($"{provider} cannot compare the identity in its store, so each batch read the candidates whole and Koan applied the seek, the order and the batch",
               "Route the Entity to an adapter that compares its identity in the store to bound each batch.")
            : default;
        object? cursor = null;
        (string Reason, string Because)? recorded = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var after = cursor is null ? null : seek.After(new KeysetKey([cursor]));
            QueryDefinition candidateQuery;
            Filter? remaining;
            if (koanJudges)
            {
                // The store receives the filter it can apply, without the seek and without the order.
                (candidateQuery, remaining) = FilterPushdownCoordinator.Plan(ordered, support, typeof(TEntity));
                candidateQuery = candidateQuery.WithSort(Array.Empty<SortSpec>());
            }
            else
            {
                // The store seeks, orders and takes the batch; Koan finishes any filter it cannot apply. A batch take may
                // precede Koan's filter because the stream continues from the last candidate, not the last row it yields.
                (candidateQuery, remaining) = FilterPushdownCoordinator.Plan(
                    ordered.Where(Filter.And(ordered.Filter, after)), support, typeof(TEntity));
                candidateQuery = candidateQuery.WithPagination(1, batchSize);
            }

            var candidates = await ReadCandidates(pipeline, candidateQuery, provider, batchSize, facts, enterContext, ct)
                .ConfigureAwait(false);

            if (!koanJudges && !candidates.SortFullyHandled(candidateQuery))
            {
                // The first read carries no seek, so its candidates are whole and Koan's order is the only one judged; from
                // here Koan judges the seek too. A store that ordered earlier batches has judged part of the stream, and
                // continuing in Koan's order from its key could skip or repeat rows.
                if (after is not null)
                    throw Reject<TEntity>(facts, provider,
                        Infrastructure.Constants.Diagnostics.Reasons.StreamSortNotHandled,
                        $"{provider} applied the identity order to an earlier batch but not to this one; use an adapter that applies the order it is given on every read.",
                        batchSize);
                koanJudges = true;
                koanJudgesBecause = (
                    $"{provider} did not apply the identity order, so Koan judged the seek and the order itself over a whole read per batch",
                    "Use an adapter that orders by the identity in its store; Koan never pairs a store's seek with its own order.");
            }

            IReadOnlyList<TEntity> batch;
            object? last;
            bool exhausted;
            if (koanJudges)
            {
                var exact = FilterPushdownCoordinator.Finalize(
                    ordered.Where(Filter.And(ordered.Filter, after)), candidateQuery, Filter.And(remaining, after), candidates);
                batch = exact.Page.Take(batchSize).ToArray();
                last = batch.Count == 0 ? null : batch[^1].Id;
                exhausted = batch.Count < batchSize;
                RecordStrategy<TEntity>(facts, provider, ref recorded, bounded: false, koanJudgesBecause.Item1, koanJudgesBecause.Item2, batchSize);
            }
            else
            {
                var candidateBatch = FilterPushdownCoordinator.Finalize(candidateQuery, candidateQuery, null, candidates).Page;
                // A store that ignored the seek hands back the row the stream continued from, and the stream would never end.
                if (cursor is not null && candidateBatch.Any(item => Equals(item.Id, cursor)))
                    throw Reject<TEntity>(facts, provider,
                        Infrastructure.Constants.Diagnostics.Reasons.InvalidStreamReceipt,
                        "The provider returned the row the stream continued from; it must apply the identity seek it received.",
                        batchSize);
                batch = remaining is null
                    ? candidateBatch
                    : candidateBatch.Where(InMemoryFilterEvaluator.Compile<TEntity>(remaining)).ToArray();
                // Taken before any row is handed out, so nothing the caller does with a row moves the seek.
                last = candidateBatch.Count == 0 ? null : candidateBatch[^1].Id;
                exhausted = candidateBatch.Count < batchSize;
                if (!candidates.PaginationHandled)
                    RecordStrategy<TEntity>(facts, provider, ref recorded, bounded: false,
                        $"{provider} did not take the batch it was asked for, so each read returned every candidate after the last identity and Koan took the batch",
                        "Use an adapter that applies the requested page in its store to bound each batch.", batchSize);
                else if (candidates.MaterializedAllCandidates)
                    RecordStrategy<TEntity>(facts, provider, ref recorded, bounded: false,
                        $"{provider} answered each batch from every candidate it holds in memory",
                        "A memory-resident store reads this way; route the Entity to an adapter that pages in its store when the set is large.", batchSize);
                else
                    RecordStrategy<TEntity>(facts, provider, ref recorded, bounded: true, remaining is null
                        ? "each page continuing after the last identity read"
                        : "each page continuing after the last identity read, with the filter the store cannot apply finished by Koan", null, batchSize);
            }

            foreach (var item in batch)
            {
                ct.ThrowIfCancellationRequested();
                using (enterContext())
                {
                    await DataQueryExecution<TEntity, TKey>.MaterializeVisible(pipeline, item, ct).ConfigureAwait(false);
                    DataQueryExecution<TEntity, TKey>.ValidateEvidence(candidates.ReadEvidence, [item]);
                }
                yield return item;
            }
            if (exhausted || last is null)
                yield break;
            cursor = last;
        }
    }

    /// <summary>One read of every candidate, finished and ordered by Koan, for a stream that cannot continue from a key.</summary>
    private static async IAsyncEnumerable<TEntity> ReadOnce<TEntity, TKey>(
        EntityInterceptorPipeline<TEntity, TKey> pipeline,
        QueryDefinition ordered,
        FilterSupport support,
        string provider,
        int batchSize,
        IKoanRuntimeFactRecorder? facts,
        Func<IDisposable> enterContext,
        string because,
        string correction,
        [EnumeratorCancellation] CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var (candidateQuery, remaining) = FilterPushdownCoordinator.Plan(ordered, support, typeof(TEntity));
        var candidates = await ReadCandidates(pipeline, candidateQuery, provider, batchSize, facts, enterContext, ct)
            .ConfigureAwait(false);
        var exact = FilterPushdownCoordinator.Finalize(ordered, candidateQuery, remaining, candidates);
        RecordMaterializedBulkRead<TEntity>(facts, provider, because, correction);
        foreach (var item in exact.Page)
        {
            ct.ThrowIfCancellationRequested();
            using (enterContext())
            {
                await DataQueryExecution<TEntity, TKey>.MaterializeVisible(pipeline, item, ct).ConfigureAwait(false);
                DataQueryExecution<TEntity, TKey>.ValidateEvidence(candidates.ReadEvidence, [item]);
            }
            yield return item;
        }
    }

    /// <summary>
    /// Reads one set of candidates and refuses what the stream cannot finish: a receipt that misreports what the store did
    /// (whether the pipeline's counterpart read or this check finds it), a page larger than the one the store took, or an
    /// order the store did not apply over a key nothing can order. A key Koan can order it orders itself; only a whole
    /// object, which has no ordering anywhere, is refused.
    /// </summary>
    private static async Task<RepositoryQueryResult<TEntity>> ReadCandidates<TEntity, TKey>(
        EntityInterceptorPipeline<TEntity, TKey> pipeline,
        QueryDefinition candidateQuery,
        string provider,
        int batchSize,
        IKoanRuntimeFactRecorder? facts,
        Func<IDisposable> enterContext,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        RepositoryQueryResult<TEntity> candidates;
        try
        {
            using (enterContext())
                candidates = await DataQueryExecution<TEntity, TKey>
                    .QueryCandidates(pipeline, pipeline, candidateQuery, ct).ConfigureAwait(false);

            // A store that took the page it was given must not return more than that page.
            if (candidateQuery.HasPagination && candidates.PaginationHandled && candidates.Items.Count > batchSize)
                throw Reject<TEntity>(facts, provider,
                    Infrastructure.Constants.Diagnostics.Reasons.StreamPageLimitExceeded,
                    $"The provider returned more than the requested {batchSize} candidates; correct or replace the adapter.",
                    batchSize);
            QueryReceiptValidator.Validate(candidateQuery, candidates);
        }
        catch (QueryReceiptRejectedException receipt)
        {
            throw Reject<TEntity>(facts, provider,
                Infrastructure.Constants.Diagnostics.Reasons.InvalidStreamReceipt,
                receipt.Correction,
                batchSize);
        }

        if (!candidates.SortFullyHandled(candidateQuery))
        {
            var unorderable = candidateQuery.Sort
                .Where(spec => !candidates.SortHandled.Contains(spec) && !TypeClassification.IsSimple(spec.Path.ValueType))
                .ToArray();
            if (unorderable.Length > 0)
                throw Reject<TEntity>(facts, provider,
                    Infrastructure.Constants.Diagnostics.Reasons.StreamSortNotHandled,
                    DescribeUnorderableKey(unorderable[0]),
                    batchSize);
        }
        return candidates;
    }

    /// <summary>
    /// Explains, in the caller's terms, why a key cannot order a stream. A key naming a whole object has no ordering
    /// anywhere: no store can order by it and neither can Koan, whose sorter would compare <c>ToString()</c> and produce
    /// a stable-looking nonsense. A materializing read is therefore not offered; the message names a value inside the
    /// object that exists.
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

    /// <summary>Says how the stream is read, once, and again only when the answer changes (a store that stops ordering).</summary>
    private static void RecordStrategy<TEntity>(
        IKoanRuntimeFactRecorder? facts,
        string provider,
        ref (string Reason, string Because)? recorded,
        bool bounded,
        string because,
        string? correction,
        int batchSize)
    {
        var reason = bounded
            ? Infrastructure.Constants.Diagnostics.Reasons.ProviderBoundedPaging
            : Infrastructure.Constants.Diagnostics.Reasons.MaterializedBulkRead;
        if (recorded is { } previous && previous.Reason == reason && previous.Because == because) return;
        recorded = (reason, because);
        if (bounded)
            Record<TEntity>(facts, provider, KoanFactState.Selected,
                $"Selected provider-bounded paging for {typeof(TEntity).Name} with a maximum candidate page of {batchSize}, {because}.",
                reason, null);
        else
            RecordMaterializedBulkRead<TEntity>(facts, provider, because, correction!);
    }

    internal static QueryDefinition EnsureTotalOrder<TEntity, TKey>(QueryDefinition query)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (!query.HasSort)
            return query.WithSort<TEntity>(sort => sort.OrderBy(entity => entity.Id));

        var interfaceId = ExpressionMemberPath.From<TEntity, TKey>(entity => entity.Id).Members[0];
        var concreteId = Model.EntityDescriptor.For(typeof(TEntity)).Identity.Property;
        var hasId = query.Sort.Any(spec =>
            !spec.Path.TraversesCollection &&
            spec.Path.Members.Count == 1 &&
            (spec.Path.Members[0].Equals(interfaceId) || spec.Path.Members[0].Equals(concreteId)));
        return hasId ? query : query.ThenBy<TEntity, TKey>(entity => entity.Id);
    }

    // A stream ordered by the identity seeks on it in the store (Keyset), so the identity needs an order the store applies
    // the same way to ORDER BY and to a comparison. That is proven for these on SQLite, PostgreSQL and MongoDB; a stream
    // over any other identity is read once and ordered by Koan. No other key shape is inferred merely because business
    // fields of that CLR type have portable ordering.
    internal static bool IsProviderStableIdentifierType(Type type)
        => type == typeof(string) || type == typeof(Guid) || type == typeof(int) || type == typeof(long);

    private static bool IsEntityIdentifier<TEntity, TKey>(MemberPath path)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (path.TraversesCollection || path.Members.Count != 1) return false;

        var member = path.Members[0];
        var interfaceId = ExpressionMemberPath.From<TEntity, TKey>(entity => entity.Id).Members[0];
        var concreteId = Model.EntityDescriptor.For(typeof(TEntity)).Identity.Property;
        return member.Equals(interfaceId) || member.Equals(concreteId);
    }

    /// <summary>
    /// Record that this Entity was read by materializing its candidates, with the condition that made it so and the
    /// correction that condition calls for. It is a selected strategy, not a rejection, recorded on the same fact code as
    /// streaming so "how was this read?" has one answer (DATA-0113).
    /// </summary>
    internal static void RecordMaterializedBulkRead<TEntity>(
        IKoanRuntimeFactRecorder? facts,
        string provider,
        string because,
        string correction)
        => Record<TEntity>(facts, provider, KoanFactState.Selected,
            $"Materialized bulk read for {typeof(TEntity).Name} because {because}.",
            Infrastructure.Constants.Diagnostics.Reasons.MaterializedBulkRead,
            correction);

    private static QueryStreamRejectedException Reject<TEntity>(
        IKoanRuntimeFactRecorder? facts,
        string provider,
        string reason,
        string correction,
        int? batchSize)
    {
        Record<TEntity>(facts, provider, KoanFactState.Rejected,
            $"Rejected unbounded stream execution for {typeof(TEntity).Name}.", reason, correction);
        return new QueryStreamRejectedException(
            typeof(TEntity).FullName ?? typeof(TEntity).Name,
            provider,
            reason,
            correction,
            batchSize);
    }

    private static void Record<TEntity>(
        IKoanRuntimeFactRecorder? facts,
        string provider,
        KoanFactState state,
        string summary,
        string reason,
        string? correction)
    {
        if (facts is null) return;
        var entity = typeof(TEntity).FullName ?? typeof(TEntity).Name;
        var subject = $"stream:{entity}";
        facts.Record(new KoanFactDescriptor(
            Infrastructure.Constants.Diagnostics.Codes.StreamExecution,
            KoanFactKind.Capability,
            state,
            subject,
            summary,
            reason,
            correction,
            "Koan.Data.Core.Querying",
            $"{provider}:{entity}"));
    }
}
