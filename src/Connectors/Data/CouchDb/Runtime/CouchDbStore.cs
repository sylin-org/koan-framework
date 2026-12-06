using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Core.Model;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;

namespace Koan.Data.Connector.CouchDb.Runtime;

internal sealed record CouchDbRoute(
    string Source,
    Uri? HttpEndpoint,
    string DatabasePrefix,
    string? UserId,
    string? Password,
    bool IsAuto,
    DataSourcePlan Policy);

internal sealed class CouchDbStore<TEntity, TKey>(
    CouchDbRoute route,
    CouchDbClient client,
    DataScopePlan scope)
    : IDataStore<TEntity, TKey>,
      IBulkRead<TEntity, TKey>,
      IBulkWrite<TEntity, TKey>,
      IBulkRemove<TKey>,
      IInsertOnly<TEntity, TKey>,
      IRevisionedWrite<TEntity, TKey>,
      IStoreQuery<TEntity, TKey>,
      IDataTargetLifecycle,
      IStoreInstructionExecutor<TEntity>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const int MaxBulkConflictRetries = 8;

    private static readonly EntityDescriptor Descriptor = EntityDescriptor.For(typeof(TEntity));
    private static readonly string IdentityMemberName = Descriptor.Identity.Name;
    private static readonly string IdentityJsonName = Descriptor.Identity.JsonName;

    private readonly IReadOnlyList<DataScopeField> _scopeFields = scope.For(Descriptor.RootType).Fields;
    private readonly CouchDbMangoSpelling<TKey> _spelling = new(typeof(TEntity), IdentityMemberName);

    public int? MaxKeys => null;
    public int? MaxItems => null;
    bool IBulkWrite<TEntity, TKey>.ReportsItemOutcomes => true;
    bool IBulkRemove<TKey>.ReportsItemOutcomes => true;
    bool IDataTargetLifecycle.ProvisionConsent => ParseConsent(route.Policy.Settings);

    public FilterSupport FilterSupport => CouchDbMangoSpelling<TKey>.MangoSupport;
    public FilterExecutionProfile FilterExecution => new(FilterExecutionKind.Native);
    public bool SupportsBoundedPaging => false;

    public DataLifecycleSteps? VariantLifecycle(ContainerName container)
    {
        var db = DatabaseName(container);
        return new DataLifecycleSteps(
            Validate: (_, ct) => ValidateTarget(db, ct),
            Provision: (_, ct) => ProvisionTarget(db, ct),
            Verify: (_, ct) => VerifyTarget(db, ct));
    }

    private async ValueTask<DataTargetValidation> ValidateTarget(string db, CancellationToken ct)
    {
        var exists = await client.DatabaseExists(db, ct).ConfigureAwait(false);
        return exists
            ? DataTargetValidation.Present
            : DataTargetValidation.Missing(
                $"CouchDB database '{db}' does not exist.",
                "Allow automatic provisioning or create the target database before accessing CouchDB.");
    }

    private async ValueTask<StepVerdict> ProvisionTarget(string db, CancellationToken ct)
    {
        if (route.Policy.StorageLifecycle == StorageLifecycle.External)
            return await VerifyTarget(db, ct).ConfigureAwait(false);

        await client.EnsureDatabase(db, ct).ConfigureAwait(false);
        return StepVerdict.Fine;
    }

    private async ValueTask<StepVerdict> VerifyTarget(string db, CancellationToken ct)
    {
        var exists = await client.DatabaseExists(db, ct).ConfigureAwait(false);
        return exists
            ? StepVerdict.Fine
            : StepVerdict.CouldNot(
                AdapterReason.MissingDependency,
                $"CouchDB database '{db}' does not exist.",
                "Allow automatic provisioning or create the target database before accessing an external CouchDB source.");
    }

    public async Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        var doc = await client.Get(DatabaseName(container), key.Text, ct).ConfigureAwait(false);
        return doc is null ? null : Decode(doc.Value.Doc);
    }

    public async Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (keys.Count == 0) return [];

        var distinct = new List<string>(keys.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (seen.Add(key.Text))
                distinct.Add(key.Text);
        }

        var rows = await client.AllDocsByKeys(DatabaseName(container), distinct, includeDocs: true, ct)
            .ConfigureAwait(false);
        var byId = new Dictionary<string, StoredRecord<TEntity>>(rows.Count, StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Doc is not null)
                byId[row.Id] = Decode(row.Doc);
        }

        var results = new StoredRecord<TEntity>?[keys.Count];
        for (var i = 0; i < keys.Count; i++)
            results[i] = byId.TryGetValue(keys[i].Text, out var found) ? found : null;
        return results;
    }

    public async Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        DemandWrite("write CouchDB document");
        var db = DatabaseName(container);
        var doc = Encode(key, record);

        for (var attempt = 0; attempt < MaxBulkConflictRetries; attempt++)
        {
            var current = await client.Get(db, key.Text, ct).ConfigureAwait(false);
            var (applied, _) = await client.Put(db, key.Text, doc, current?.Rev, ct)
                .ConfigureAwait(false);
            if (applied) return;
        }

        throw new InvalidOperationException(
            $"CouchDB failed to write document '{key.Text}' in '{db}' after {MaxBulkConflictRetries} revision conflict retries.");
    }

    public async Task<bool> Insert(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        DemandWrite("insert CouchDB document");
        var doc = Encode(key, record);
        var (applied, _) = await client.Put(DatabaseName(container), key.Text, doc, rev: null, ct)
            .ConfigureAwait(false);
        return applied;
    }

    public async Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        DemandWrite("delete CouchDB document");
        var db = DatabaseName(container);
        for (var attempt = 0; attempt < MaxBulkConflictRetries; attempt++)
        {
            var current = await client.Get(db, key.Text, ct).ConfigureAwait(false);
            if (current is null)
                return false;

            if (await client.Delete(db, key.Text, current.Value.Rev, ct).ConfigureAwait(false))
                return true;
        }

        throw new InvalidOperationException(
            $"CouchDB failed to delete document '{key.Text}' in '{db}' after {MaxBulkConflictRetries} revision conflict retries.");
    }

    public async Task<RevisionedRecord<TEntity>?> ReadWithRevision(
        RecordKey<TKey> key,
        ContainerName container,
        CancellationToken ct = default)
    {
        var current = await client.Get(DatabaseName(container), key.Text, ct).ConfigureAwait(false);
        return current is null
            ? null
            : new RevisionedRecord<TEntity>(Decode(current.Value.Doc), current.Value.Rev);
    }

    public async Task<bool> ReplaceIfRevision(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default)
    {
        DemandWrite("conditionally replace CouchDB document");
        if (string.IsNullOrEmpty(expectedRevision)) return false;
        var doc = Encode(key, record);
        var (applied, _) = await client.Put(DatabaseName(container), key.Text, doc, expectedRevision, ct)
            .ConfigureAwait(false);
        return applied;
    }

    public async Task<bool> RemoveIfRevision(
        RecordKey<TKey> key,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default)
    {
        DemandWrite("conditionally delete CouchDB document");
        if (string.IsNullOrEmpty(expectedRevision)) return false;
        return await client.Delete(DatabaseName(container), key.Text, expectedRevision, ct)
            .ConfigureAwait(false);
    }

    public Task WriteMany(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        ContainerName container,
        CancellationToken ct)
        => WriteManyCore(records, guard: null, container, ct);

    public Task? WriteMany(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        Filter guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        return WriteManyCore(records, guard, container, ct);
    }

    private async Task WriteManyCore(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        Filter? guard,
        ContainerName container,
        CancellationToken ct)
    {
        DemandWrite(guard is null ? "bulk write CouchDB documents" : "guarded bulk write CouchDB documents");
        if (records.Count == 0) return;
        var db = DatabaseName(container);
        var matches = guard is null ? null : StoredRecordFilter.Compile<TEntity>(guard, exact: true);

        // Preserve last-writer-wins order when the caller supplies duplicate identities in one batch.
        var byKey = new Dictionary<string, JsonObject>(records.Count, StringComparer.Ordinal);
        var orderedKeys = new List<string>(records.Count);
        foreach (var (key, record) in records)
        {
            if (!byKey.ContainsKey(key.Text))
                orderedKeys.Add(key.Text);
            byKey[key.Text] = Encode(key, record);
        }

        var pending = orderedKeys;
        for (var attempt = 0; attempt < MaxBulkConflictRetries && pending.Count > 0; attempt++)
        {
            var existing = await client.AllDocsByKeys(db, pending, includeDocs: matches is not null, ct)
                .ConfigureAwait(false);
            var revs = new Dictionary<string, string>(existing.Count, StringComparer.Ordinal);
            foreach (var row in existing)
            {
                if (matches is not null && row.Doc is not null && !matches(Decode(row.Doc)))
                    throw new CrossScopeWriteException(typeof(TEntity).Name);
                if (!string.IsNullOrEmpty(row.Rev))
                    revs[row.Id] = row.Rev!;
            }

            var batch = new List<JsonObject>(pending.Count);
            foreach (var id in pending)
            {
                var doc = byKey[id].DeepClone().AsObject();
                doc[Infrastructure.Constants.Storage.Identity] = id;
                if (revs.TryGetValue(id, out var rev))
                    doc[Infrastructure.Constants.Storage.Rev] = rev;
                else
                    doc.Remove(Infrastructure.Constants.Storage.Rev);
                batch.Add(doc);
            }

            var outcomes = await client.BulkDocs(db, batch, ct).ConfigureAwait(false);
            var conflicts = new List<string>();
            foreach (var outcome in outcomes)
            {
                if (outcome.Ok) continue;
                if (string.Equals(outcome.Error, "conflict", StringComparison.OrdinalIgnoreCase))
                {
                    conflicts.Add(outcome.Id);
                    continue;
                }

                throw new InvalidOperationException(
                    $"CouchDB _bulk_docs rejected document '{outcome.Id}' in '{db}': {outcome.Error ?? "unknown error"}.");
            }

            pending = conflicts;
        }

        if (pending.Count > 0)
        {
            throw new InvalidOperationException(
                $"CouchDB bulk write hit {pending.Count} unresolved revision conflict(s) in '{db}' after {MaxBulkConflictRetries} retries.");
        }
    }

    public Task<int> RemoveMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct)
        => RemoveManyCore(keys, guard: null, container, ct);

    public Task<int>? RemoveMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        Filter guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        return RemoveManyCore(keys, guard, container, ct);
    }

    private async Task<int> RemoveManyCore(
        IReadOnlyList<RecordKey<TKey>> keys,
        Filter? guard,
        ContainerName container,
        CancellationToken ct)
    {
        DemandWrite(guard is null ? "bulk delete CouchDB documents" : "guarded bulk delete CouchDB documents");
        if (keys.Count == 0) return 0;

        var db = DatabaseName(container);
        var matches = guard is null ? null : StoredRecordFilter.Compile<TEntity>(guard);
        var pending = DeduplicateKeys(keys);
        var deleted = 0;

        for (var attempt = 0; attempt < MaxBulkConflictRetries && pending.Count > 0; attempt++)
        {
            var existing = await client.AllDocsByKeys(db, pending, includeDocs: matches is not null, ct)
                .ConfigureAwait(false);
            if (existing.Count == 0)
                return deleted;

            var batch = new List<JsonObject>(existing.Count);
            foreach (var row in existing)
            {
                if (string.IsNullOrEmpty(row.Rev)) continue;
                if (matches is not null && (row.Doc is null || !matches(Decode(row.Doc)))) continue;
                batch.Add(new JsonObject
                {
                    [Infrastructure.Constants.Storage.Identity] = row.Id,
                    [Infrastructure.Constants.Storage.Rev] = row.Rev,
                    [Infrastructure.Constants.Storage.Deleted] = true
                });
            }

            if (batch.Count == 0)
                return deleted;

            var outcomes = await client.BulkDocs(db, batch, ct).ConfigureAwait(false);
            var conflicts = new List<string>();
            foreach (var outcome in outcomes)
            {
                if (outcome.Ok)
                {
                    deleted++;
                }
                else if (string.Equals(outcome.Error, "conflict", StringComparison.OrdinalIgnoreCase))
                {
                    conflicts.Add(outcome.Id);
                }
                else if (!string.Equals(outcome.Error, "not_found", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"CouchDB _bulk_docs delete rejected document '{outcome.Id}' in '{db}': {outcome.Error ?? "unknown error"}.");
                }
            }

            pending = conflicts;
        }

        if (pending.Count > 0)
        {
            throw new InvalidOperationException(
                $"CouchDB bulk delete hit {pending.Count} unresolved revision conflict(s) in '{db}' after {MaxBulkConflictRetries} retries.");
        }

        return deleted;
    }

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        ScanRequest request,
        ContainerName container,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var db = DatabaseName(container);
        await foreach (var row in client.ScanAllDocs(db, includeDocs: true, limit: null, ct).ConfigureAwait(false))
        {
            if (row.Doc is not null)
                yield return Decode(row.Doc);
        }
    }

    public async Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        DemandWrite("clear CouchDB database");
        var db = DatabaseName(container);
        if (!await client.DatabaseExists(db, ct).ConfigureAwait(false))
            return 0L;

        long removed = 0;
        var batch = new List<JsonObject>(Infrastructure.Constants.Storage.BulkChunkSize);
        await foreach (var row in client.ScanAllDocs(db, includeDocs: false, limit: null, ct).ConfigureAwait(false))
        {
            if (string.IsNullOrEmpty(row.Rev)) continue;
            batch.Add(new JsonObject
            {
                [Infrastructure.Constants.Storage.Identity] = row.Id,
                [Infrastructure.Constants.Storage.Rev] = row.Rev,
                [Infrastructure.Constants.Storage.Deleted] = true
            });

            if (batch.Count >= Infrastructure.Constants.Storage.BulkChunkSize)
            {
                removed += await FlushDeletes(db, batch, ct).ConfigureAwait(false);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
            removed += await FlushDeletes(db, batch, ct).ConfigureAwait(false);

        return removed;
    }

    public async Task<RepositoryQueryResult<TEntity>> Query(
        QueryDefinition query,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var db = DatabaseName(container);
        var (walked, backslashResidual) = WalkFilter(query.Filter);

        if (walked is { MatchesNone: true })
        {
            return new RepositoryQueryResult<TEntity>
            {
                Items = [],
                FilterHandled = true,
                SortHandled = RepositoryQueryResult<TEntity>.NoSortHandled,
                PaginationHandled = false,
                CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
                TotalCount = query.CountStrategy is null ? null : 0L,
                IsEstimate = false
            };
        }

        var selector = walked?.Node ?? CouchDbMangoSpelling<TKey>.MatchAll();
        var docs = await client.FindAll(db, selector, limit: null, fields: null, ct).ConfigureAwait(false);
        var items = MaterializeEntities(docs);

        if (backslashResidual is not null)
        {
            var localPredicate = InMemoryFilterEvaluator.Compile<TEntity>(backslashResidual);
            items = items.Where(localPredicate).ToList();
        }

        return new RepositoryQueryResult<TEntity>
        {
            Items = items,
            FilterHandled = walked?.Residual is null,
            SortHandled = RepositoryQueryResult<TEntity>.NoSortHandled,
            PaginationHandled = false,
            CountExecution = CountExecutionKind.None,
            IsEstimate = false
        };
    }

    public async Task<CountResult> Count(
        QueryDefinition query,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var db = DatabaseName(container);
        var (walked, backslashResidual) = WalkFilter(query.Filter);

        if (walked is { MatchesNone: true })
            return CountResult.Exact(0);

        var selector = walked?.Node ?? CouchDbMangoSpelling<TKey>.MatchAll();
        var residual = CombineResiduals(walked?.Residual, backslashResidual);
        if (residual is null)
        {
            var idDocs = await client.FindAll(
                db,
                selector,
                limit: null,
                fields: [Infrastructure.Constants.Storage.Identity],
                ct).ConfigureAwait(false);
            long count = 0;
            foreach (var doc in idDocs)
            {
                var id = doc[Infrastructure.Constants.Storage.Identity]?.GetValue<string>();
                if (id is not null && !id.StartsWith("_design/", StringComparison.Ordinal))
                    count++;
            }
            return CountResult.Exact(count);
        }

        var docs = await client.FindAll(db, selector, limit: null, fields: null, ct).ConfigureAwait(false);
        var predicate = InMemoryFilterEvaluator.Compile<TEntity>(residual);
        long matched = 0;
        foreach (var item in MaterializeEntities(docs))
        {
            if (predicate(item))
                matched++;
        }

        return CountResult.Exact(matched);
    }

    public async Task<TResult> Execute<TResult>(Instruction instruction, ContainerName container, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        if (string.Equals(instruction.Name, DataInstructions.Clear, StringComparison.Ordinal))
        {
            var count = await Clear(container, ct).ConfigureAwait(false) ?? 0L;
            return ConvertInstructionResult<TResult>(count);
        }

        throw new NotSupportedException(
            $"CouchDB store does not support instruction '{instruction.Name}'.");
    }

    private (FilterWalkResult<JsonNode>? Walked, Filter? BackslashResidual) WalkFilter(Filter? filter)
    {
        if (filter is null) return (null, null);
        if (!ContainsBackslashSegment(filter))
            return (FilterWalker.Walk(filter, _spelling, typeof(TEntity)), null);

        if (filter is AllOf all)
        {
            var pushable = new List<Filter>();
            var residualBackslash = new List<Filter>();
            foreach (var child in all.Operands)
            {
                if (ContainsBackslashSegment(child))
                    residualBackslash.Add(child);
                else
                    pushable.Add(child);
            }

            if (pushable.Count > 0)
            {
                var walked = FilterWalker.Walk(
                    pushable.Count == 1 ? pushable[0] : Filter.All(pushable.ToArray()),
                    _spelling,
                    typeof(TEntity));
                if (walked.MatchesNone)
                    return (walked, null);

                var combinedBackslash = residualBackslash.Count switch
                {
                    0 => null,
                    1 => residualBackslash[0],
                    _ => Filter.All(residualBackslash.ToArray())
                };
                return (walked, combinedBackslash);
            }
        }

        // CouchDB 3 Mango parse_field cannot address object keys containing a literal backslash; keep them local.
        return (null, filter);
    }

    private static Filter? CombineResiduals(Filter? operatorResidual, Filter? backslashResidual) =>
        (operatorResidual, backslashResidual) switch
        {
            (null, null) => null,
            ({ } r, null) => r,
            (null, { } b) => b,
            ({ } r, { } b) => Filter.All(r, b)
        };

    private static bool ContainsBackslashSegment(Filter filter) => filter switch
    {
        FieldFilter f => HasBackslash(f.Field.Segments),
        AllOf a => a.Operands.Any(ContainsBackslashSegment),
        AnyOf o => o.Operands.Any(ContainsBackslashSegment),
        Not n => ContainsBackslashSegment(n.Operand),
        _ => false
    };

    private static bool HasBackslash(IReadOnlyList<string> segments)
    {
        for (var i = 0; i < segments.Count; i++)
        {
            if (segments[i].Contains('\\', StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private List<TEntity> MaterializeEntities(IReadOnlyList<JsonObject> docs)
    {
        var items = new List<TEntity>(docs.Count);
        foreach (var doc in docs)
        {
            var id = doc[Infrastructure.Constants.Storage.Identity]?.GetValue<string>();
            if (id is not null && id.StartsWith("_design/", StringComparison.Ordinal))
                continue;
            items.Add(Decode(doc).Entity);
        }
        return items;
    }

    private async Task<long> FlushDeletes(string db, List<JsonObject> batch, CancellationToken ct)
    {
        var outcomes = await client.BulkDocs(db, batch, ct).ConfigureAwait(false);
        long count = 0;
        foreach (var outcome in outcomes)
        {
            if (outcome.Ok) count++;
        }
        return count;
    }

    private JsonObject Encode(RecordKey<TKey> key, StoredRecord<TEntity> record)
    {
        var doc = StoredDocumentWriter.WriteObject(record, CouchDbDocumentSerialization.Options);
        doc.Remove(Infrastructure.Constants.Storage.Rev);
        doc[Infrastructure.Constants.Storage.Identity] = key.Text;

        if (typeof(TKey) == typeof(string))
            doc.Remove(IdentityJsonName);

        HoistUnderscoreFields(doc);
        return doc;
    }

    private StoredRecord<TEntity> Decode(JsonObject raw)
    {
        var payload = raw.DeepClone().AsObject();
        var bagEntries = RestoreUnderscoreFields(payload);
        payload.Remove(Infrastructure.Constants.Storage.Rev);

        var idNode = payload[Infrastructure.Constants.Storage.Identity];
        if (!payload.ContainsKey(IdentityJsonName) && idNode is not null)
            payload[IdentityJsonName] = idNode.DeepClone();
        payload.Remove(Infrastructure.Constants.Storage.Identity);

        var record = StoredDocumentWriter.Read<TEntity>(payload, _scopeFields, CouchDbDocumentSerialization.Options);
        if (bagEntries is null) return record;

        Dictionary<string, object?>? merged = null;
        foreach (var (key, node) in bagEntries)
        {
            if (record.Managed is not null && record.Managed.ContainsKey(key))
                continue;
            merged ??= record.Managed is null
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                : new Dictionary<string, object?>(record.Managed, StringComparer.Ordinal);
            merged[key] = UnwrapJsonValue(node);
        }

        return merged is null ? record : new StoredRecord<TEntity>(record.Entity, merged);
    }

    private static void HoistUnderscoreFields(JsonObject doc)
    {
        List<string>? reserved = null;
        foreach (var prop in doc)
        {
            if (!prop.Key.StartsWith('_')) continue;
            if (string.Equals(prop.Key, Infrastructure.Constants.Storage.Identity, StringComparison.Ordinal) ||
                string.Equals(prop.Key, Infrastructure.Constants.Storage.Rev, StringComparison.Ordinal) ||
                string.Equals(prop.Key, Infrastructure.Constants.Storage.Deleted, StringComparison.Ordinal))
            {
                continue;
            }
            (reserved ??= []).Add(prop.Key);
        }

        if (reserved is null) return;

        var bag = doc[Infrastructure.Constants.Storage.KoanBag] as JsonObject ?? new JsonObject();
        foreach (var key in reserved)
        {
            var value = doc[key];
            doc.Remove(key);
            bag[key] = value;
        }
        doc[Infrastructure.Constants.Storage.KoanBag] = bag;
    }

    private static List<KeyValuePair<string, JsonNode?>>? RestoreUnderscoreFields(JsonObject payload)
    {
        if (payload[Infrastructure.Constants.Storage.KoanBag] is not JsonObject bag)
            return null;

        payload.Remove(Infrastructure.Constants.Storage.KoanBag);
        var entries = new List<KeyValuePair<string, JsonNode?>>(bag.Count);
        foreach (var prop in bag.ToArray())
        {
            var cloned = prop.Value?.DeepClone();
            payload[prop.Key] = cloned;
            entries.Add(new KeyValuePair<string, JsonNode?>(prop.Key, prop.Value));
        }
        return entries;
    }

    private static object? UnwrapJsonValue(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue val && val.TryGetValue<System.Text.Json.JsonElement>(out var el))
        {
            return el.ValueKind switch
            {
                System.Text.Json.JsonValueKind.String => el.GetString(),
                System.Text.Json.JsonValueKind.True => true,
                System.Text.Json.JsonValueKind.False => false,
                System.Text.Json.JsonValueKind.Number when el.TryGetInt64(out var l) => l,
                System.Text.Json.JsonValueKind.Number => el.GetDouble(),
                System.Text.Json.JsonValueKind.Null => null,
                _ => el.GetRawText()
            };
        }
        if (node is JsonValue scalar)
        {
            if (scalar.TryGetValue<string>(out var s)) return s;
            if (scalar.TryGetValue<bool>(out var b)) return b;
            if (scalar.TryGetValue<long>(out var l)) return l;
            if (scalar.TryGetValue<double>(out var d)) return d;
        }
        return node.ToJsonString();
    }

    private string DatabaseName(ContainerName container)
        => CouchDbEndpoint.DatabaseFor(container.Value, route.DatabasePrefix);

    private void DemandWrite(string action)
        => route.Policy.Demand(DataOperationEffect.Write, action);

    private static List<string> DeduplicateKeys(IReadOnlyList<RecordKey<TKey>> keys)
    {
        var distinct = new List<string>(keys.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (seen.Add(key.Text))
                distinct.Add(key.Text);
        }
        return distinct;
    }

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings)
        => (settings.TryGetValue("AllowProductionProvisioning", out var a) && bool.TryParse(a, out var aa) && aa)
        || (settings.TryGetValue("AllowProductionDdl", out var b) && bool.TryParse(b, out var ab) && ab);

    private static TResult ConvertInstructionResult<TResult>(long count)
    {
        if (typeof(TResult) == typeof(long)) return (TResult)(object)count;
        if (typeof(TResult) == typeof(int)) return (TResult)(object)(int)count;
        if (typeof(TResult) == typeof(bool)) return (TResult)(object)true;
        if (typeof(TResult) == typeof(object)) return (TResult)(object)count;
        return default!;
    }
}
