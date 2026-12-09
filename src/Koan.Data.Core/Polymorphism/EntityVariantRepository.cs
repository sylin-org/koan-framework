using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Execution;
using Koan.Data.Core.Pipeline.Reads;

namespace Koan.Data.Core.Polymorphism;

/// <summary>
/// Exact-variant CRUD view over one root semantic repository. It never selects or constructs a physical adapter.
/// <para>A variant's set read is its root's read (R86): the root's read executor answers it, with the variant's membership
/// and the caller's filter (named in the variant's own members) as a Koan-only predicate after the cut. Set mutations
/// (<c>DeleteAll</c>, <c>RemoveAll</c>) stay the root's alone.</para>
/// </summary>
internal sealed class EntityVariantRepository<TRoot, TVariant, TKey> :
    IDataRepository<TVariant, TKey>,
    IInsertOnlyRepository<TVariant, TKey>,
    IQueryRepository<TVariant, TKey>,
    IDataQueryBoundary<TVariant, TKey>,
    IHasDataCapabilities,
    Routing.IRoutedRepository
    where TRoot : class, IEntity<TKey>
    where TVariant : class, IEntity<TKey>
    where TKey : notnull
{
    // TVariant derives from TRoot, checked once below instead of by a type constraint: the view is closed from the root's
    // generated operations, which know TRoot but receive TVariant from the caller (ARCH-0150).
    private readonly Func<IDataRepository<TRoot, TKey>> _root;

    public EntityVariantRepository(Func<IDataRepository<TRoot, TKey>> root)
    {
        if (!typeof(TRoot).IsAssignableFrom(typeof(TVariant)))
            throw new InvalidOperationException(
                $"'{typeof(TVariant).FullName}' is not a variant of Entity root '{typeof(TRoot).FullName}'.");
        _root = root ?? throw new ArgumentNullException(nameof(root));
    }

    private static TRoot AsRoot(TVariant model) => (TRoot)(object)model;

    /// <summary>A variant is held where its root is stored.</summary>
    public Routing.DataRouteBinding? RouteBinding => (_root() as Routing.IRoutedRepository)?.RouteBinding;

    public Task EnsureReady(CancellationToken ct = default) => _root().EnsureReady(ct);

    public async Task<TVariant?> Get(TKey id, CancellationToken ct = default)
    {
        var root = _root();
        using var _ = EntityMaterializationScope.Enter(typeof(TRoot), typeof(TVariant));
        return Convert(await root.Get(id, ct).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<TVariant?>> GetMany(
        IEnumerable<TKey> ids,
        CancellationToken ct = default)
    {
        var root = _root();
        using var _ = EntityMaterializationScope.Enter(typeof(TRoot), typeof(TVariant));
        var values = await root.GetMany(ids, ct).ConfigureAwait(false);
        return values.Select(Convert).ToArray();
    }

    public async Task<MutationResult<TVariant, TKey>> Insert(TVariant model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        EntityTypeCatalog.Register(typeof(TVariant));
        if (_root() is not IInsertOnlyRepository<TRoot, TKey> inserts)
            throw new NotSupportedException($"The root repository for {typeof(TVariant).Name} does not support atomic insertion.");
        var result = await inserts.Insert(AsRoot(model), ct).ConfigureAwait(false);
        return new(result.Key, result.Outcome, Convert(result.Entity), result.CommitOutcome);
    }

    public async Task<TVariant> Upsert(TVariant model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        EntityTypeCatalog.Register(typeof(TVariant));
        var value = await _root().Upsert(AsRoot(model), ct).ConfigureAwait(false);
        return Convert(value)
            ?? throw new InvalidDataException(
                $"Root repository '{typeof(TRoot).FullName}' returned null after saving '{typeof(TVariant).FullName}'.");
    }

    // NK-015: a variant view shares the root's identity space, so a delete proves membership first: an id that
    // resolves to another variant (or to nothing visible) is not this view's row, exactly as Get refuses it. The
    // check-then-delete residual is the one every keyed facade delete carries (DATA-0124).
    public async Task<bool> Delete(TKey id, CancellationToken ct = default)
    {
        var root = _root();
        return (await Members(root, [id], ct).ConfigureAwait(false)).Count == 1 &&
               await root.Delete(id, ct).ConfigureAwait(false);
    }

    public Task<int> UpsertMany(IEnumerable<TVariant> models, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(models);
        EntityTypeCatalog.Register(typeof(TVariant));
        return _root().UpsertMany(models.Cast<TRoot>(), ct);
    }

    public async Task<int> DeleteMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var root = _root();
        var requested = ids as IReadOnlyList<TKey> ?? ids.ToArray();
        var members = await Members(root, requested, ct).ConfigureAwait(false);
        return members.Count == 0
            ? 0
            : await root.DeleteMany(requested.Where(members.Contains).ToArray(), ct).ConfigureAwait(false);
    }

    /// <summary>The requested ids whose visible root row materializes as this variant.</summary>
    private static async Task<HashSet<TKey>> Members(
        IDataRepository<TRoot, TKey> root,
        IReadOnlyList<TKey> ids,
        CancellationToken ct)
    {
        var members = new HashSet<TKey>();
        if (ids.Count == 0) return members;
        IReadOnlyList<TRoot?> rows;
        using (EntityMaterializationScope.Enter(typeof(TRoot), typeof(TVariant)))
            rows = await root.GetMany(ids.Distinct().ToArray(), ct).ConfigureAwait(false);
        foreach (var row in rows)
            if (row is TVariant variant) members.Add(variant.Id);
        return members;
    }

    public Task<int> DeleteAll(CancellationToken ct = default)
        => throw SetOperation(nameof(DeleteAll));

    public Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default)
        => throw SetOperation(nameof(RemoveAll));

    private IDataQueryBoundary<TRoot, TKey> Reader
        => _root() as IDataQueryBoundary<TRoot, TKey>
           ?? throw new NotSupportedException(
               $"The root repository for {typeof(TVariant).Name} is not the Entity pipeline, so it cannot read the variant's rows.");

    /// <summary>The variant's membership and the caller's filter over the variant, as one Koan-only predicate over root rows;
    /// <paramref name="also"/> is a predicate the caller adds.</summary>
    private static Func<TRoot, bool> Admit(Filter? filter, Func<TVariant, bool>? also = null)
    {
        var matches = filter is null ? null : InMemoryFilterEvaluator.Compile<TVariant>(filter);
        return row => row is TVariant variant && (matches is null || matches(variant)) && (also is null || also(variant));
    }

    /// <summary>The root's definition of a variant read: the window and partition stay, the filter becomes Koan's.</summary>
    private static QueryDefinition RootQuery(QueryDefinition query) => query.Where(null);

    public async Task<RepositoryQueryResult<TVariant>> Query(
        QueryDefinition query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var read = await Read(new WindowRequest(
            query.Seek is not null ? ReadVerb.Keyset : query.HasPagination ? ReadVerb.Page : ReadVerb.List, query), null, ct)
            .ConfigureAwait(false);
        return new RepositoryQueryResult<TVariant>
        {
            Items = read.Items,
            FilterHandled = query.Filter is not null,
            WindowApplied = query.HasWindow,
            TotalCount = query.CountStrategy is null ? null : read.Total,
            CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
            ReadEvidence = read.Evidence
        };
    }

    public Task<CountResult> Count(
        QueryDefinition query,
        CancellationToken ct = default)
        => Count(query, null, ct);

    public async Task<WindowRead<TVariant>> Read(WindowRequest request, Func<TVariant, bool>? admit = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var read = await Reader.Read(request with { Query = RootQuery(request.Query) }, Admit(request.Query.Filter, admit), ct)
            .ConfigureAwait(false);
        return read.As<TVariant>();
    }

    public async IAsyncEnumerable<TVariant> Stream(
        QueryDefinition query,
        int? batchSize,
        Func<IDisposable>? enter = null,
        Func<TVariant, bool>? admit = null,
        Action<ReadPlan>? planned = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await foreach (var row in Reader.Stream(RootQuery(query), batchSize, enter, Admit(query.Filter, admit), planned, ct)
                           .WithCancellation(ct).ConfigureAwait(false))
            yield return (TVariant)(object)row;
    }

    public Task<CountResult> Count(QueryDefinition query, Func<TVariant, bool>? admit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Reader.Count(RootQuery(query), Admit(query.Filter, admit), ct);
    }

    public async IAsyncEnumerable<TVariant> UnorderedStream(
        QueryDefinition query,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var row in Stream(query, null, ct: ct).WithCancellation(ct).ConfigureAwait(false))
            yield return row;
    }

    public Task MaterializeVisible(IReadOnlyList<TVariant> entities, CancellationToken ct = default)
        => Reader.MaterializeVisible(entities.Cast<TRoot>().ToArray(), ct);

    public ValueTask MaterializeVisible(TVariant entity, CancellationToken ct = default)
        => Reader.MaterializeVisible(AsRoot(entity), ct);

    public IBatchSet<TVariant, TKey> CreateBatch()
    {
        var root = _root();
        return new VariantBatch(root, root.CreateBatch());
    }

    public DataCapabilities Capabilities =>
        DataCapabilities.For(_root(), typeof(TRoot).Name) with
        {
            ConditionalReplace = false,
            ConditionalDelete = false
        };

    private static TVariant? Convert(TRoot? value)
    {
        if (value is null)
        {
            return default;
        }

        if (value is TVariant variant)
        {
            return variant;
        }

        throw new InvalidDataException(
            $"Entity '{value.Id}' belongs to runtime type '{value.GetType().FullName}', not requested variant " +
            $"'{typeof(TVariant).FullName}'.");
    }

    private static NotSupportedException SetOperation(string operation)
        => new(
            $"'{operation}' is a set operation and cannot target variant '{typeof(TVariant).Name}' independently. " +
            $"Use the Entity root '{typeof(TRoot).Name}'.");

    /// <summary>
    /// Queues the builder's operations and replays them into the root batch at Save, so a delete is dispatched only
    /// for a member of this variant (NK-015). Another variant's id reports <see cref="BatchItemOutcome.Missing"/> in
    /// its builder position, the outcome a missing id reports (DATA-0124).
    /// </summary>
    private sealed class VariantBatch(IDataRepository<TRoot, TKey> rootRepository, IBatchSet<TRoot, TKey> root)
        : IBatchSet<TVariant, TKey>
    {
        private readonly List<Action<IBatchSet<TRoot, TKey>>> _operations = [];
        private readonly Dictionary<int, TKey> _deletes = [];

        public bool IsAtomic => root.IsAtomic;
        public bool ReportsItemOutcomes => root.ReportsItemOutcomes;

        public IBatchSet<TVariant, TKey> Add(TVariant entity)
            => Queue(batch => batch.Add(AsRoot(entity)));

        public IBatchSet<TVariant, TKey> Update(TVariant entity)
            => Queue(batch => batch.Update(AsRoot(entity)));

        public IBatchSet<TVariant, TKey> Update(TKey id, Action<TVariant> mutate)
            => Queue(batch => batch.Update(id, entity =>
            {
                if (entity is not TVariant variant)
                {
                    throw new InvalidDataException(
                        $"Batch update '{id}' resolved '{entity.GetType().FullName}', not '{typeof(TVariant).FullName}'.");
                }

                mutate(variant);
            }));

        public IBatchSet<TVariant, TKey> Delete(TKey id)
        {
            _deletes[_operations.Count] = id;
            _operations.Add(batch => batch.Delete(id));
            return this;
        }

        public IBatchSet<TVariant, TKey> Clear()
            => throw SetOperation("Batch.Clear");

        public async Task<BatchResult> Save(
            BatchOptions? options = null,
            CancellationToken ct = default)
        {
            var members = await Members(rootRepository, _deletes.Values.ToArray(), ct).ConfigureAwait(false);
            var native = new int[_operations.Count];
            var dispatched = 0;
            for (var index = 0; index < _operations.Count; index++)
            {
                if (_deletes.TryGetValue(index, out var id) && !members.Contains(id))
                {
                    native[index] = -1;
                    continue;
                }

                _operations[index](root);
                native[index] = dispatched++;
            }

            var result = await root.Save(options, ct).ConfigureAwait(false);
            if (dispatched == _operations.Count || !result.HasCompleteItemOutcomes) return result;
            var byNative = result.Items.ToDictionary(static item => item.Index);
            var items = new BatchItemResult[_operations.Count];
            for (var index = 0; index < _operations.Count; index++)
                items[index] = native[index] < 0
                    ? new BatchItemResult(index, BatchOperation.Delete, BatchItemOutcome.Missing)
                    : byNative[native[index]] with { Index = index };
            return result with { Items = items };
        }

        private VariantBatch Queue(Action<IBatchSet<TRoot, TKey>> operation)
        {
            _operations.Add(operation);
            return this;
        }
    }
}
