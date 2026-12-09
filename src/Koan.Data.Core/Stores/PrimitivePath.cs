using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Abstractions.Transactions;
using Koan.Data.Core.Failures;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Sorting;

namespace Koan.Data.Core.Stores;

/// <summary>Data's execution of Entity operations over the five record primitives.</summary>
internal sealed partial class PrimitivePath<TEntity, TKey> : IStorePath<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const int ScanBatchSize = 128;
    private readonly SourceBinding _binding;
    private readonly IDataStore<TEntity, TKey> _store;
    private readonly StoreProfile _profile;
    private readonly SemaphoreSlim? _writeGate;
    private readonly IStoreQuery<TEntity, TKey>? _query;
    private readonly IBulkRead<TEntity, TKey>? _bulkRead;
    private readonly IBulkWrite<TEntity, TKey>? _bulkWrite;
    private readonly IBulkRemove<TKey>? _bulkRemove;
    private readonly IStoreAggregate<TEntity, TKey>? _aggregate;
    private readonly IFastCount<TEntity, TKey>? _fastCount;
    private readonly IFastClear? _fastClear;
    private readonly INativeExpiry<TEntity, TKey>? _nativeExpiry;
    private readonly IPartialWrite<TEntity, TKey>? _partialWrite;
    private readonly IRevisionedWrite<TEntity, TKey>? _revisioned;
    private readonly IAtomicBatch<TEntity, TKey>? _atomicBatch;
    private readonly IIndexStore? _indexStore;
    private readonly IStoreGeneratedIdentity? _identity;
    private readonly IInsertOnly<TEntity, TKey>? _insert;
    private readonly IConditionalReplace<TEntity, TKey>? _replace;
    private readonly IConditionalRemove<TKey>? _remove;
    private readonly IRawStoreQuery<TEntity, TKey>? _rawQuery;
    private readonly ILexicalStore<TEntity, TKey>? _lexical;
    private readonly IBoundedStoreQuery<TEntity, TKey>? _bounded;
    private readonly ICounterpartQueryRepository? _counterpart;
    private readonly IStoreAnalyticsComposer<TEntity>? _analytics;
    private readonly IStoreInstructionExecutor<TEntity>? _instructions;
    private readonly Model.EntityMember? _ttl;

    internal PrimitivePath(SourceBinding binding, IDataStore<TEntity, TKey> store, StoreProfile profile)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _writeGate = profile.SingleWriterProcess ? new SemaphoreSlim(1, 1) : null;
        var caps = CapabilityBinding.Of(store);
        _query = caps.Get<IStoreQuery<TEntity, TKey>>();
        _bulkRead = caps.Get<IBulkRead<TEntity, TKey>>();
        _bulkWrite = caps.Get<IBulkWrite<TEntity, TKey>>();
        _bulkRemove = caps.Get<IBulkRemove<TKey>>();
        _aggregate = caps.Get<IStoreAggregate<TEntity, TKey>>();
        _fastCount = caps.Get<IFastCount<TEntity, TKey>>();
        _fastClear = caps.Get<IFastClear>();
        _nativeExpiry = caps.Get<INativeExpiry<TEntity, TKey>>();
        _partialWrite = caps.Get<IPartialWrite<TEntity, TKey>>();
        _revisioned = caps.Get<IRevisionedWrite<TEntity, TKey>>();
        _atomicBatch = caps.Get<IAtomicBatch<TEntity, TKey>>();
        _indexStore = caps.Get<IIndexStore>();
        _identity = caps.Get<IStoreGeneratedIdentity>();
        _insert = caps.Get<IInsertOnly<TEntity, TKey>>();
        _replace = caps.Get<IConditionalReplace<TEntity, TKey>>();
        _remove = caps.Get<IConditionalRemove<TKey>>();
        _rawQuery = caps.Get<IRawStoreQuery<TEntity, TKey>>();
        _lexical = caps.Get<ILexicalStore<TEntity, TKey>>();
        _bounded = caps.Get<IBoundedStoreQuery<TEntity, TKey>>();
        _counterpart = caps.Get<ICounterpartQueryRepository>();
        _analytics = caps.Get<IStoreAnalyticsComposer<TEntity>>();
        _instructions = caps.Get<IStoreInstructionExecutor<TEntity>>();
        _ttl = binding.Entity.Ttl ?? ResolveIndexTtlMember(binding.Entity);
        _binding.AttachLifecycle(store as IDataTargetLifecycle);

        var name = store.GetType().Name;
        var window = _query?.Window ?? WindowSupport.None;
        var filterExecution = _query is not null
            ? _query.FilterExecution
            : new FilterExecutionProfile(
                profile.MemoryResident ? FilterExecutionKind.InMemory : FilterExecutionKind.Scan,
                SupportsBoundedCandidates: true);

        // A single process can hold several paths to one physical container. Conditional or revisioned writes
        // or a declared single-writer store keep cross-scope mutations intact under concurrency.
        var bound = new DataCapabilities
        {
            Owner = name,
            Primitive = true,
            Persistent = !profile.MemoryResident,
            SingleWriterProcess = profile.SingleWriterProcess,
            Query = true,
            Linq = true,
            RawQuery = _rawQuery is not null,
            FilterSupport = _query is not null ? _query.FilterSupport : FilterSupport.Full,
            FilterExecution = filterExecution,
            // A store without a query engine declines every window: Koan judges the order, the seek and the take over the
            // candidates its scan returns.
            Window = window,
            BoundedPaging = window.Judges(IdentityOrder()),
            BoundedCandidates = true,
            FastCount = _fastCount is not null,
            OptimizedCount = _query is { SupportsOptimizedCount: true },
            Aggregate = _aggregate is not null,
            Lexical = _lexical is not null,
            Projection = _query is { SupportsProjection: true },
            Counterpart = _counterpart is not null,
            Instructions = true,
            BulkRead = _bulkRead is not null,
            MaxReadKeys = _bulkRead?.MaxKeys,
            BulkWrite = _bulkWrite is not null,
            MaxWriteItems = _bulkWrite?.MaxItems,
            ReportsWriteOutcomes = _bulkWrite?.ReportsItemOutcomes ?? false,
            BulkRemove = _bulkRemove is not null,
            MaxRemoveItems = _bulkRemove?.MaxItems,
            ReportsRemoveOutcomes = _bulkRemove?.ReportsItemOutcomes ?? false,
            AtomicBatch = _atomicBatch is not null,
            AtomicCommit = _binding.Factory is IAtomicCommitProvider,
            HeldTransaction = _binding.Factory is IHeldTransactionProvider,
            MutationOutcomes = true,
            FastClear = _fastClear is not null,
            ConditionalReplace = _replace is not null || _revisioned is not null,
            ConditionalDelete = _remove is not null || _revisioned is not null,
            InsertOnly = _insert is not null,
            RevisionedWrite = _revisioned is not null,
            PartialWrite = _partialWrite is not null,
            NativeExpiry = _nativeExpiry is not null,
            IndexStore = _indexStore is not null,
            StoreGeneratedIdentity = _identity is not null && _identity.CanGenerate(typeof(TKey)),
            RowScoped = (_insert is not null && _replace is not null) || _revisioned is not null || profile.SingleWriterProcess,
            ContainerScoped = true,
            DatabaseScoped = true,
            SchemaInvestigation = profile.SchemaInvestigation,
            ColumnsLayout = profile.ColumnsLayout
        };

        Capabilities = new(name, bound, _identity, _counterpart, Analytics: null, _indexStore);
    }

    public StorePathCapabilities<TEntity> Capabilities { get; }

    public IDisposable? Enter(DataOperationContext operation) => null;

    public async Task EnsureReady(DataOperationContext operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _binding.Node.Ready(ct).ConfigureAwait(false);
        await _binding.BindingNode.Ready(ct).ConfigureAwait(false);
        var variant = ResolveVariant(operation);
        await _binding.VariantNode(variant).Ready(ct).ConfigureAwait(false);
    }

    public CounterpartQueryTarget BindCounterpartTarget(DataOperationContext operation)
        => (_counterpart ?? throw new NotSupportedException("The selected connector cannot execute native counterpart predicates."))
            .BindCounterpartTarget(Container(operation));

    public ValueTask<bool> IdentityIsStoreGenerated(DataOperationContext operation, CancellationToken ct)
        => _identity is { } identity
            ? identity.IdentityIsStoreGenerated(Container(operation), ct)
            : ValueTask.FromResult(false);

    public bool TryComposeAnalytics(
        DataOperationContext operation,
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        Filter? scope,
        out AnalyticsSql sql,
        out string? corrective)
    {
        if (_analytics is { } composer)
            return composer.TryCompose(question, parameterValues, scope, Container(operation), out sql, out corrective);
        sql = null!;
        corrective = null;
        return false;
    }

    private RecordKey<TKey> Key(TKey id) => RecordKeys.Issue(id, _profile);

    private Naming.StorageVariant ResolveVariant(DataOperationContext operation)
        => _binding.Variants.Variant(
            _binding.Entity.Policy.IgnoreAmbientPartition ? null : operation.Partition,
            operation.Bound.ContainerParticles);

    private ContainerName Container(DataOperationContext operation)
        => ResolveVariant(operation).Container;

    public async Task<TEntity?> Get(DataOperationContext operation, TKey id, CancellationToken ct)
        => (await Call(operation, DataOperationEffect.Read, () => _store.Read(Key(id), Container(operation), ct)).ConfigureAwait(false))?.Entity;

    public async Task<IReadOnlyList<TEntity?>> GetMany(DataOperationContext operation, IEnumerable<TKey> ids, CancellationToken ct)
    {
        var container = Container(operation);
        if (_bulkRead is { } bulk)
        {
            var results = new List<TEntity?>();
            foreach (var chunk in DataBatching.Chunk(ids.Select(Key), bulk.MaxKeys))
            {
                ct.ThrowIfCancellationRequested();
                var batch = await Call(operation, DataOperationEffect.Read, () => bulk.ReadMany(chunk, container, ct)).ConfigureAwait(false);
                if (batch.Count != chunk.Length)
                    throw new GetManyReceiptRejectedException(typeof(TEntity).FullName ?? typeof(TEntity).Name);
                foreach (var record in batch)
                    results.Add(record?.Entity);
            }
            return results;
        }

        var singleResults = new List<TEntity?>();
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            singleResults.Add((await Call(operation, DataOperationEffect.Read, () => _store.Read(Key(id), container, ct)).ConfigureAwait(false))?.Entity);
        }
        return singleResults;
    }

    public async Task<RepositoryQueryResult<TEntity>> Query(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
    {
        var container = Container(operation);
        if (_query is { } native)
            return await Call(operation, DataOperationEffect.Read, () => native.Query(query, container, ct)).ConfigureAwait(false);

        // No query engine: the store applies the filter over its scan and declines the window, which Koan judges.
        var match = query.Filter is { } filter ? StoredRecordFilter.Compile<TEntity>(filter) : null;
        var eligible = new List<TEntity>();
        await foreach (var record in ScanRecords(operation, new ScanRequest(), container, ct)
                           .WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (match is null || match(record)) eligible.Add(record.Entity);
        }
        QueryFallbackFacts.RecordNoQueryEngine<TEntity>();
        return Candidates(query, eligible);
    }

    public async Task<CountResult> Count(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
    {
        var container = Container(operation);
        if (query.CountStrategy == CountStrategy.Fast && _fastCount is { } fast)
            return await Call(operation, DataOperationEffect.Read, () => fast.CountFast(query.Filter, container, ct)).ConfigureAwait(false);

        if (_query is { } native)
            return await Call(operation, DataOperationEffect.Read, () => native.Count(query, container, ct)).ConfigureAwait(false);

        var match = query.Filter is { } filter ? StoredRecordFilter.Compile<TEntity>(filter) : null;
        long count = 0;
        await foreach (var record in ScanRecords(operation, new ScanRequest(KeysOnly: match is null), container, ct)
                           .WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (match is null || match(record)) count++;
        }
        return CountResult.Exact(count);
    }

    public async Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        DataOperationContext operation, QueryDefinition query, int maxCandidates, CancellationToken ct)
    {
        var container = Container(operation);
        if (_bounded is { } native)
            return await Call(operation, DataOperationEffect.Read, () => native.QueryBoundedCandidates(query, maxCandidates, container, ct)).ConfigureAwait(false);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCandidates);
        var skip = query.EffectiveOffset();
        // Koan's bounded read stands in for the store's, so it applies the window whole: the seek joins the filter.
        var match = (query.HasWindow ? StoreWindow.FilterWithSeek(query) : query.Filter) is { } filter
            ? StoredRecordFilter.Compile<TEntity>(filter)
            : null;
        var eligible = new List<TEntity>();
        var examined = 0;
        await foreach (var record in ScanRecords(operation, new ScanRequest(maxCandidates), Container(operation), ct)
                           .WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (examined == maxCandidates)
                return new([], examined == int.MaxValue ? examined : examined + 1, CandidateLimitExceeded: true) { WindowApplied = query.HasWindow };
            examined++;
            if (match is null || match(record)) eligible.Add(record.Entity);
        }
        return new(Shape(query, eligible, skip, ct), examined, CandidateLimitExceeded: false) { WindowApplied = query.HasWindow };
    }

    public async IAsyncEnumerable<TEntity> Scan(
        DataOperationContext operation,
        QueryDefinition query,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var match = query.Filter is { } filter ? StoredRecordFilter.Compile<TEntity>(filter) : null;
        await foreach (var record in ScanRecords(operation, new ScanRequest(BatchSize: ScanBatchSize), Container(operation), ct)
                           .WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (match is null || match(record)) yield return record.Entity;
        }
    }

    /// <summary>The filtered candidates of a store without a query engine: no window applied, a count when one was asked.</summary>
    private static RepositoryQueryResult<TEntity> Candidates(QueryDefinition query, List<TEntity> eligible)
        => new()
        {
            Items = eligible,
            FilterHandled = query.HasFilter,
            TotalCount = query.CountStrategy is null ? null : eligible.Count,
            CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact
        };

    /// <summary>A bounded candidate read orders and pages the rows it examined, as its caller asked.</summary>
    private static IReadOnlyList<TEntity> Shape(QueryDefinition query, List<TEntity> eligible, int skip, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sorted = query.WithSort(TotalOrder.Of(typeof(TEntity), query.Sort));
        var ordered = InMemorySorter.Apply(eligible, sorted.Sort);
        ct.ThrowIfCancellationRequested();
        return query.HasPagination ? ordered.Skip(skip).Take(query.EffectivePageSize()).ToArray() : ordered;
    }

    private static IReadOnlyList<SortSpec> IdentityOrder()
    {
        var identity = Model.EntityDescriptor.For(typeof(TEntity)).Identity.Property;
        return [new SortSpec(new MemberPath(typeof(TEntity), [identity], identity.PropertyType, traversesCollection: false,
            collectionSegmentIndex: -1), Desc: false)];
    }

    public Task<TResult> Execute<TResult>(DataOperationContext operation, Instruction instruction, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (instruction.Name == DataInstructions.EnsureCreated)
            return EnsureCreatedResult<TResult>(operation, ct);
        if (_instructions is { } native)
            return native.Execute<TResult>(instruction, Container(operation), ct);
        throw Unsupported(instruction.Name);
    }

    private async Task<TResult> EnsureCreatedResult<TResult>(DataOperationContext operation, CancellationToken ct)
    {
        await EnsureReady(operation, ct).ConfigureAwait(false);
        return (TResult)(object)true;
    }

    public Task<object?> Aggregate(
        DataOperationContext operation, QueryDefinition query, ScalarAggregateKind kind, FieldPath field, Type resultType,
        CancellationToken ct)
        => _aggregate is { } native
            ? Call(operation, DataOperationEffect.Read, () => native.Aggregate(query, kind, field, resultType, Container(operation), ct))
            : throw Unsupported("native aggregation");

    public Task<RepositoryQueryResult<TEntity>> QueryRaw(
        DataOperationContext operation, string query, object? parameters, QueryDefinition shaping, CancellationToken ct)
        => _rawQuery is { } native
            ? Call(operation, DataOperationEffect.Read, () => native.QueryRaw(query, parameters, shaping, Container(operation), ct))
            : throw Unsupported("raw queries");

    public Task<CountResult> CountRaw(DataOperationContext operation, string query, object? parameters, CancellationToken ct)
        => _rawQuery is { } native
            ? Call(operation, DataOperationEffect.Read, () => native.CountRaw(query, parameters, Container(operation), ct))
            : throw Unsupported("raw count");

    public Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        DataOperationContext operation, LexicalQuery query, Filter? scope, CancellationToken ct)
        => _lexical is { } native
            ? Call(operation, DataOperationEffect.Read, () => native.Search(query, scope, Container(operation), ct))
            : throw Unsupported("lexical search");

    public Task<long> Rebuild(DataOperationContext operation, CancellationToken ct)
        => _lexical is { } native
            ? Call(operation, DataOperationEffect.Write, () => native.Rebuild(Container(operation), ct))
            : throw Unsupported("lexical rebuild");

    public Task<LexicalIndexStatus> Status(DataOperationContext operation, CancellationToken ct)
        => _lexical is { } native
            ? Call(operation, DataOperationEffect.Read, () => native.Status(Container(operation), ct))
            : throw Unsupported("lexical status");

    private async Task<TResult> Call<TResult>(DataOperationContext operation, DataOperationEffect effect, Func<Task<TResult>> call)
    {
        if (_profile.Failures is not { } map)
            return await call().ConfigureAwait(false);

        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
                                       and not UniqueValueConflictException
                                       and not CrossScopeWriteException
                                       and not AdapterFailureException)
        {
            var context = new DataFailureContext(
                _binding.Factory.Provider,
                _binding.Source,
                operation.Operation,
                effect,
                Dispatched: true,
                CommitBoundaryCrossed: effect == DataOperationEffect.Write);
            if (!DataFailurePolicy.TryClassify(ex, context, map, out var failure, out var meaning, out var nativeCode))
                throw;

            if (failure.DataKind == DataFailureKind.UniqueConflict)
                throw new UniqueValueConflictException(typeof(TEntity).Name, failure);
            if (failure.DataKind == DataFailureKind.CrossScope)
                throw new CrossScopeWriteException(typeof(TEntity).Name);

            var retrySafe = failure.Retry == DataRetryDisposition.BeforeDispatchOnly ||
                (effect == DataOperationEffect.Read && failure.Retry == DataRetryDisposition.RequiresIdempotency);
            throw new AdapterFailureException(
                meaning,
                nativeCode,
                retrySafe,
                failure.Message,
                innerException: ex,
                nodeId: _binding.Node.Id);
        }
    }

    private async Task Call(DataOperationContext operation, DataOperationEffect effect, Func<Task> call)
        => await Call(operation, effect, async () =>
        {
            await call().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);

    private async IAsyncEnumerable<StoredRecord<TEntity>> ScanRecords(
        DataOperationContext operation,
        ScanRequest request,
        ContainerName container,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (_profile.Failures is null)
        {
            await foreach (var record in _store.Scan(request, container, ct).WithCancellation(ct).ConfigureAwait(false))
                yield return record;
            yield break;
        }

        await using var enumerator = _store.Scan(request, container, ct).GetAsyncEnumerator(ct);
        while (await Call(operation, DataOperationEffect.Read, () => enumerator.MoveNextAsync().AsTask()).ConfigureAwait(false))
            yield return enumerator.Current;
    }

    private NotSupportedException Unsupported(string operation)
        => new($"Store '{Capabilities.Name}' does not implement {operation} for '{typeof(TEntity).Name}'.");

    private static Model.EntityMember? ResolveIndexTtlMember(Model.EntityDescriptor entity)
        => entity.Indexes
            .Where(static index => index.Ttl && index.Properties.Count == 1)
            .Select(index => entity.Member(index.Properties[0].Name))
            .SingleOrDefault(static member => member is not null);
}
