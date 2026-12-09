using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbase;
using Couchbase.Core.Exceptions;
using Couchbase.Core.Exceptions.KeyValue;
using Couchbase.KeyValue;
using Couchbase.Query;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Core.Model;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;

namespace Koan.Data.Connector.Couchbase.Runtime;

internal sealed class CouchbaseStore<TEntity, TKey>
    : IDataStore<TEntity, TKey>,
      IBulkRead<TEntity, TKey>,
      IInsertOnly<TEntity, TKey>,
      IRevisionedWrite<TEntity, TKey>,
      INativeExpiry<TEntity, TKey>,
      IFastCount<TEntity, TKey>,
      IStoreQuery<TEntity, TKey>,
      IBoundedStoreQuery<TEntity, TKey>,
      IDataTargetLifecycle,
      IStoreInstructionExecutor<TEntity>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private static readonly EntityDescriptor Descriptor = EntityDescriptor.For(typeof(TEntity));
    private static readonly TimeSpan MinimumCouchbaseTtl = TimeSpan.FromSeconds(1);

    private readonly CouchbaseRoute _route;
    private readonly CouchbaseClusters _resources;
    private readonly CouchbaseSchema _schema;
    private readonly MappingPlan? _mapping;
    private readonly IReadOnlyList<DataScopeField> _scopeFields;
    private readonly TimeProvider _time;
    private readonly bool _provisionConsent;

    internal CouchbaseStore(
        CouchbaseRoute route,
        CouchbaseClusters resources,
        DataScopePlan scope,
        MappingPlan? mapping,
        TimeProvider? time = null)
    {
        _route = route;
        _resources = resources;
        var entityScope = scope.For(Descriptor.RootType);
        _scopeFields = entityScope.Fields;
        _mapping = mapping;
        _time = time ?? TimeProvider.System;
        _provisionConsent = ParseConsent(route.Plan.Settings);

        if (mapping is not null)
        {
            if (mapping.Identity.IsGenerated)
                throw new MappingCompilationException(route.Source, typeof(TEntity),
                    "Couchbase document keys are application-assigned. Remove Generated() or assign the entity key before Save().");
            if (entityScope.HasLogicalFields || ManagedFieldRegistry.ForType(typeof(TEntity)).Count != 0)
                throw new MappingCompilationException(route.Source, typeof(TEntity),
                    "An explicit Couchbase map cannot preserve framework-managed record fields. Use managed storage or a separate source/container axis.");
        }

        _schema = new CouchbaseSchema(route, resources, DeclaredIndexes(mapping));
    }

    public int? MaxKeys => null;
    public FilterSupport FilterSupport => CouchbaseN1qlSpelling.N1qlSupport;
    public FilterExecutionProfile FilterExecution => new(FilterExecutionKind.Native);
    /// <summary>
    /// The orders N1QL spells whole. No null placement is declared: N1QL collates MISSING before NULL, but a seek spelled with
    /// <c>IS NOT VALUED</c> cannot tell them apart, so inside a null block the store orders by (missing-ness, id) while the seek
    /// continues by id alone. Koan judges any order a seek can cross a nullable member in until the adapter spells a nullable
    /// term as <c>IFMISSING(expr, NULL)</c> (register row R93).
    /// </summary>
    public WindowSupport Window => _window ??= new WindowSupport(order =>
        new CouchbaseN1qlSpelling(typeof(TEntity), _mapping).BuildOrder(order).Ordered &&
        StoreWindow.Compares(order, FilterSupport, typeof(TEntity)));
    private WindowSupport? _window;
    public bool SupportsOptimizedCount => true;
    bool IDataTargetLifecycle.ProvisionConsent => _provisionConsent;

    public DataLifecycleSteps? VariantLifecycle(ContainerName container)
    {
        var physical = ResolveContainer(container);
        return new DataLifecycleSteps(
            Validate: (_, ct) => _schema.Validate(physical, ct),
            Provision: (_, ct) => _schema.Provision(physical, ct),
            Verify: (_, ct) => _schema.Verify(physical, ct));
    }

    public async Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        var collection = await Collection(container, ct).ConfigureAwait(false);
        try
        {
            using var result = await collection.GetAsync(DocumentKey(key)).WaitAsync(ct).ConfigureAwait(false);
            return Decode(result.ContentAs<JsonObject>()!);
        }
        catch (DocumentNotFoundException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (keys.Count == 0) return [];
        var collection = await Collection(container, ct).ConfigureAwait(false);
        var results = new StoredRecord<TEntity>?[keys.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, keys.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct },
            async (index, token) =>
            {
                try
                {
                    using var doc = await collection.GetAsync(DocumentKey(keys[index])).WaitAsync(token).ConfigureAwait(false);
                    results[index] = Decode(doc.ContentAs<JsonObject>()!);
                }
                catch (DocumentNotFoundException)
                {
                    results[index] = null;
                }
            }).ConfigureAwait(false);
        return results;
    }

    public Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
        => WriteCore(key, record, container, expiry: null, ct);

    public async Task WriteExpiring(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        ContainerName container,
        CancellationToken ct = default)
    {
        if (record.ExpiresAt is not { } expiresAt)
        {
            await WriteCore(key, record, container, expiry: null, ct).ConfigureAwait(false);
            return;
        }

        var remaining = expiresAt - _time.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
        {
            await Remove(key, container, ct).ConfigureAwait(false);
            return;
        }

        var ttl = remaining < MinimumCouchbaseTtl ? MinimumCouchbaseTtl : remaining;
        await WriteCore(key, record, container, ttl, ct).ConfigureAwait(false);
    }

    private async Task WriteCore(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        ContainerName container,
        TimeSpan? expiry,
        CancellationToken ct)
    {
        DemandWrite("write Couchbase document");
        var docKey = DocumentKey(key);
        var collection = await Collection(container, ct).ConfigureAwait(false);

        if (_mapping is null)
        {
            var options = new UpsertOptions().Durability(_route.Durability);
            if (expiry is { } ttl) options.Expiry(ttl);
            await collection.UpsertAsync(docKey, Encode(record), options).WaitAsync(ct).ConfigureAwait(false);
            return;
        }

        try
        {
            using var existing = await collection.GetAsync(docKey).WaitAsync(ct).ConfigureAwait(false);
            var target = existing.ContentAs<JsonObject>()!;
            ApplyMappedWrite(target, record.Entity);
            var replaceOptions = new ReplaceOptions().Cas(existing.Cas).Durability(_route.Durability);
            if (expiry is { } ttl) replaceOptions.Expiry(ttl);
            await collection.ReplaceAsync(docKey, target, replaceOptions).WaitAsync(ct).ConfigureAwait(false);
        }
        catch (DocumentNotFoundException)
        {
            var insertOptions = new InsertOptions().Durability(_route.Durability);
            if (expiry is { } ttl) insertOptions.Expiry(ttl);
            await collection.InsertAsync(docKey, Encode(record), insertOptions).WaitAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<bool> Insert(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        DemandWrite("insert Couchbase document");
        var docKey = DocumentKey(key);
        var collection = await Collection(container, ct).ConfigureAwait(false);
        var options = new InsertOptions().Durability(_route.Durability);
        if (record.ExpiresAt is { } expiresAt)
        {
            var remaining = expiresAt - _time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
                return !(await collection.ExistsAsync(docKey).WaitAsync(ct).ConfigureAwait(false)).Exists;
            options.Expiry(remaining < MinimumCouchbaseTtl ? MinimumCouchbaseTtl : remaining);
        }

        try
        {
            await collection.InsertAsync(docKey, Encode(record), options).WaitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DocumentExistsException)
        {
            return false;
        }
    }

    public async Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        DemandWrite("delete Couchbase document");
        var collection = await Collection(container, ct).ConfigureAwait(false);
        try
        {
            await collection.RemoveAsync(DocumentKey(key), new RemoveOptions().Durability(_route.Durability))
                .WaitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DocumentNotFoundException)
        {
            return false;
        }
    }

    public async Task<RevisionedRecord<TEntity>?> ReadWithRevision(
        RecordKey<TKey> key,
        ContainerName container,
        CancellationToken ct = default)
    {
        var collection = await Collection(container, ct).ConfigureAwait(false);
        try
        {
            using var current = await collection.GetAsync(DocumentKey(key)).WaitAsync(ct).ConfigureAwait(false);
            return new RevisionedRecord<TEntity>(
                Decode(current.ContentAs<JsonObject>()!),
                current.Cas.ToString(CultureInfo.InvariantCulture));
        }
        catch (DocumentNotFoundException)
        {
            return null;
        }
    }

    public async Task<bool> ReplaceIfRevision(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default)
    {
        DemandWrite("conditionally replace Couchbase document");
        if (!ulong.TryParse(expectedRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var cas) || cas == 0)
            return false;

        var docKey = DocumentKey(key);
        var collection = await Collection(container, ct).ConfigureAwait(false);
        JsonObject payload;
        if (_mapping is null)
        {
            payload = Encode(record);
        }
        else
        {
            try
            {
                using var current = await collection.GetAsync(docKey).WaitAsync(ct).ConfigureAwait(false);
                if (current.Cas != cas) return false;
                payload = current.ContentAs<JsonObject>()!;
                ApplyMappedWrite(payload, record.Entity);
            }
            catch (DocumentNotFoundException)
            {
                return false;
            }
        }

        try
        {
            var options = new ReplaceOptions().Cas(cas).Durability(_route.Durability);
            if (record.ExpiresAt is { } expiresAt)
            {
                var remaining = expiresAt - _time.GetUtcNow();
                if (remaining > TimeSpan.Zero)
                    options.Expiry(remaining < MinimumCouchbaseTtl ? MinimumCouchbaseTtl : remaining);
            }
            await collection.ReplaceAsync(docKey, payload, options).WaitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is CasMismatchException or DocumentNotFoundException)
        {
            return false;
        }
    }

    public async Task<bool> RemoveIfRevision(
        RecordKey<TKey> key,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default)
    {
        DemandWrite("conditionally delete Couchbase document");
        if (!ulong.TryParse(expectedRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var cas) || cas == 0)
            return false;

        var collection = await Collection(container, ct).ConfigureAwait(false);
        try
        {
            await collection.RemoveAsync(DocumentKey(key), new RemoveOptions().Cas(cas).Durability(_route.Durability))
                .WaitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is CasMismatchException or DocumentNotFoundException)
        {
            return false;
        }
    }

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        ScanRequest request,
        ContainerName container,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var physical = ResolveContainer(container);
        var target = await _resources.Target(_route, ct).ConfigureAwait(false);
        await _schema.EnsureQueryReady(physical, ct).ConfigureAwait(false);
        var statement = $"SELECT RAW doc FROM {physical.Qualified(_route.Bucket)} AS doc";
        var options = new QueryOptions().Readonly(true)
            .ScanConsistency(QueryScanConsistency.RequestPlus)
            .Timeout(_route.QueryTimeout);
        var result = await target.Cluster.QueryAsync<JsonObject>(statement, options).ConfigureAwait(false);
        await foreach (var doc in result.Rows.WithCancellation(ct).ConfigureAwait(false))
            yield return Decode(doc);
    }

    public async Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        DemandWrite("clear Couchbase collection");
        var physical = ResolveContainer(container);
        var target = await _resources.Target(_route, ct).ConfigureAwait(false);
        await _schema.EnsureQueryReady(physical, ct).ConfigureAwait(false);

        var scope = await target.Bucket.ScopeAsync(physical.Scope).AsTask().WaitAsync(ct).ConfigureAwait(false);
        var collection = await scope.CollectionAsync(physical.Collection).AsTask().WaitAsync(ct).ConfigureAwait(false);
        var statement = $"SELECT RAW META(doc).id FROM {physical.Qualified(_route.Bucket)} AS doc";
        var options = new QueryOptions().Readonly(true)
            .ScanConsistency(QueryScanConsistency.RequestPlus)
            .Timeout(_route.QueryTimeout);
        var result = await target.Cluster.QueryAsync<string>(statement, options).ConfigureAwait(false);
        var ids = new List<string>();
        await foreach (var id in result.Rows.WithCancellation(ct).ConfigureAwait(false))
            ids.Add(id);

        long removed = 0;
        await Parallel.ForEachAsync(
            ids,
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct },
            async (id, token) =>
            {
                try
                {
                    await collection.RemoveAsync(id, new RemoveOptions().Durability(_route.Durability))
                        .WaitAsync(token).ConfigureAwait(false);
                    Interlocked.Increment(ref removed);
                }
                catch (DocumentNotFoundException) { }
            }).ConfigureAwait(false);

        return removed;
    }

    public Task<RepositoryQueryResult<TEntity>> Query(
        QueryDefinition query,
        ContainerName container,
        CancellationToken ct = default)
        => ExecuteQuery(query, maxCandidates: null, container, ct);

    public async Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        QueryDefinition query,
        int maxCandidates,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCandidates);

        var physical = ResolveContainer(container);
        var target = await _resources.Target(_route, ct).ConfigureAwait(false);
        await _schema.EnsureQueryReady(physical, ct).ConfigureAwait(false);

        // The window is applied whole, as in ExecuteQuery: every term spelled, the seek joined to the filter.
        var spelling = new CouchbaseN1qlSpelling(typeof(TEntity), _mapping);
        var (orderSql, ordered) = spelling.BuildOrder(query.Sort);
        var windowed = query.HasWindow && ordered;
        var walked = WalkFilter(windowed ? StoreWindow.FilterWithSeek(query) : query.Filter, spelling);
        if (walked is { MatchesNone: true })
            return new([], 0, CandidateLimitExceeded: false) { WindowApplied = windowed };

        var fullyPushed = walked?.Residual is null;
        var windowApplied = windowed && fullyPushed;
        var pushLimit = fullyPushed && ordered ? checked(maxCandidates + 1) : (int?)null;

        var docs = await QueryDocs(target, physical, walked?.Node, orderSql, limit: pushLimit, offset: 0, spelling.Parameters, ct)
            .ConfigureAwait(false);
        if (docs.Count > maxCandidates)
            return new([], checked(maxCandidates + 1), CandidateLimitExceeded: true) { WindowApplied = windowApplied };

        var items = docs.Select(d => Decode(d).Entity).ToList();
        return new(items, items.Count, CandidateLimitExceeded: false) { WindowApplied = windowApplied };
    }

    public async Task<CountResult> Count(
        QueryDefinition query,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var physical = ResolveContainer(container);
        var target = await _resources.Target(_route, ct).ConfigureAwait(false);
        await _schema.EnsureQueryReady(physical, ct).ConfigureAwait(false);

        var spelling = new CouchbaseN1qlSpelling(typeof(TEntity), _mapping);
        var walked = WalkFilter(query.Filter, spelling);
        if (walked is { MatchesNone: true })
            return CountResult.Exact(0);

        if (walked?.Residual is null)
        {
            var whereClause = walked?.Node ?? "META(doc).id IS NOT MISSING";
            var statement = $"SELECT RAW COUNT(1) FROM {physical.Qualified(_route.Bucket)} AS doc WHERE {whereClause}";
            var total = await ExecuteScalarCount(target, statement, spelling.Parameters, ct).ConfigureAwait(false);
            return CountResult.Exact(total);
        }

        var docs = await QueryDocs(target, physical, walked.Node, orderSql: null, limit: null, offset: 0, spelling.Parameters, ct)
            .ConfigureAwait(false);
        var predicate = InMemoryFilterEvaluator.Compile<TEntity>(walked.Residual);
        long count = 0;
        foreach (var doc in docs)
        {
            if (predicate(Decode(doc).Entity))
                count++;
        }
        return CountResult.Exact(count);
    }

    public Task<CountResult> CountFast(
        Filter? filter,
        ContainerName container,
        CancellationToken ct = default)
        => Count(new QueryDefinition { Filter = filter }, container, ct);

    public async Task<TResult> Execute<TResult>(
        Instruction instruction,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        if (string.Equals(instruction.Name, DataInstructions.Clear, StringComparison.Ordinal))
        {
            var count = await Clear(container, ct).ConfigureAwait(false) ?? 0L;
            return ConvertInstructionResult<TResult>(count);
        }

        throw new NotSupportedException($"Couchbase store does not support instruction '{instruction.Name}'.");
    }

    private async Task<RepositoryQueryResult<TEntity>> ExecuteQuery(
        QueryDefinition query,
        int? maxCandidates,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var physical = ResolveContainer(container);
        var target = await _resources.Target(_route, ct).ConfigureAwait(false);
        await _schema.EnsureQueryReady(physical, ct).ConfigureAwait(false);

        // The window (order, seek, take) is applied whole: every term spelled, the seek joined to the filter.
        var spelling = new CouchbaseN1qlSpelling(typeof(TEntity), _mapping);
        var (orderSql, ordered) = spelling.BuildOrder(query.Sort);
        var windowed = query.HasWindow && ordered;
        var walked = WalkFilter(windowed ? StoreWindow.FilterWithSeek(query) : query.Filter, spelling);
        if (walked is { MatchesNone: true })
        {
            return new RepositoryQueryResult<TEntity>
            {
                Items = [],
                FilterHandled = true,
                WindowApplied = windowed,
                CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
                TotalCount = query.CountStrategy is null ? null : 0L,
                IsEstimate = false
            };
        }

        var filterHandled = walked?.Residual is null;
        var windowApplied = windowed && filterHandled;
        var canPushPage = windowApplied && query.HasPagination;

        int? limit = maxCandidates;
        var offset = 0;
        if (canPushPage)
        {
            offset = query.EffectiveOffset();
            limit = query.EffectivePageSize();
        }

        var docs = await QueryDocs(target, physical, walked?.Node, orderSql, limit, offset, spelling.Parameters, ct)
            .ConfigureAwait(false);
        var items = docs.Select(d => Decode(d).Entity).ToList();

        long? totalCount = null;
        var countExec = CountExecutionKind.None;
        if (filterHandled && query.CountStrategy is not null)
        {
            if (canPushPage)
            {
                var counting = new CouchbaseN1qlSpelling(typeof(TEntity), _mapping);
                var countWalked = WalkFilter(query.Filter, counting);
                var whereClause = countWalked?.Node ?? "META(doc).id IS NOT MISSING";
                var countStmt = $"SELECT RAW COUNT(1) FROM {physical.Qualified(_route.Bucket)} AS doc WHERE {whereClause}";
                totalCount = await ExecuteScalarCount(target, countStmt, counting.Parameters, ct).ConfigureAwait(false);
            }
            else
            {
                totalCount = items.Count;
            }
            countExec = CountExecutionKind.Exact;
        }

        return new RepositoryQueryResult<TEntity>
        {
            Items = items,
            FilterHandled = filterHandled,
            WindowApplied = windowApplied,
            TotalCount = totalCount,
            CountExecution = countExec,
            IsEstimate = false
        };
    }

    private async Task<List<JsonObject>> QueryDocs(
        CouchbaseTarget target,
        CouchbaseContainer physical,
        string? whereClause,
        string? orderSql,
        int? limit,
        int offset,
        IReadOnlyDictionary<string, object?> parameters,
        CancellationToken ct)
    {
        var statement = $"SELECT RAW doc FROM {physical.Qualified(_route.Bucket)} AS doc";
        if (!string.IsNullOrEmpty(whereClause))
            statement += $" WHERE {whereClause}";
        if (!string.IsNullOrEmpty(orderSql))
            statement += $" ORDER BY {orderSql}";
        if (limit.HasValue)
            statement += $" LIMIT {limit.Value.ToString(CultureInfo.InvariantCulture)}";
        if (offset > 0)
            statement += $" OFFSET {offset.ToString(CultureInfo.InvariantCulture)}";

        var options = new QueryOptions()
            .Readonly(true)
            .ScanConsistency(QueryScanConsistency.RequestPlus)
            .Timeout(_route.QueryTimeout);
        foreach (var param in parameters)
            options.Parameter(param.Key, param.Value!);

        var result = await target.Cluster.QueryAsync<JsonObject>(statement, options).ConfigureAwait(false);
        var docs = new List<JsonObject>();
        await foreach (var doc in result.Rows.WithCancellation(ct).ConfigureAwait(false))
            docs.Add(doc);
        return docs;
    }

    private async Task<long> ExecuteScalarCount(
        CouchbaseTarget target,
        string statement,
        IReadOnlyDictionary<string, object?> parameters,
        CancellationToken ct)
    {
        var options = new QueryOptions()
            .Readonly(true)
            .ScanConsistency(QueryScanConsistency.RequestPlus)
            .Timeout(_route.QueryTimeout);
        foreach (var param in parameters)
            options.Parameter(param.Key, param.Value!);

        var result = await target.Cluster.QueryAsync<long>(statement, options).ConfigureAwait(false);
        await foreach (var value in result.Rows.WithCancellation(ct).ConfigureAwait(false))
            return value;
        return 0L;
    }

    private static string DocumentKey(RecordKey<TKey> key)
    {
        if (key.Identity is string or Guid or IFormattable)
            return key.Text;

        var serialized = JsonSerializer.Serialize(key.Identity);
        if (Encoding.UTF8.GetByteCount(serialized) <= Infrastructure.Constants.MaximumKeyBytes)
            return serialized;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(serialized));
        return "koan:" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task<ICouchbaseCollection> Collection(ContainerName container, CancellationToken ct)
    {
        var physical = ResolveContainer(container);
        var target = await _resources.Target(_route, ct).ConfigureAwait(false);
        var scope = await target.Bucket.ScopeAsync(physical.Scope).AsTask().WaitAsync(ct).ConfigureAwait(false);
        return await scope.CollectionAsync(physical.Collection).AsTask().WaitAsync(ct).ConfigureAwait(false);
    }

    private CouchbaseContainer ResolveContainer(ContainerName container)
    {
        if (_mapping?.Container is { } mapped)
        {
            var mappedScope = mapped.Namespace.Count == 0
                ? CouchbaseAdapterFactory.FormatScope(_route.DefaultScope)
                : mapped.Namespace[0];
            return new CouchbaseContainer(mappedScope, mapped.Name);
        }

        var collection = string.IsNullOrWhiteSpace(_route.FixedCollection)
            ? container.Value
            : _route.FixedCollection;
        return new CouchbaseContainer(
            CouchbaseAdapterFactory.FormatScope(_route.DefaultScope),
            CouchbaseAdapterFactory.FormatCollection(collection));
    }

    private static FilterWalkResult<string>? WalkFilter(Filter? filter, CouchbaseN1qlSpelling spelling)
        => filter is null ? null : FilterWalker.Walk(filter, spelling, typeof(TEntity));

    private JsonObject Encode(StoredRecord<TEntity> record)
    {
        if (_mapping is null)
            return StoredDocumentWriter.WriteObject(record, CouchbaseDocumentSerialization.Options);

        var mapped = new JsonObject();
        foreach (var value in _mapping.Write(record.Entity).Values)
            SetMappedValue(mapped, value.Path, ToJson(value.Value));
        return mapped;
    }

    private void ApplyMappedWrite(JsonObject target, TEntity entity)
    {
        foreach (var value in _mapping!.Write(entity, MappingWriteOperation.Update).Values)
            SetMappedValue(target, value.Path, ToJson(value.Value));
    }

    private StoredRecord<TEntity> Decode(JsonObject document)
    {
        if (_mapping is null)
            return StoredDocumentWriter.Read<TEntity>(document, _scopeFields, CouchbaseDocumentSerialization.Options);

        var values = new List<MappedValue>(_mapping.Bindings.Count);
        foreach (var binding in _mapping.Bindings)
        {
            if (TryGetMappedValue(document, binding.PhysicalPath, out var token))
            {
                values.Add(new MappedValue(
                    binding.Id,
                    binding.PhysicalPath,
                    binding.Shape,
                    CouchbaseNeutralReader.Neutral(token)));
            }
        }
        return new StoredRecord<TEntity>(_mapping.Hydrate<TEntity>(values));
    }

    private void DemandWrite(string description)
    {
        if (_route.Access != DataSourceAccess.ReadWrite)
            throw new InvalidOperationException(
                $"Couchbase source '{_route.Source}' is read-only ({_route.Access}); cannot {description}.");
        _route.Plan.Demand(DataOperationEffect.Write, description);
    }

    private static IReadOnlyList<CouchbaseDeclaredIndex> DeclaredIndexes(MappingPlan? mapping)
    {
        var spelling = new CouchbaseN1qlSpelling(typeof(TEntity), mapping);
        if (mapping is not null)
        {
            return mapping.Indexes
                .Where(static index => !index.Primary && !index.Ttl)
                .Select(index => new CouchbaseDeclaredIndex(
                    index.Name,
                    index.Bindings.Select(static b => CouchbasePath.Quote([b.PhysicalPath.Name, .. b.PhysicalPath.Segments])).ToArray(),
                    index.Unique))
                .ToArray();
        }

        return Descriptor.Indexes
            .Where(static index => !index.IsPrimaryKey && !index.Ttl && !string.IsNullOrWhiteSpace(index.Name))
            .Select(index => new CouchbaseDeclaredIndex(
                index.Name!,
                index.Properties.Select(p => spelling.ResolveIndexTerm(FieldPath.Of(p.Name))).ToArray(),
                index.Unique))
            .ToArray();
    }

    private static void SetMappedValue(JsonObject root, PhysicalPath path, JsonNode? value)
    {
        var current = root;
        if (path.Segments.Count == 0)
        {
            current[path.Name] = value;
            return;
        }
        if (current[path.Name] is not JsonObject first)
        {
            first = new JsonObject();
            current[path.Name] = first;
        }
        current = first;
        for (var i = 0; i < path.Segments.Count - 1; i++)
        {
            var seg = path.Segments[i];
            if (current[seg] is not JsonObject next)
            {
                next = new JsonObject();
                current[seg] = next;
            }
            current = next;
        }
        current[path.Segments[^1]] = value;
    }

    private static bool TryGetMappedValue(JsonObject root, PhysicalPath path, out JsonNode? value)
    {
        if (!root.TryGetPropertyValue(path.Name, out var current))
        {
            value = null;
            return false;
        }
        foreach (var segment in path.Segments)
        {
            if (current is not JsonObject obj || !obj.TryGetPropertyValue(segment, out current))
            {
                value = null;
                return false;
            }
        }
        value = current;
        return true;
    }

    private static JsonNode? ToJson(object? value) => value switch
    {
        null => null,
        JsonNode node => node.DeepClone(),
        DataObject data => new JsonObject(data.Properties.Select(property =>
            KeyValuePair.Create(property.Name, ToJson(property.Value)))),
        DataArray data => new JsonArray(data.Items.Select(ToJson).ToArray()),
        byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
        _ => JsonSerializer.SerializeToNode(ComparableScalarEncoding.EncodeComparand(value), CouchbaseDocumentSerialization.Options)
    };

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings)
        => (settings.TryGetValue("AllowProductionProvisioning", out var a) && bool.TryParse(a, out var aa) && aa)
        || (settings.TryGetValue("AllowProductionDdl", out var b) && bool.TryParse(b, out var ba) && ba);

    private static TResult ConvertInstructionResult<TResult>(long count)
    {
        if (typeof(TResult) == typeof(long)) return (TResult)(object)count;
        if (typeof(TResult) == typeof(int)) return (TResult)(object)checked((int)count);
        if (typeof(TResult) == typeof(bool)) return (TResult)(object)(count > 0);
        throw new NotSupportedException($"Instruction return type '{typeof(TResult).Name}' is not supported.");
    }
}
