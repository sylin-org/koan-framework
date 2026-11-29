using System.Collections.Frozen;
using System.Globalization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Data.Core.Sorting;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Runtime;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DynamoDb;

/// <summary>
/// The Entity repository over one DynamoDB table per entity container. Keyed operations (get, put, delete,
/// batch get/write) are native and consistent; queries and counts are a complete consistent <c>Scan</c>,
/// evaluated, ordered and paged by the adapter with the framework's own evaluators and declared as such
/// (<see cref="FilterExecutionKind.Scan"/>, <c>MaterializedAllCandidates</c>). A write or delete under a managed
/// scope, single or bulk, is a read-check-then-conditional put/delete on the item's fence token, so a foreign row is
/// never taken over; scoped bulk operations therefore go item by item rather than through BatchWriteItem.
/// </summary>
internal sealed class DynamoDbRepository<TEntity, TKey> :
    IDataRepository<TEntity, TKey>,
    IQueryRepository<TEntity, TKey>,
    IConditionalWriteRepository<TEntity, TKey>,
    IInstructionExecutor<TEntity>,
    IDescribesCapabilities,
    IBulkUpsert<TKey>,
    IBulkDelete<TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly IServiceProvider _services;
    private readonly DynamoDbRoute _route;
    private readonly INamingProvider _naming;
    private readonly DynamoDbClientManager _clients;
    private readonly DynamoDbEntityPlan<TEntity, TKey> _entity;
    private readonly DataSourceReadinessCoordinator _readiness;
    private readonly object _tablesGate = new();
    private readonly HashSet<string> _readyTables = new(StringComparer.Ordinal);

    public DynamoDbRepository(
        IServiceProvider services,
        DynamoDbRoute route,
        INamingProvider naming,
        DynamoDbClientManager clients,
        MappingPlan? mapping)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _route = route ?? throw new ArgumentNullException(nameof(route));
        _naming = naming ?? throw new ArgumentNullException(nameof(naming));
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _readiness = services.GetRequiredService<DataSourceReadinessCoordinator>();
        _entity = new DynamoDbEntityPlan<TEntity, TKey>(services);
        _entity.DemandNoMappingPlan(mapping, route.Source);
    }

    private IAmazonDynamoDB Client => _clients.Get(_route);

    private static string? AmbientPartition => EntityContext.Current?.Partition;

    public void Describe(ICapabilities capabilities) => DynamoDbFeatures.Describe(capabilities);

    public Task EnsureReady(CancellationToken ct = default) => ReadyTable(AmbientPartition, ct);

    // ---- keyed reads ----

    public async Task<TEntity?> Get(TKey id, CancellationToken ct = default)
    {
        var table = await ReadyTable(AmbientPartition, ct).ConfigureAwait(false);
        var stored = await GetItem(table, _entity.Identity(id), ct).ConfigureAwait(false);
        return stored is null ? null : _entity.Read(stored, table).Entity;
    }

    public async Task<IReadOnlyList<TEntity?>> GetMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var requested = ids as IReadOnlyList<TKey> ?? ids.ToArray();
        if (requested.Count == 0) return [];
        var table = await ReadyTable(AmbientPartition, ct).ConfigureAwait(false);
        var keys = requested.Select(_entity.Identity).ToArray();
        var found = await DynamoDbBatching.Get(Client, table, keys, ct).ConfigureAwait(false);
        var materialized = new Dictionary<string, TEntity>(StringComparer.Ordinal);
        foreach (var (identity, item) in found)
            materialized[identity] = _entity.Read(item, table).Entity;

        var result = new TEntity?[requested.Count];
        for (var index = 0; index < keys.Length; index++)
            if (materialized.TryGetValue(keys[index], out var entity))
                result[index] = entity;
        return result;
    }

    // ---- writes ----

    public async Task<TEntity> Upsert(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        DemandWrite("upsert");
        var table = await ReadyTable(AmbientPartition, ct).ConfigureAwait(false);
        if (ManagedFieldWriteScope.Current is { Count: > 0 })
        {
            await GuardedPut(table, model, ct).ConfigureAwait(false);
            return model;
        }

        await Client.PutItemAsync(new PutItemRequest { TableName = table, Item = _entity.Item(model) }, ct)
            .ConfigureAwait(false);
        return model;
    }

    public async Task<int> UpsertMany(IEnumerable<TEntity> models, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(models);
        var values = models as IReadOnlyList<TEntity> ?? models.ToArray();
        if (values.Count == 0) return 0;
        DemandWrite("bulk upsert");
        var table = await ReadyTable(AmbientPartition, ct).ConfigureAwait(false);
        await PutMany(table, values, ct).ConfigureAwait(false);
        return values.Count;
    }

    public async Task<bool> Delete(TKey id, CancellationToken ct = default)
    {
        DemandWrite("delete");
        var table = await ReadyTable(AmbientPartition, ct).ConfigureAwait(false);
        var identity = _entity.Identity(id);
        if (ManagedFieldWriteScope.Current is not { Count: > 0 })
        {
            var response = await Client.DeleteItemAsync(new DeleteItemRequest
            {
                TableName = table,
                Key = DynamoDbItems.Key(identity),
                ReturnValues = ReturnValue.ALL_OLD
            }, ct).ConfigureAwait(false);
            return response.Attributes is { Count: > 0 };
        }

        return await GuardedDelete(table, identity, ct).ConfigureAwait(false);
    }

    public async Task<int> DeleteMany(IEnumerable<TKey> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var values = ids as IReadOnlyList<TKey> ?? ids.ToArray();
        if (values.Count == 0) return 0;
        DemandWrite("bulk delete");
        var table = await ReadyTable(AmbientPartition, ct).ConfigureAwait(false);
        var deleted = await DeleteOwned(table, values.Select(_entity.Identity).ToArray(), ct).ConfigureAwait(false);
        return deleted.Count;
    }

    public async Task<int> DeleteAll(CancellationToken ct = default)
    {
        DemandWrite("delete all");
        var table = await ReadyTable(AmbientPartition, ct).ConfigureAwait(false);
        if (ManagedFieldWriteScope.Current is { Count: > 0 })
        {
            var candidates = (await Scan(table, ct).ConfigureAwait(false))
                .Where(static record => ManagedGuardMatches(record.Managed))
                .Select(static record => record.Identity)
                .ToArray();
            return (await DeleteOwned(table, candidates, ct).ConfigureAwait(false)).Count;
        }

        var identities = await ScanIdentities(table, ct).ConfigureAwait(false);
        await DeleteIdentities(table, identities, ct).ConfigureAwait(false);
        return identities.Count;
    }

    public async Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default)
    {
        if (strategy == RemoveStrategy.Fast)
        {
            // Dropping and recreating the table would be faster but structural, and the shape cache would lie
            // until it was re-provisioned; the fast path is the same item delete, with an honest count.
            _route.Policy.Demand(DataOperationEffect.SchemaOrAdmin, "fast remove");
        }

        return await DeleteAll(ct).ConfigureAwait(false);
    }

    public async Task<bool> ConditionalReplaceAsync(TEntity model, Filter guard, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(guard);
        var predicate = InMemoryFilterEvaluator.CompileConditional<TEntity>(guard);
        DemandWrite("conditional replace");
        var table = await ReadyTable(AmbientPartition, ct).ConfigureAwait(false);
        var identity = _entity.Identity(model.Id);

        for (var attempt = 0; ; attempt++)
        {
            var stored = await GetItem(table, identity, ct).ConfigureAwait(false);
            if (stored is null) return false;
            var current = _entity.Read(stored, table);
            if (!predicate(current.Entity) || !ManagedGuardMatches(current.Managed)) return false;
            // The fence makes the replace land only on the state the guard was evaluated against; a moved row
            // is re-read and the guard re-evaluated against what is really stored. A fence lost on every attempt
            // never decided the guard, so it fails like every other write instead of reading as "guard not met".
            if (await TryPut(table, _entity.Item(model), stored, ct).ConfigureAwait(false)) return true;
            if (attempt + 1 >= Constants.Limits.MaximumConditionalAttempts)
                throw ChangedConcurrently(table, identity);
        }
    }

    public IBatchSet<TEntity, TKey> CreateBatch() => new Batch(this);

    // ---- queries ----

    public async Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var table = await ReadyTable(query.Partition ?? AmbientPartition, ct).ConfigureAwait(false);
        var records = await Scan(table, ct).ConfigureAwait(false);
        return Execute(records, query);
    }

    public async Task<CountResult> Count(QueryDefinition query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var table = await ReadyTable(query.Partition ?? AmbientPartition, ct).ConfigureAwait(false);
        var records = await Scan(table, ct).ConfigureAwait(false);
        return CountResult.Exact(query.Filter is null
            ? records.Count
            : records.LongCount(DynamoDbFilter.Compile<TEntity>(query.Filter)));
    }

    public async Task<TResult> ExecuteAsync<TResult>(Instruction instruction, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        switch (instruction.Name)
        {
            case DataInstructions.EnsureCreated:
                await EnsureReady(ct).ConfigureAwait(false);
                return Cast<TResult>(true);
            case DataInstructions.Clear:
                return Cast<TResult>(await DeleteAll(ct).ConfigureAwait(false));
            default:
                throw new NotSupportedException(
                    $"Instruction '{instruction.Name}' is not supported by DynamoDB for '{typeof(TEntity).Name}'.");
        }
    }

    /// <summary>
    /// Filters, orders and pages a complete scan with the framework's own evaluator and sorter. The identity is
    /// the stable base order, so equal sort keys and unsorted pages keep one total order across calls.
    /// </summary>
    private static RepositoryQueryResult<TEntity> Execute(IReadOnlyList<DynamoDbRecord<TEntity>> source, QueryDefinition query)
    {
        IEnumerable<DynamoDbRecord<TEntity>> filtered = query.Filter is null
            ? source
            : source.Where(DynamoDbFilter.Compile<TEntity>(query.Filter));
        var matched = filtered
            .OrderBy(static record => record.Identity, StringComparer.Ordinal)
            .Select(static record => record.Entity)
            .ToArray();
        long? total = query.CountStrategy is null ? null : matched.Length;

        IReadOnlyList<TEntity> ordered = matched;
        IReadOnlySet<SortSpec> sortHandled = RepositoryQueryResult<TEntity>.NoSortHandled;
        if (query.HasSort)
        {
            ordered = InMemorySorter.Apply(matched, query.Sort);
            sortHandled = query.Sort.ToFrozenSet();
        }

        if (query.HasPagination)
            ordered = ordered.Skip(query.EffectiveOffset()).Take(query.EffectivePageSize()).ToArray();

        return new RepositoryQueryResult<TEntity>
        {
            Items = ordered,
            FilterHandled = query.Filter is not null,
            TotalCount = total,
            CountExecution = total is null ? CountExecutionKind.None : CountExecutionKind.Exact,
            SortHandled = sortHandled,
            PaginationHandled = query.HasPagination,
            // DynamoDB performed none of this: the adapter read the whole table and shaped it here.
            MaterializedAllCandidates = true
        };
    }

    // ---- store access ----

    private async Task<Dictionary<string, AttributeValue>?> GetItem(string table, string identity, CancellationToken ct)
    {
        var response = await Client.GetItemAsync(new GetItemRequest
        {
            TableName = table,
            Key = DynamoDbItems.Key(identity),
            ConsistentRead = true
        }, ct).ConfigureAwait(false);
        return response.Item is { Count: > 0 } item ? item : null;
    }

    /// <summary>A complete consistent scan, following <c>LastEvaluatedKey</c> to exhaustion, bounded by <c>MaxScanItems</c>.</summary>
    private async Task<IReadOnlyList<DynamoDbRecord<TEntity>>> Scan(string table, CancellationToken ct)
    {
        var records = new List<DynamoDbRecord<TEntity>>();
        Dictionary<string, AttributeValue>? start = null;
        do
        {
            var response = await Client.ScanAsync(new ScanRequest
            {
                TableName = table,
                ConsistentRead = true,
                ExclusiveStartKey = start
            }, ct).ConfigureAwait(false);
            if (response.Items is { } items)
            {
                foreach (var item in items)
                {
                    if (records.Count >= _route.MaxScanItems) throw ScanBoundExceeded(table);
                    records.Add(_entity.Read(item, table));
                }
            }

            start = response.LastEvaluatedKey is { Count: > 0 } next ? next : null;
        }
        while (start is not null);

        return records;
    }

    private async Task<IReadOnlyList<string>> ScanIdentities(string table, CancellationToken ct)
    {
        var identities = new List<string>();
        Dictionary<string, AttributeValue>? start = null;
        do
        {
            var response = await Client.ScanAsync(new ScanRequest
            {
                TableName = table,
                ConsistentRead = true,
                ExclusiveStartKey = start,
                ProjectionExpression = Constants.Storage.IdentityName,
                ExpressionAttributeNames = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Constants.Storage.IdentityName] = Constants.Storage.Identity
                }
            }, ct).ConfigureAwait(false);
            if (response.Items is { } items)
                foreach (var item in items)
                    identities.Add(DynamoDbItems.IdentityOf(item, table));
            start = response.LastEvaluatedKey is { Count: > 0 } next ? next : null;
        }
        while (start is not null);

        return identities;
    }

    private async Task GuardedPut(string table, TEntity model, CancellationToken ct)
    {
        var identity = _entity.Identity(model.Id);
        for (var attempt = 0; ; attempt++)
        {
            var stored = await GetItem(table, identity, ct).ConfigureAwait(false);
            if (stored is not null) DemandScope(_entity.Read(stored, table), table);
            if (await TryPut(table, _entity.Item(model), stored, ct).ConfigureAwait(false)) return;
            if (attempt + 1 >= Constants.Limits.MaximumConditionalAttempts)
                throw ChangedConcurrently(table, identity);
        }
    }

    /// <summary>A put that lands only on the item state that was read (<see cref="DynamoDbItems.Fence"/>).</summary>
    private async Task<bool> TryPut(
        string table,
        Dictionary<string, AttributeValue> item,
        Dictionary<string, AttributeValue>? stored,
        CancellationToken ct)
    {
        var (expression, names, values) = DynamoDbItems.Fence(stored);
        try
        {
            await Client.PutItemAsync(new PutItemRequest
            {
                TableName = table,
                Item = item,
                ConditionExpression = expression,
                ExpressionAttributeNames = names,
                ExpressionAttributeValues = values
            }, ct).ConfigureAwait(false);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    private async Task<bool> TryDelete(
        string table,
        string identity,
        Dictionary<string, AttributeValue> stored,
        CancellationToken ct)
    {
        var (expression, names, values) = DynamoDbItems.Fence(stored);
        try
        {
            await Client.DeleteItemAsync(new DeleteItemRequest
            {
                TableName = table,
                Key = DynamoDbItems.Key(identity),
                ConditionExpression = expression,
                ExpressionAttributeNames = names,
                ExpressionAttributeValues = values
            }, ct).ConfigureAwait(false);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes one item under a managed scope: read, check the scope, delete on the read fence, re-read on a lost
    /// fence. A row of another scope is invisible to this one: deleting it reports false, exactly like a missing row.
    /// </summary>
    private async Task<bool> GuardedDelete(string table, string identity, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var stored = await GetItem(table, identity, ct).ConfigureAwait(false);
            if (stored is null || !ManagedGuardMatches(_entity.Read(stored, table).Managed)) return false;
            if (await TryDelete(table, identity, stored, ct).ConfigureAwait(false)) return true;
            if (attempt + 1 >= Constants.Limits.MaximumConditionalAttempts)
                throw ChangedConcurrently(table, identity);
        }
    }

    /// <summary>
    /// Off-scope, one BatchWriteItem put per chunk. Under a managed scope BatchWriteItem cannot carry a condition,
    /// so the whole set is checked first (a foreign row rejects the call before anything is written) and each item
    /// is then written by the fenced single-item put, which re-reads and re-checks on a lost fence.
    /// </summary>
    private async Task PutMany(string table, IReadOnlyList<TEntity> models, CancellationToken ct)
    {
        var unique = DynamoDbBatching.LastWins(models, model => _entity.Identity(model.Id));
        if (ManagedFieldWriteScope.Current is { Count: > 0 })
        {
            var identities = unique.Select(model => _entity.Identity(model.Id)).ToArray();
            var stored = await DynamoDbBatching.Get(Client, table, identities, ct).ConfigureAwait(false);
            foreach (var item in stored.Values) DemandScope(_entity.Read(item, table), table);
            foreach (var model in unique) await GuardedPut(table, model, ct).ConfigureAwait(false);
            return;
        }

        var requests = unique
            .Select(model => new WriteRequest { PutRequest = new PutRequest { Item = _entity.Item(model) } })
            .ToArray();
        await DynamoDbBatching.Write(Client, table, requests, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes the requested identities that exist and belong to the scope in effect, and returns the distinct ones
    /// removed. Off-scope it is one BatchGet and one BatchWriteItem delete per chunk. Under a managed scope each
    /// identity goes through the fenced single-item delete, because BatchWriteItem cannot carry a condition and a
    /// row another scope took over between the read and the write would otherwise be removed.
    /// </summary>
    private async Task<IReadOnlyList<string>> DeleteOwned(string table, IReadOnlyList<string> identities, CancellationToken ct)
    {
        if (ManagedFieldWriteScope.Current is not { Count: > 0 })
        {
            var stored = await DynamoDbBatching.Get(Client, table, identities, ct).ConfigureAwait(false);
            var existing = stored.Keys.ToArray();
            await DeleteIdentities(table, existing, ct).ConfigureAwait(false);
            return existing;
        }

        var deleted = new List<string>();
        foreach (var identity in identities.Distinct(StringComparer.Ordinal))
        {
            if (await GuardedDelete(table, identity, ct).ConfigureAwait(false)) deleted.Add(identity);
        }

        return deleted;
    }

    private Task DeleteIdentities(string table, IReadOnlyList<string> identities, CancellationToken ct)
    {
        if (identities.Count == 0) return Task.CompletedTask;
        var requests = identities
            .Select(static identity => new WriteRequest { DeleteRequest = new DeleteRequest { Key = DynamoDbItems.Key(identity) } })
            .ToArray();
        return DynamoDbBatching.Write(Client, table, requests, ct);
    }

    // ---- readiness and naming ----

    private async Task<string> ReadyTable(string? partition, CancellationToken ct)
    {
        var table = TableName(partition);
        lock (_tablesGate)
        {
            if (_readyTables.Contains(table)) return table;
        }

        var target = $"{_route.Connection.Placement}/{table}";
        if (_route.Policy.StorageLifecycle is StorageLifecycle.Managed &&
            _route.Policy.Access is DataSourceAccess.ReadWrite)
        {
            await _readiness.Provision(_route.Policy, target,
                token => DynamoDbTables.Provision(Client, table, token),
                token => DynamoDbTables.Validate(Client, table, token), ct).ConfigureAwait(false);
        }
        else
        {
            await _readiness.ValidateShape(_route.Policy, target,
                token => DynamoDbTables.Validate(Client, table, token), ct).ConfigureAwait(false);
        }

        lock (_tablesGate)
        {
            _readyTables.Add(table);
        }

        return table;
    }

    /// <summary>
    /// One entity container is one table under the route's prefix. The naming provider composes the ambient
    /// partition, so container isolation resolves to a distinct physical table and database isolation to a
    /// distinct prefix (or endpoint).
    /// </summary>
    private string TableName(string? partition) => DynamoDbTableNaming.TableFor(
        _naming.ResolveStorage(typeof(TEntity), partition, _services),
        _route.TablePrefix);

    // ---- policy and scope ----

    private void DemandWrite(string operation) => _route.Policy.Demand(DataOperationEffect.Write, operation);

    private static bool ManagedGuardMatches(IReadOnlyDictionary<string, object?>? stored)
    {
        if (ManagedFieldWriteScope.Current is not { Count: > 0 } guard) return true;
        foreach (var item in guard)
        {
            var value = stored is not null && stored.TryGetValue(item.Key, out var existing) ? existing : null;
            if (!(value is null ? item.Value is null : value.Equals(item.Value))) return false;
        }

        return true;
    }

    private static void DemandScope(DynamoDbRecord<TEntity> stored, string table)
    {
        if (ManagedGuardMatches(stored.Managed)) return;
        throw new InvalidOperationException(
            $"Rejected a cross-scope write to DynamoDB item '{table}/{stored.Identity}': the item belongs to another managed scope.");
    }

    private static InvalidOperationException ChangedConcurrently(string table, string identity) => new(
        $"The write to DynamoDB item '{table}/{identity}' was refused because the item changed concurrently " +
        $"{Constants.Limits.MaximumConditionalAttempts} times. Retry the operation.");

    private InvalidOperationException ScanBoundExceeded(string table) => new(
        $"DynamoDB table '{table}' holds more than MaxScanItems={_route.MaxScanItems} items, and this adapter " +
        "answers queries and counts by scanning the whole table. Use known-key access (Get/GetMany), raise " +
        $"{Constants.Configuration.Section}:MaxScanItems deliberately, or choose a query-oriented provider for this Entity.");

    private static TResult Cast<TResult>(object? value)
    {
        if (value is TResult typed) return typed;
        if (value is null) return default!;
        return (TResult)Convert.ChangeType(value, typeof(TResult), CultureInfo.InvariantCulture);
    }

    private sealed class Batch(DynamoDbRepository<TEntity, TKey> repository) : IBatchSet<TEntity, TKey>
    {
        private readonly List<TEntity> _adds = [];
        private readonly List<TEntity> _updates = [];
        private readonly List<(TKey Id, Action<TEntity> Mutate)> _mutations = [];
        private readonly List<TKey> _deletes = [];

        // BatchWriteItem commits per item: outcomes are complete, atomicity is not claimed.
        public BatchExecutionCapabilities ExecutionCapabilities => BatchExecutionCapabilities.CompleteItemOutcomes;
        public IBatchSet<TEntity, TKey> Add(TEntity entity) { _adds.Add(entity); return this; }
        public IBatchSet<TEntity, TKey> Update(TEntity entity) { _updates.Add(entity); return this; }
        public IBatchSet<TEntity, TKey> Update(TKey id, Action<TEntity> mutate) { _mutations.Add((id, mutate)); return this; }
        public IBatchSet<TEntity, TKey> Delete(TKey id) { _deletes.Add(id); return this; }
        public IBatchSet<TEntity, TKey> Clear() { _adds.Clear(); _updates.Clear(); _mutations.Clear(); _deletes.Clear(); return this; }

        public async Task<BatchResult> Save(BatchOptions? options = null, CancellationToken ct = default)
        {
            repository.DemandWrite("batch save");
            var total = checked(_adds.Count + _updates.Count + _mutations.Count + _deletes.Count);
            if (total == 0) return new BatchResult(0, 0, 0);
            if (options?.MaxItems is { } bound && total > bound)
                throw new InvalidOperationException(
                    $"The DynamoDB batch has {total} operations, exceeding its declared bound of {bound}.");
            if (options?.RequireAtomic == true)
                throw new NotSupportedException(
                    "DynamoDB BatchWriteItem commits per item; this adapter does not claim atomic batch execution.");
            if (!string.IsNullOrWhiteSpace(options?.IdempotencyKey))
                throw new NotSupportedException("DynamoDB Entity batches do not claim idempotency keys.");

            var table = await repository.ReadyTable(AmbientPartition, ct).ConfigureAwait(false);
            var client = repository.Client;
            var entity = repository._entity;

            var mutated = new List<TEntity>(_mutations.Count);
            if (_mutations.Count > 0)
            {
                var keys = _mutations.Select(mutation => entity.Identity(mutation.Id)).ToArray();
                var stored = await DynamoDbBatching.Get(client, table, keys, ct).ConfigureAwait(false);
                for (var index = 0; index < _mutations.Count; index++)
                {
                    if (!stored.TryGetValue(keys[index], out var item))
                        throw new BatchMutationTargetNotFoundException(
                            typeof(TEntity).FullName ?? typeof(TEntity).Name,
                            index);
                    var current = entity.Read(item, table);
                    DemandScope(current, table);
                    _mutations[index].Mutate(current.Entity);
                    mutated.Add(current.Entity);
                }
            }

            var writes = _adds.Concat(_updates).Concat(mutated).ToArray();
            var outcomes = new List<BatchItemResult>(total);
            if (writes.Length > 0)
            {
                await repository.PutMany(table, writes, ct).ConfigureAwait(false);
                for (var index = 0; index < writes.Length; index++)
                    outcomes.Add(new BatchItemResult(
                        index,
                        index < _adds.Count ? BatchOperation.Add : BatchOperation.Update,
                        BatchItemOutcome.Applied));
            }

            var deleted = 0;
            if (_deletes.Count > 0)
            {
                var keys = _deletes.Select(entity.Identity).ToArray();
                var owned = (await repository.DeleteOwned(table, keys, ct).ConfigureAwait(false))
                    .ToHashSet(StringComparer.Ordinal);

                // One Applied per distinct owned key; a repeat of it, a missing key, and another scope's key are Missing.
                var applied = new HashSet<string>(StringComparer.Ordinal);
                for (var index = 0; index < keys.Length; index++)
                {
                    var outcome = owned.Contains(keys[index]) && applied.Add(keys[index])
                        ? BatchItemOutcome.Applied
                        : BatchItemOutcome.Missing;
                    if (outcome == BatchItemOutcome.Applied) deleted++;
                    outcomes.Add(new BatchItemResult(writes.Length + index, BatchOperation.Delete, outcome));
                }
            }

            return new BatchResult(_adds.Count, writes.Length - _adds.Count, deleted)
            {
                Atomicity = BatchAtomicity.NotGuaranteed,
                Items = outcomes,
                HasCompleteItemOutcomes = true
            };
        }
    }
}
