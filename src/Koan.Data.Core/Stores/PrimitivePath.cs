using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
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
    private readonly IInsertOnly<TEntity, TKey>? _insert;
    private readonly IConditionalReplace<TEntity, TKey>? _replace;
    private readonly IConditionalRemove<TKey>? _remove;
    private readonly IBulkWrite<TEntity, TKey>? _bulkWrite;
    private readonly IBulkRemove<TKey>? _bulkRemove;

    internal PrimitivePath(SourceBinding binding, IDataStore<TEntity, TKey> store, StoreProfile profile)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _writeGate = profile.SingleWriterProcess ? new SemaphoreSlim(1, 1) : null;
        _insert = store as IInsertOnly<TEntity, TKey>;
        _replace = store as IConditionalReplace<TEntity, TKey>;
        _remove = store as IConditionalRemove<TKey>;
        _bulkWrite = store as IBulkWrite<TEntity, TKey>;
        _bulkRemove = store as IBulkRemove<TKey>;
        _binding.AttachLifecycle(store as IDataTargetLifecycle);

        var name = store.GetType().Name;
        var filterExecution = profile.MemoryResident ? FilterExecutionKind.InMemory : FilterExecutionKind.Scan;
        var capabilities = CapabilitySet.Build(name, caps =>
        {
            caps.Add(DataCaps.Query.Linq)
                .Add(DataCaps.Query.Filter, FilterSupport.Full)
                .Add(DataCaps.Query.FilterExecution, new FilterExecutionProfile(filterExecution, SupportsBoundedCandidates: true))
                .Add(DataCaps.Isolation.ContainerScoped)
                .Add(DataCaps.Isolation.DatabaseScoped)
                .Add(DataCaps.Write.BulkUpsert)
                .Add(DataCaps.Write.BulkDelete);
            if (!profile.MemoryResident) caps.Add(DataCaps.Persistency);
            // A single process can hold several paths to one physical container. A path-local lock cannot
            // qualify atomic guarantees or claim that shared-row writes can keep other owners' rows intact.
            if (_insert is not null && _replace is not null) caps.Add(DataCaps.Isolation.RowScoped);
            if (_replace is not null) caps.Add(DataCaps.Write.ConditionalReplace);
            if (_remove is not null) caps.Add(DataCaps.Write.ConditionalDelete);
            if (_insert is not null) caps.Add(DataCaps.Write.InsertOnly);
        });
        Capabilities = new(name, capabilities,
            Primitive: true, Query: true, BoundedCandidates: true, Instructions: true,
            ConditionalReplace: _replace is not null, ConditionalDelete: _remove is not null, Insert: _insert is not null);
    }

    public StorePathCapabilities<TEntity> Capabilities { get; }

    public IDisposable? Enter(DataOperationContext operation) => null;

    public async Task EnsureReady(DataOperationContext operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _binding.Node.Ready(ct).ConfigureAwait(false);
        await _binding.BindingNode.Ready(ct).ConfigureAwait(false);
        var variant = _binding.Variants.Variant(operation.Partition, operation.Bound.ContainerParticles);
        await _binding.VariantNode(variant).Ready(ct).ConfigureAwait(false);
    }

    private RecordKey<TKey> Key(TKey id) => RecordKeys.Issue(id, _profile);

    private ContainerName Container(DataOperationContext operation)
        => _binding.Variants.Variant(operation.Partition, operation.Bound.ContainerParticles).Container;

    public async Task<TEntity?> Get(DataOperationContext operation, TKey id, CancellationToken ct)
        => (await _store.Read(Key(id), Container(operation), ct).ConfigureAwait(false))?.Entity;

    public async Task<IReadOnlyList<TEntity?>> GetMany(DataOperationContext operation, IEnumerable<TKey> ids, CancellationToken ct)
    {
        var container = Container(operation);
        var results = new List<TEntity?>();
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            results.Add((await _store.Read(Key(id), container, ct).ConfigureAwait(false))?.Entity);
        }
        return results;
    }

    public async Task<RepositoryQueryResult<TEntity>> Query(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
    {
        var skip = query.EffectiveOffset();
        var match = query.Filter is { } filter ? StoredRecordFilter.Compile<TEntity>(filter) : null;
        var eligible = new List<TEntity>();
        await foreach (var record in _store.Scan(new ScanRequest(query.PageSize), Container(operation), ct)
                           .WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (match is null || match(record)) eligible.Add(record.Entity);
        }
        return Shape(query, eligible, skip, ct);
    }

    public async Task<CountResult> Count(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
    {
        var match = query.Filter is { } filter ? StoredRecordFilter.Compile<TEntity>(filter) : null;
        long count = 0;
        await foreach (var record in _store.Scan(new ScanRequest(KeysOnly: match is null), Container(operation), ct)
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
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCandidates);
        var skip = query.EffectiveOffset();
        var match = query.Filter is { } filter ? StoredRecordFilter.Compile<TEntity>(filter) : null;
        var eligible = new List<TEntity>();
        var examined = 0;
        await foreach (var record in _store.Scan(new ScanRequest(maxCandidates), Container(operation), ct)
                           .WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (examined == maxCandidates)
                return new([], examined == int.MaxValue ? examined : examined + 1, CandidateLimitExceeded: true);
            examined++;
            if (match is null || match(record)) eligible.Add(record.Entity);
        }
        return new(Shape(query, eligible, skip, ct).Items, examined, CandidateLimitExceeded: false);
    }

    public async IAsyncEnumerable<TEntity> Scan(
        DataOperationContext operation,
        QueryDefinition query,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var match = query.Filter is { } filter ? StoredRecordFilter.Compile<TEntity>(filter) : null;
        await foreach (var record in _store.Scan(new ScanRequest(BatchSize: ScanBatchSize), Container(operation), ct)
                           .WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (match is null || match(record)) yield return record.Entity;
        }
    }

    private static RepositoryQueryResult<TEntity> Shape(
        QueryDefinition query, List<TEntity> eligible, int skip, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sorted = QueryStreamCoordinator.EnsureTotalOrder<TEntity, TKey>(query);
        var ordered = InMemorySorter.Apply(eligible, sorted.Sort);
        ct.ThrowIfCancellationRequested();
        var page = query.HasPagination ? ordered.Skip(skip).Take(query.EffectivePageSize()).ToArray() : ordered;
        return new RepositoryQueryResult<TEntity>
        {
            Items = page,
            FilterHandled = query.HasFilter,
            SortHandled = query.Sort.ToHashSet(),
            PaginationHandled = query.HasPagination,
            TotalCount = query.CountStrategy is null ? null : eligible.Count,
            CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
            MaterializedAllCandidates = true
        };
    }

    public Task<TResult> Execute<TResult>(DataOperationContext operation, Instruction instruction, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return instruction.Name == DataInstructions.EnsureCreated
            ? EnsureCreatedResult<TResult>(operation, ct)
            : throw Unsupported(instruction.Name);
    }

    private async Task<TResult> EnsureCreatedResult<TResult>(DataOperationContext operation, CancellationToken ct)
    {
        await EnsureReady(operation, ct).ConfigureAwait(false);
        return (TResult)(object)true;
    }

    public Task<object?> Aggregate(
        DataOperationContext operation, QueryDefinition query, ScalarAggregateKind kind, FieldPath field, Type resultType,
        CancellationToken ct) => throw Unsupported("native aggregation");

    public Task<RepositoryQueryResult<TEntity>> QueryRaw(
        DataOperationContext operation, string query, object? parameters, QueryDefinition shaping, CancellationToken ct)
        => throw Unsupported("raw queries");

    public Task<CountResult> CountRaw(DataOperationContext operation, string query, object? parameters, CancellationToken ct)
        => throw Unsupported("raw count");

    public Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        DataOperationContext operation, LexicalQuery query, Filter? scope, CancellationToken ct)
        => throw Unsupported("lexical search");

    public Task<long> Rebuild(DataOperationContext operation, CancellationToken ct) => throw Unsupported("lexical rebuild");

    public Task<LexicalIndexStatus> Status(DataOperationContext operation, CancellationToken ct) => throw Unsupported("lexical status");

    private NotSupportedException Unsupported(string operation)
        => new($"Store '{Capabilities.Name}' does not implement {operation} for '{typeof(TEntity).Name}'.");
}
