using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Mongo.Infrastructure;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Mongo;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Koan.Data.Connector.Mongo.Runtime;

internal sealed class MongoStore<TEntity, TKey>
    : IDataStore<TEntity, TKey>,
      IBulkRead<TEntity, TKey>,
      IBulkWrite<TEntity, TKey>,
      IBulkRemove<TKey>,
      IPartialWrite<TEntity, TKey>,
      INativeExpiry<TEntity, TKey>,
      IIndexStore,
      IFastCount<TEntity, TKey>,
      IStoreQuery<TEntity, TKey>,
      IBoundedStoreQuery<TEntity, TKey>,
      IStoreAggregate<TEntity, TKey>,
      ILexicalStore<TEntity, TKey>,
      ICounterpartQueryRepository,
      IDataTargetLifecycle,
      IStoreInstructionExecutor<TEntity>,
      ICapabilitySource
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const int IdentityBatch = 1000;
    private const string LexicalScoreField = "__koanScore";

    private readonly IServiceProvider _services;
    private readonly IDataStoreBinding _binding;
    private readonly INamingProvider _naming;
    private readonly MongoRoute _route;
    private readonly IMongoClientProvider _clients;
    private readonly MongoBsonDocumentCodec<TEntity, TKey> _codec;
    private readonly MongoBsonSpelling<TEntity, TKey> _spelling;
    private readonly MongoSchema<TEntity, TKey> _schema;
    private readonly bool _provisionConsent;
    private readonly ConcurrentDictionary<string, byte> _lexicalHeld = new(StringComparer.Ordinal);

    public MongoStore(
        IServiceProvider services,
        IDataStoreBinding binding,
        INamingProvider naming,
        MongoRoute route,
        IMongoClientProvider clients,
        MappingPlan? mapping,
        ILogger<MongoSchema<TEntity, TKey>> logger)
    {
        _services = services;
        _binding = binding;
        _naming = naming;
        _route = route;
        _clients = clients;
        _codec = new MongoBsonDocumentCodec<TEntity, TKey>(services, route.Source, mapping);
        _spelling = new MongoBsonSpelling<TEntity, TKey>(_codec);
        _schema = new MongoSchema<TEntity, TKey>(route, clients, _codec, logger);
        _provisionConsent = ParseConsent(route.Plan.Settings);

        if (_codec.MappedContainer is { } container &&
            (container.Namespace.Count > 1 ||
             container.Namespace.Count == 1 &&
             !string.Equals(container.Namespace[0], route.Database, StringComparison.Ordinal)))
        {
            throw new MappingCompilationException(route.Source, typeof(TEntity),
                $"MongoDB mapping container '{container}' must use no namespace or the routed database '{route.Database}'.");
        }

        Capabilities = CapabilityBinding.Build(this, builder =>
        {
            if (!_codec.IsMapped)
            {
                builder.Add<IInsertOnly<TEntity, TKey>>(new InsertOnlyFacet(this));
                builder.Add<IConditionalReplace<TEntity, TKey>>(new ConditionalReplaceFacet(this));
                builder.Add<IConditionalRemove<TKey>>(new ConditionalRemoveFacet(this));
            }
        });
    }

    public CapabilityBinding Capabilities { get; }

    public int? MaxKeys => IdentityBatch;
    int? IBulkWrite<TEntity, TKey>.MaxItems => null;
    bool IBulkWrite<TEntity, TKey>.ReportsItemOutcomes => false;
    int? IBulkRemove<TKey>.MaxItems => null;
    bool IBulkRemove<TKey>.ReportsItemOutcomes => false;

    public FilterSupport FilterSupport => MongoBsonSpelling<TEntity, TKey>.MongoSupport with
    {
        SupportsSameIdIn = SupportsCounterpart
    };

    public FilterExecutionProfile FilterExecution => new(FilterExecutionKind.Native);
    /// <summary>
    /// The orders MongoDB sorts by whole and compares a seek over. BSON comparison puts null and a missing field before every
    /// value ascending and mirrors it descending, so nulls are declared low (owner decision O4).
    /// </summary>
    public WindowSupport Window => _window ??= new WindowSupport(order =>
        _spelling.Orders(order) && Koan.Data.Core.Querying.StoreWindow.Compares(order, FilterSupport, typeof(TEntity)),
        NullPlacement.Low);
    private WindowSupport? _window;
    public bool SupportsOptimizedCount => true;
    public bool SupportsProjection => true;
    public bool IsApproximate => false;
    bool IIndexStore.SupportsUnique => true;
    bool IIndexStore.CanIndex(Type memberType) => true;
    bool IDataTargetLifecycle.ProvisionConsent => _provisionConsent;

    public DataLifecycleSteps? VariantLifecycle(ContainerName container)
    {
        var physical = CollectionName(container);
        return new DataLifecycleSteps(
            Validate: (_, ct) => _schema.Validate(physical, ct),
            Provision: (_, ct) => _schema.Provision(physical, ct),
            Verify: (_, ct) => _schema.Verify(physical, ct));
    }

    public Task EnsureIndexes(
        ContainerName container,
        IReadOnlyList<IndexSpecification> indexes,
        CancellationToken ct = default)
        => _schema.EnsureExplicitIndexes(CollectionName(container), indexes, ct);

    public async Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        var document = await Collection(container).Find(_codec.Identity(key)).Limit(1).FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        return document is null ? null : _codec.Read(document);
    }

    public async Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0) return [];
        var found = new Dictionary<TKey, StoredRecord<TEntity>>(EqualityComparer<TKey>.Default);
        var collection = Collection(container);
        for (var offset = 0; offset < keys.Count; offset += IdentityBatch)
        {
            var filters = keys.Skip(offset).Take(IdentityBatch).Select(_codec.Identity);
            using var cursor = await collection.FindAsync(
                Builders<BsonDocument>.Filter.Or(filters),
                cancellationToken: ct).ConfigureAwait(false);
            while (await cursor.MoveNextAsync(ct).ConfigureAwait(false))
            {
                foreach (var document in cursor.Current)
                {
                    var record = _codec.Read(document);
                    found[record.Entity.Id] = record;
                }
            }
        }

        var result = new StoredRecord<TEntity>?[keys.Count];
        for (var index = 0; index < keys.Count; index++)
        {
            if (found.TryGetValue(keys[index].Identity, out var record))
                result[index] = record;
        }
        return result;
    }

    public async Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        DemandWrite("write MongoDB document");
        if (_codec.Mapping?.Identity.IsGenerated == true)
            throw new NotSupportedException("MongoDB provider-generated mapped Entity identities are not claimed.");

        var collection = Collection(container);
        var filter = Builders<BsonDocument>.Filter.And(_codec.Identity(key), _codec.WriteGuard(record.Managed));
        try
        {
            if (_codec.IsMapped)
            {
                var result = await collection.UpdateOneAsync(
                    filter,
                    _codec.Update(record.Entity),
                    new UpdateOptions { IsUpsert = true },
                    ct).ConfigureAwait(false);
                DemandAcknowledged(result.IsAcknowledged);
            }
            else
            {
                var result = await collection.ReplaceOneAsync(
                    filter,
                    _codec.Write(record),
                    new ReplaceOptions { IsUpsert = true },
                    ct).ConfigureAwait(false);
                DemandAcknowledged(result.IsAcknowledged);
            }
        }
        catch (MongoWriteException error) when (IsDuplicateKey(error.WriteError))
        {
            if (await IsCrossScope(collection, _codec.Identity(key), record.Managed, ct).ConfigureAwait(false))
                throw CrossScope(error);
            throw;
        }
    }

    public Task WriteExpiring(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        ContainerName container,
        CancellationToken ct = default)
        => Write(key, record, container, ct);

    public async Task WriteMany(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(records);
        DemandWrite("bulk write MongoDB documents");
        if (records.Count == 0) return;

        var collection = Collection(container);
        var writes = new WriteModel<BsonDocument>[records.Count];
        for (var i = 0; i < records.Count; i++)
            writes[i] = BuildWriteModel(records[i].Key, records[i].Record);

        try
        {
            var result = await collection.BulkWriteAsync(
                writes,
                new BulkWriteOptions { IsOrdered = true },
                ct).ConfigureAwait(false);
            DemandAcknowledged(result.IsAcknowledged);
        }
        catch (MongoBulkWriteException<BsonDocument> error)
            when (error.WriteErrors.Any(IsDuplicateKey))
        {
            foreach (var failure in error.WriteErrors.Where(IsDuplicateKey))
            {
                if (failure.Index >= 0 && failure.Index < records.Count)
                {
                    var (key, record) = records[failure.Index];
                    if (await IsCrossScope(collection, _codec.Identity(key), record.Managed, ct).ConfigureAwait(false))
                        throw CrossScope(error);
                }
            }
            throw;
        }
    }

    private async Task<bool> InsertCore(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        DemandWrite("insert MongoDB document");
        if (EqualityComparer<TKey>.Default.Equals(key.Identity, default!))
            throw new NotSupportedException("MongoDB insert-only requires a non-default identity. Assign the entity identity before insertion.");
        if (_codec.IsMapped)
        {
            throw new NotSupportedException(
                "MongoDB insert-only requires ordinary managed _id storage. Explicit mappings have not proved native identity uniqueness.");
        }

        var document = _codec.Write(record);
        var identity = document[Infrastructure.Constants.Storage.Identity];
        if (identity.IsBsonNull)
            throw new NotSupportedException("MongoDB insert-only requires an assigned entity identity before persistence.");

        var collection = Collection(container);
        if (!collection.Settings.WriteConcern.IsAcknowledged)
            throw new NotSupportedException("MongoDB insert-only requires acknowledged writes. Configure a nonzero write concern.");

        try
        {
            var result = await collection.UpdateOneAsync(
                _codec.Identity(key),
                new BsonDocumentUpdateDefinition<BsonDocument>(
                    new BsonDocument(Infrastructure.Constants.Storage.SetOnInsert, document)),
                new UpdateOptions { IsUpsert = true },
                ct).ConfigureAwait(false);
            DemandAcknowledged(result.IsAcknowledged);
            if (result.UpsertedId is { } inserted && inserted.Equals(identity) && result.MatchedCount == 0)
                return true;
            if (result.UpsertedId is null && result.MatchedCount == 1 &&
                result.IsModifiedCountAvailable && result.ModifiedCount == 0)
                return false;
            throw new InvalidOperationException("MongoDB insert-only did not return a verified insertion or unchanged identity collision.");
        }
        catch (MongoWriteException error) when (IsDuplicateKey(error.WriteError))
        {
            if (await IsCrossScope(collection, _codec.Identity(key), record.Managed, ct).ConfigureAwait(false))
                throw CrossScope(error);
            throw;
        }
    }

    private async Task<bool> ReplaceCore(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        Filter guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(guard);
        DemandWrite("conditionally replace MongoDB document");
        if (_codec.IsMapped)
            throw new NotSupportedException("MongoDB conditional replacement requires native _id identity. Mapped key uniqueness has not been qualified.");

        var filter = Builders<BsonDocument>.Filter.And(
            _codec.Identity(key),
            _spelling.TranslateSimpleFilter(guard),
            _codec.WriteGuard(record.Managed));
        var collection = Collection(container);
        try
        {
            var result = await collection.ReplaceOneAsync(filter, _codec.Write(record), cancellationToken: ct)
                .ConfigureAwait(false);
            DemandAcknowledged(result.IsAcknowledged);
            return result.MatchedCount == 1;
        }
        catch (MongoWriteException error) when (IsDuplicateKey(error.WriteError))
        {
            if (await IsCrossScope(collection, _codec.Identity(key), record.Managed, ct).ConfigureAwait(false))
                throw CrossScope(error);
            throw;
        }
    }

    public async Task<bool> Patch(
        RecordKey<TKey> key,
        IReadOnlyDictionary<string, object?> members,
        Filter? guard,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(members);
        DemandWrite("patch MongoDB document");
        var filter = guard is null
            ? _codec.Identity(key)
            : Builders<BsonDocument>.Filter.And(_codec.Identity(key), _spelling.TranslateSimpleFilter(guard));

        var collection = Collection(container);
        if (members.Count == 0)
            return await collection.Find(filter).Limit(1).AnyAsync(ct).ConfigureAwait(false);

        var updates = new List<UpdateDefinition<BsonDocument>>(members.Count);
        foreach (var member in members)
        {
            var path = _codec.ResolveMemberPath(member.Key);
            updates.Add(Builders<BsonDocument>.Update.Set(path, _codec.EncodeValue(member.Value)));
        }

        try
        {
            var result = await collection.UpdateOneAsync(
                filter,
                Builders<BsonDocument>.Update.Combine(updates),
                cancellationToken: ct).ConfigureAwait(false);
            DemandAcknowledged(result.IsAcknowledged);
            return result.MatchedCount == 1;
        }
        catch (MongoWriteException error) when (IsDuplicateKey(error.WriteError))
        {
            throw;
        }
    }

    public async Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        DemandWrite("delete MongoDB document");
        var result = await Collection(container).DeleteOneAsync(_codec.Identity(key), ct).ConfigureAwait(false);
        DemandAcknowledged(result.IsAcknowledged);
        return result.DeletedCount == 1;
    }

    public Task<int>? RemoveMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        Filter guard,
        ContainerName container,
        CancellationToken ct)
        => _codec.IsMapped ? null : RemoveManyGuardedCore(keys, guard, container, ct);

    private sealed class InsertOnlyFacet(MongoStore<TEntity, TKey> owner) : IInsertOnly<TEntity, TKey>
    {
        public Task<bool> Insert(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
            => owner.InsertCore(key, record, container, ct);
    }

    private sealed class ConditionalReplaceFacet(MongoStore<TEntity, TKey> owner) : IConditionalReplace<TEntity, TKey>
    {
        public Task<bool> Replace(RecordKey<TKey> key, StoredRecord<TEntity> record, Filter guard, ContainerName container, CancellationToken ct)
            => owner.ReplaceCore(key, record, guard, container, ct);
    }

    private sealed class ConditionalRemoveFacet(MongoStore<TEntity, TKey> owner) : IConditionalRemove<TKey>
    {
        public Task<bool> Remove(RecordKey<TKey> key, Filter guard, ContainerName container, CancellationToken ct)
            => owner.RemoveConditionalCore(key, guard, container, ct);
    }

    private async Task<bool> RemoveConditionalCore(RecordKey<TKey> key, Filter guard, ContainerName container, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(guard);
        DemandWrite("conditionally delete MongoDB document");
        if (_codec.IsMapped)
            throw new NotSupportedException("MongoDB conditional deletion requires native _id identity. Mapped key uniqueness has not been qualified.");

        var filter = Builders<BsonDocument>.Filter.And(
            _codec.Identity(key),
            _spelling.TranslateSimpleFilter(guard));
        var result = await Collection(container).DeleteOneAsync(filter, ct).ConfigureAwait(false);
        DemandAcknowledged(result.IsAcknowledged);
        return result.DeletedCount == 1;
    }

    public async Task<int> RemoveMany(IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(keys);
        DemandWrite("bulk delete MongoDB documents");
        if (keys.Count == 0) return 0;

        var collection = Collection(container);
        long deleted = 0;
        for (var offset = 0; offset < keys.Count; offset += IdentityBatch)
        {
            var filters = keys.Skip(offset).Take(IdentityBatch).Select(_codec.Identity);
            var result = await collection.DeleteManyAsync(
                Builders<BsonDocument>.Filter.Or(filters),
                ct).ConfigureAwait(false);
            DemandAcknowledged(result.IsAcknowledged);
            deleted += result.DeletedCount;
        }
        return checked((int)deleted);
    }

    private async Task<int> RemoveManyGuardedCore(
        IReadOnlyList<RecordKey<TKey>> keys,
        Filter guard,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(guard);
        DemandWrite("conditionally bulk delete MongoDB documents");
        if (_codec.IsMapped)
            throw new NotSupportedException("MongoDB conditional deletion requires native _id identity. Mapped key uniqueness has not been qualified.");
        if (keys.Count == 0) return 0;

        var predicate = _spelling.TranslateSimpleFilter(guard);
        var collection = Collection(container);
        long deleted = 0;
        for (var offset = 0; offset < keys.Count; offset += IdentityBatch)
        {
            var identities = Builders<BsonDocument>.Filter.Or(keys.Skip(offset).Take(IdentityBatch).Select(_codec.Identity));
            var result = await collection.DeleteManyAsync(
                Builders<BsonDocument>.Filter.And(identities, predicate),
                ct).ConfigureAwait(false);
            DemandAcknowledged(result.IsAcknowledged);
            deleted += result.DeletedCount;
        }
        return checked((int)deleted);
    }

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        ScanRequest request,
        ContainerName container,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var options = request.BatchSize is > 0 ? new FindOptions { BatchSize = request.BatchSize } : null;
        using var cursor = await Collection(container)
            .Find(FilterDefinition<BsonDocument>.Empty, options)
            .ToCursorAsync(ct).ConfigureAwait(false);
        while (await cursor.MoveNextAsync(ct).ConfigureAwait(false))
        {
            foreach (var document in cursor.Current)
                yield return _codec.Read(document);
        }
    }

    public async Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        DemandWrite("clear MongoDB collection");
        var result = await Collection(container).DeleteManyAsync(FilterDefinition<BsonDocument>.Empty, ct)
            .ConfigureAwait(false);
        DemandAcknowledged(result.IsAcknowledged);
        return result.DeletedCount;
    }

    public async Task<RepositoryQueryResult<TEntity>> Query(
        QueryDefinition query,
        ContainerName container,
        CancellationToken ct = default)
    {
        var plan = _spelling.Compile(query, ResolveCounterpart);
        if (plan.MatchesNone)
        {
            return new RepositoryQueryResult<TEntity>
            {
                Items = [],
                FilterHandled = true,
                TotalCount = plan.CountExecution != CountExecutionKind.None ? 0L : null,
                CountExecution = plan.CountExecution,
                WindowApplied = plan.WindowApplied,
                ProjectionHandled = plan.Projection is not null
            };
        }

        var collection = Collection(container);
        long? total = null;
        if (plan.CountExecution != CountExecutionKind.None)
            total = await CountNative(collection, plan, ct).ConfigureAwait(false);
        var items = await ReadQuery(collection, plan, ct).ConfigureAwait(false);
        return new RepositoryQueryResult<TEntity>
        {
            Items = items,
            FilterHandled = plan.FilterHandled,
            TotalCount = total,
            CountExecution = plan.CountExecution,
            WindowApplied = plan.WindowApplied,
            ProjectionHandled = plan.Projection is not null
        };
    }

    public async Task<CountResult> Count(
        QueryDefinition query,
        ContainerName container,
        CancellationToken ct = default)
    {
        var counted = query.WithoutPagination().WithCountStrategy(CountStrategy.Exact);
        var plan = _spelling.Compile(counted, ResolveCounterpart);
        if (plan.MatchesNone) return CountResult.Exact(0);
        return CountResult.Exact(await CountNative(Collection(container), plan, ct).ConfigureAwait(false));
    }

    public Task<CountResult> CountFast(
        Filter? filter,
        ContainerName container,
        CancellationToken ct = default)
        => Count(new QueryDefinition { Filter = filter }, container, ct);

    public async Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        QueryDefinition query,
        int maxCandidates,
        ContainerName container,
        CancellationToken ct = default)
    {
        if (maxCandidates <= 0) throw new ArgumentOutOfRangeException(nameof(maxCandidates));
        var plan = _spelling.Compile(
            query.WithoutPagination().WithCountStrategy(null),
            ResolveCounterpart,
            checked(maxCandidates + 1));
        if (query.HasSort && !plan.WindowApplied)
            throw new NotSupportedException("MongoDB cannot provide a stable bounded candidate page for this sort.");
        if (plan.MatchesNone) return new BoundedQueryResult<TEntity>([], 0, false) { WindowApplied = plan.WindowApplied };

        var rows = await ReadQuery(Collection(container), plan, ct).ConfigureAwait(false);
        var exceeded = rows.Count > maxCandidates;
        return new BoundedQueryResult<TEntity>(
            exceeded ? rows.Take(maxCandidates).ToArray() : rows,
            rows.Count,
            exceeded)
        { WindowApplied = plan.WindowApplied };
    }

    public async Task<object?> Aggregate(
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(resultType);

        var op = kind switch
        {
            ScalarAggregateKind.Sum => "$sum",
            ScalarAggregateKind.Average => "$avg",
            ScalarAggregateKind.Min => "$min",
            ScalarAggregateKind.Max => "$max",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported scalar aggregate kind.")
        };

        var plan = _spelling.Compile(query.WithoutPagination().WithCountStrategy(null), ResolveCounterpart);
        if (plan.MatchesNone) return null;

        var resolved = FieldPathResolver.Resolve(typeof(TEntity), field);
        var logicalPath = resolved.CanonicalPath ?? field;
        var bsonField = _codec.Field(logicalPath, resolved, MappingConsumer.Projection);

        var fieldPrefix = plan.Prefix is not null ? MongoBsonSpelling<TEntity, TKey>.Envelope + "." : string.Empty;
        var fieldExpr = BuildAggregateFieldExpression(fieldPrefix, bsonField, logicalPath);

        var stages = plan.Prefix?.ToList() ?? [];
        if (plan.Prefix is null && plan.FilterDocument.ElementCount > 0)
            stages.Add(new BsonDocument("$match", plan.FilterDocument));

        stages.Add(new BsonDocument("$group", new BsonDocument
        {
            ["_id"] = BsonNull.Value,
            ["result"] = new BsonDocument(op, fieldExpr)
        }));

        var doc = await Collection(container)
            .Aggregate<BsonDocument>(PipelineDefinition<BsonDocument, BsonDocument>.Create(stages), cancellationToken: ct)
            .SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (doc is null || !doc.TryGetValue("result", out var raw) || raw.IsBsonNull)
            return null;

        var neutral = MongoValues.ToNeutral(raw);
        return neutral is null ? null : ConvertAggregateScalar(neutral, resultType);
    }

    public async Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        LexicalQuery query,
        Filter? scope,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var spec = RequireLexical();
        var collection = Collection(container);
        await RequireTextIndex(collection, ct).ConfigureAwait(false);

        var matchClauses = new List<BsonDocument>();
        if (scope is not null)
        {
            var scopeDoc = _spelling.TranslateSimpleFilter(scope);
            if (scopeDoc.ElementCount > 0) matchClauses.Add(scopeDoc);
        }

        var stages = new List<BsonDocument>(5);
        if (query.Typing is null)
        {
            matchClauses.Insert(0, new BsonDocument("$text", new BsonDocument("$search", FormatMongoTextSearch(query))));
            stages.Add(new BsonDocument("$match", CombineAnd(matchClauses)));
            stages.Add(new BsonDocument("$addFields", new BsonDocument(LexicalScoreField, new BsonDocument("$meta", "textScore"))));
        }
        else
        {
            var fields = ResolveSearchableFields(spec);
            var (textMatch, scoreExpr) = BuildTypingRegexSearch(query, fields);
            matchClauses.Insert(0, textMatch);
            stages.Add(new BsonDocument("$match", CombineAnd(matchClauses)));
            stages.Add(new BsonDocument("$addFields", new BsonDocument(LexicalScoreField, scoreExpr)));
        }

        stages.Add(new BsonDocument("$sort", BuildLexicalSort()));
        if (query.Offset > 0) stages.Add(new BsonDocument("$skip", query.Offset));
        stages.Add(new BsonDocument("$limit", query.Limit));

        var documents = await collection
            .Aggregate<BsonDocument>(PipelineDefinition<BsonDocument, BsonDocument>.Create(stages), cancellationToken: ct)
            .ToListAsync(ct).ConfigureAwait(false);

        var matches = new List<LexicalMatch<TKey>>(documents.Count);
        foreach (var document in documents)
        {
            var score = document.TryGetValue(LexicalScoreField, out var scoreVal) && scoreVal.IsNumeric
                ? scoreVal.ToDouble()
                : 0.0;
            document.Remove(LexicalScoreField);
            matches.Add(new LexicalMatch<TKey>(_codec.Read(document).Entity.Id, score, Snippet: null));
        }
        return matches;
    }

    public async Task<long> Rebuild(ContainerName container, CancellationToken ct = default)
    {
        _ = RequireLexical();
        DemandWrite("rebuild MongoDB lexical index");
        var collection = Collection(container);
        await RequireTextIndex(collection, ct).ConfigureAwait(false);
        return await collection.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: ct)
            .ConfigureAwait(false);
    }

    public async Task<LexicalIndexStatus> Status(ContainerName container, CancellationToken ct = default)
    {
        var spec = RequireLexical();
        var collection = Collection(container);
        using var cursor = await collection.Indexes.ListAsync(ct).ConfigureAwait(false);
        var indexes = await cursor.ToListAsync(ct).ConfigureAwait(false);
        var exists = indexes.Any(MongoSchema<TEntity, TKey>.IsTextIndex);
        var rows = await collection.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: ct)
            .ConfigureAwait(false);
        var indexed = exists ? rows : 0L;
        return new LexicalIndexStatus(
            Infrastructure.Constants.Provider.Name,
            spec.FieldNames,
            spec.Language,
            exists,
            rows,
            indexed,
            exists && indexed == rows);
    }

    public CounterpartQueryTarget BindCounterpartTarget(ContainerName container)
    {
        if (!SupportsCounterpart)
        {
            throw new NotSupportedException(
                "MongoDB counterpart queries require ordinary managed _id storage with string, Guid, or integral keys. Explicit mappings and other key types are unsupported.");
        }
        return new NativeCounterpartTarget(typeof(TEntity), _route, CollectionName(container));
    }

    public async Task<TResult> Execute<TResult>(
        Instruction instruction,
        ContainerName container,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        return instruction.Name switch
        {
            DataInstructions.EnsureCreated => await Ensure<TResult>(container, ct).ConfigureAwait(false),
            DataInstructions.Clear => Cast<TResult>(checked((int)(await Clear(container, ct).ConfigureAwait(false) ?? 0L))),
            _ => throw new NotSupportedException(
                $"Instruction '{instruction.Name}' is not supported by MongoDB for '{typeof(TEntity).Name}'.")
        };
    }

    private async Task<TResult> Ensure<TResult>(ContainerName container, CancellationToken ct)
    {
        var verdict = await _schema.Provision(CollectionName(container), ct).ConfigureAwait(false);
        if (verdict.State == Koan.Core.Nodes.NodeState.Unavailable)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(verdict.Message)
                    ? $"MongoDB collection '{CollectionName(container)}' could not be provisioned."
                    : verdict.Message);
        }
        return Cast<TResult>(true);
    }

    private bool SupportsCounterpart => !_codec.IsMapped &&
        (typeof(TKey) == typeof(string) || typeof(TKey) == typeof(Guid) ||
         typeof(TKey) == typeof(byte) || typeof(TKey) == typeof(sbyte) ||
         typeof(TKey) == typeof(short) || typeof(TKey) == typeof(ushort) ||
         typeof(TKey) == typeof(int) || typeof(TKey) == typeof(uint) ||
         typeof(TKey) == typeof(long) || typeof(TKey) == typeof(ulong));

    private string ResolveCounterpart(CounterpartQueryTarget target)
    {
        if (!SupportsCounterpart || target is not NativeCounterpartTarget native ||
            native.EntityType != typeof(TEntity) || native.Route != _route)
        {
            throw new NotSupportedException(
                "MongoDB counterpart target must bind the same managed Entity, identity codec, and source/database route.");
        }
        return native.Collection;
    }

    private sealed record NativeCounterpartTarget(Type EntityType, MongoRoute Route, string Collection)
        : CounterpartQueryTarget(EntityType);

    private string CollectionName(ContainerName container)
    {
        if (_codec.MappedContainer is { } mapped)
        {
            if (!string.Equals(container.Value, _binding.BaseContainer.Value, StringComparison.Ordinal))
            {
                throw new MappingCompilationException(_route.Source, typeof(TEntity),
                    "An explicit MongoDB map pins one collection and cannot accept a partition container.");
            }
            return mapped.Name;
        }
        return container.Value;
    }

    private IMongoCollection<BsonDocument> Collection(ContainerName container)
        => _clients.GetDatabase(_route.ConnectionString, _route.Database)
            .GetCollection<BsonDocument>(CollectionName(container));

    private void DemandWrite(string operation)
        => _route.Plan.Demand(DataOperationEffect.Write, operation);

    private WriteModel<BsonDocument> BuildWriteModel(RecordKey<TKey> key, StoredRecord<TEntity> record)
    {
        if (_codec.Mapping?.Identity.IsGenerated == true)
            throw new NotSupportedException("MongoDB provider-generated mapped Entity identities are not claimed.");
        var filter = Builders<BsonDocument>.Filter.And(_codec.Identity(key), _codec.WriteGuard(record.Managed));
        if (_codec.IsMapped)
            return new UpdateOneModel<BsonDocument>(filter, _codec.Update(record.Entity)) { IsUpsert = true };
        return new ReplaceOneModel<BsonDocument>(filter, _codec.Write(record)) { IsUpsert = true };
    }

    private async Task<IReadOnlyList<TEntity>> ReadQuery(
        IMongoCollection<BsonDocument> collection,
        MongoQueryPlan plan,
        CancellationToken ct)
    {
        if (plan.Prefix is not null || plan.Computed is not null)
            return await ReadPipeline(collection, plan, ct).ConfigureAwait(false);

        var find = collection.Find(plan.Filter);
        if (plan.Projection is not null) find = find.Project<BsonDocument>(plan.Projection);
        if (plan.Sort is not null) find = find.Sort(plan.Sort);
        if (plan.Skip != 0) find = find.Skip(plan.Skip);
        if (plan.Limit is { } limit) find = find.Limit(limit);
        var documents = await find.ToListAsync(ct).ConfigureAwait(false);
        return documents.Select(doc => _codec.Read(doc).Entity).ToArray();
    }

    private async Task<IReadOnlyList<TEntity>> ReadPipeline(
        IMongoCollection<BsonDocument> collection,
        MongoQueryPlan plan,
        CancellationToken ct)
    {
        var stages = plan.Prefix?.ToList() ?? [new("$match", plan.FilterDocument)];
        if (plan.Computed is not null) stages.Add(new BsonDocument("$addFields", plan.Computed));
        if (plan.SortDocument is not null) stages.Add(new BsonDocument("$sort", plan.SortDocument));
        if (plan.Skip != 0) stages.Add(new BsonDocument("$skip", plan.Skip));
        if (plan.Limit is { } limit) stages.Add(new BsonDocument("$limit", limit));

        if (plan.Prefix is not null)
        {
            stages.Add(new BsonDocument("$replaceRoot", new BsonDocument("newRoot", "$" + MongoBsonSpelling<TEntity, TKey>.Envelope)));
            if (plan.Projection is not null)
                stages.Add(new BsonDocument("$project", plan.Projection));
        }
        else if (plan.Projection is not null)
        {
            stages.Add(new BsonDocument("$project", plan.Projection));
        }
        else
        {
            var hide = new BsonDocument();
            foreach (var element in plan.Computed!) hide[element.Name] = 0;
            stages.Add(new BsonDocument("$project", hide));
        }

        var documents = await collection
            .Aggregate<BsonDocument>(PipelineDefinition<BsonDocument, BsonDocument>.Create(stages), cancellationToken: ct)
            .ToListAsync(ct).ConfigureAwait(false);
        return documents.Select(doc => _codec.Read(doc).Entity).ToArray();
    }

    private static async Task<long> CountNative(
        IMongoCollection<BsonDocument> collection,
        MongoQueryPlan plan,
        CancellationToken ct)
    {
        if (plan.Prefix is null)
            return await collection.CountDocumentsAsync(plan.Filter, cancellationToken: ct).ConfigureAwait(false);
        var stages = plan.Prefix.ToList();
        stages.Add(new BsonDocument("$count", "count"));
        var result = await collection.Aggregate<BsonDocument>(
            PipelineDefinition<BsonDocument, BsonDocument>.Create(stages), cancellationToken: ct)
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        return result is null ? 0 : result["count"].ToInt64();
    }

    private async Task<bool> IsCrossScope(
        IMongoCollection<BsonDocument> collection,
        FilterDefinition<BsonDocument> identity,
        IReadOnlyDictionary<string, object?>? managed,
        CancellationToken ct)
    {
        var guard = _codec.WriteGuard(managed);
        var render = new RenderArgs<BsonDocument>(collection.DocumentSerializer, BsonSerializer.SerializerRegistry);
        if (guard.Render(render).ElementCount == 0) return false;
        return await collection.Find(Builders<BsonDocument>.Filter.And(identity, Builders<BsonDocument>.Filter.Not(guard)))
            .AnyAsync(ct).ConfigureAwait(false);
    }

    private BsonValue BuildAggregateFieldExpression(string prefix, string canonicalField, FieldPath logicalPath)
    {
        BsonValue current = new BsonString("$" + prefix + canonicalField);
        if (_codec.IsMapped ||
            logicalPath.Segments.Count == 0 ||
            !EntityDescriptor.TryFor(typeof(TEntity), out var shape) ||
            !shape.HasRenamedMembers)
            return current;

        var priorNames = shape.GetPriorNames(logicalPath.Segments[0]);
        if (priorNames.Count == 0)
            return current;

        var suffix = logicalPath.Segments.Skip(1).ToArray();
        for (var i = 0; i < priorNames.Count; i++)
        {
            var priorField = string.Join('.', suffix.Prepend(priorNames[i]).Select(MongoBsonDocumentCodec<TEntity, TKey>.StoredName));
            current = new BsonDocument("$ifNull", new BsonArray
            {
                current,
                new BsonString("$" + prefix + priorField)
            });
        }
        return current;
    }

    private static object? ConvertAggregateScalar(object value, Type targetType)
    {
        var effective = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (effective.IsInstanceOfType(value)) return value;
        if (effective.IsEnum)
        {
            return value is string text
                ? EnumStorageEncoding.Parse(text, effective)
                : Enum.ToObject(effective, Convert.ChangeType(value, Enum.GetUnderlyingType(effective), CultureInfo.InvariantCulture)!);
        }
        if (effective == typeof(Guid) && value is string guid) return Guid.Parse(guid);
        if (effective == typeof(DateOnly) && value is string date) return DateOnly.Parse(date, CultureInfo.InvariantCulture);
        if (effective == typeof(TimeOnly) && value is string time) return TimeOnly.Parse(time, CultureInfo.InvariantCulture);
        if (effective == typeof(DateTimeOffset))
        {
            if (value is DateTime dt)
                return new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt);
            if (value is string offset)
                return DateTimeOffset.Parse(offset, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        }
        if (effective == typeof(TimeSpan))
        {
            if (value is string span) return TimeSpan.Parse(span, CultureInfo.InvariantCulture);
            if (value is IConvertible ticks) return TimeSpan.FromTicks(ticks.ToInt64(CultureInfo.InvariantCulture));
        }
        if (effective == typeof(bool))
        {
            return value switch
            {
                string s when bool.TryParse(s, out var b) => b,
                string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n != 0,
                IConvertible c => c.ToInt64(CultureInfo.InvariantCulture) != 0,
                _ => Convert.ToBoolean(value, CultureInfo.InvariantCulture)
            };
        }
        return Convert.ChangeType(value, effective, CultureInfo.InvariantCulture);
    }

    private static SearchableSpec RequireLexical()
    {
        var spec = EntityDescriptor.For(typeof(TEntity)).Search;
        if (spec is { HasExplicitAttribute: true } && spec.Fields.Count > 0)
            return spec;
        throw new NotSupportedException(
            $"{typeof(TEntity).Name} declares no [Searchable] property. Place [Searchable] on the string properties to search.");
    }

    private async Task RequireTextIndex(IMongoCollection<BsonDocument> collection, CancellationToken ct)
    {
        var name = collection.CollectionNamespace.CollectionName;
        if (_lexicalHeld.ContainsKey(name)) return;
        using var cursor = await collection.Indexes.ListAsync(ct).ConfigureAwait(false);
        var indexes = await cursor.ToListAsync(ct).ConfigureAwait(false);
        if (!indexes.Any(MongoSchema<TEntity, TKey>.IsTextIndex))
        {
            throw new NotSupportedException(
                $"{typeof(TEntity).Name} declares [Searchable] properties, but MongoDB collection '{_route.Database}/{name}' " +
                $"on route '{_route.Source}' does not hold its text index. Allow StorageLifecycle=Managed and ReadWrite access " +
                "so the next use creates it, or create the text index yourself.");
        }
        _lexicalHeld.TryAdd(name, 0);
    }

    private IReadOnlyList<(string Field, double Weight)> ResolveSearchableFields(SearchableSpec spec)
    {
        var resolvedFields = new List<(string, double)>(spec.Fields.Count);
        foreach (var field in spec.Fields)
        {
            var path = FieldPath.Of(field.Property.Name);
            var resolved = FieldPathResolver.Resolve(typeof(TEntity), path);
            resolvedFields.Add((_codec.Field(path, resolved, MappingConsumer.Index), field.Weight));
        }
        return resolvedFields;
    }

    private BsonDocument BuildLexicalSort()
    {
        var sort = new BsonDocument(LexicalScoreField, -1);
        if (!_codec.IsMapped)
        {
            sort[Infrastructure.Constants.Storage.Identity] = 1;
            return sort;
        }
        foreach (var part in _codec.Mapping!.Identity.Parts)
            sort[MongoValues.Path(part.PhysicalPath)] = 1;
        return sort;
    }

    private static BsonDocument CombineAnd(List<BsonDocument> clauses) =>
        clauses.Count == 1 ? clauses[0] : new BsonDocument("$and", new BsonArray(clauses));

    private static (BsonDocument Match, BsonDocument Score) BuildTypingRegexSearch(
        LexicalQuery query,
        IReadOnlyList<(string Field, double Weight)> fields)
    {
        var termClauses = new BsonArray();
        var scoreTerms = new BsonArray();
        foreach (var term in query.Terms)
        {
            var escaped = Regex.Escape(term);
            var pattern = query.IsTyping(term) ? $@"\b{escaped}" : $@"\b{escaped}\b";
            var fieldOr = new BsonArray();
            foreach (var (field, weight) in fields)
            {
                fieldOr.Add(new BsonDocument(field, new BsonDocument("$regex", pattern).Add("$options", "i")));
                var safeString = new BsonDocument("$cond", new BsonArray
                {
                    new BsonDocument("$eq", new BsonArray { new BsonDocument("$type", "$" + field), "string" }),
                    "$" + field,
                    string.Empty
                });
                scoreTerms.Add(new BsonDocument("$cond", new BsonArray
                {
                    new BsonDocument("$regexMatch", new BsonDocument
                    {
                        ["input"] = safeString,
                        ["regex"] = pattern,
                        ["options"] = "i"
                    }),
                    weight,
                    0.0
                }));
            }
            termClauses.Add(fieldOr.Count == 1 ? fieldOr[0] : new BsonDocument("$or", fieldOr));
        }

        var match = termClauses.Count == 1 ? termClauses[0].AsBsonDocument : new BsonDocument("$or", termClauses);
        var score = scoreTerms.Count == 1 ? scoreTerms[0].AsBsonDocument : new BsonDocument("$add", scoreTerms);
        return (match, score);
    }

    private static string FormatMongoTextSearch(LexicalQuery query)
    {
        var text = query.Text;
        var tokens = new List<string>();
        var index = 0;

        while (index < text.Length)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            if (index >= text.Length) break;

            var negated = false;
            if (text[index] == '-' && index + 1 < text.Length &&
                (text[index + 1] == '"' || char.IsLetterOrDigit(text[index + 1])))
            {
                negated = true;
                index++;
            }

            if (text[index] == '"')
            {
                index++;
                var close = text.IndexOf('"', index);
                var end = close < 0 ? text.Length : close;
                var words = ExtractWords(text.AsSpan(index, end - index));
                if (words.Count == 1)
                    tokens.Add((negated ? "-" : string.Empty) + words[0]);
                else if (words.Count > 1)
                    tokens.Add((negated ? "-" : string.Empty) + $"\"{string.Join(' ', words)}\"");
                index = close < 0 ? text.Length : close + 1;
                continue;
            }

            var start = index;
            while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '"') index++;
            var wordsInSegment = ExtractWords(text.AsSpan(start, index - start));
            for (var i = 0; i < wordsInSegment.Count; i++)
                tokens.Add((i == 0 && negated ? "-" : string.Empty) + wordsInSegment[i]);
        }

        return tokens.Count == 0 ? string.Join(' ', query.Terms) : string.Join(' ', tokens);
    }

    private static List<string> ExtractWords(ReadOnlySpan<char> span)
    {
        var words = new List<string>();
        var start = -1;
        for (var i = 0; i <= span.Length; i++)
        {
            var inWord = i < span.Length && char.IsLetterOrDigit(span[i]);
            if (inWord && start < 0) start = i;
            if (inWord || start < 0) continue;
            words.Add(span[start..i].ToString());
            start = -1;
        }
        return words;
    }

    private static bool IsDuplicateKey(WriteError? error) =>
        error is { Category: ServerErrorCategory.DuplicateKey } or { Code: Infrastructure.Constants.Provider.DuplicateKeyError };

    private static CrossScopeWriteException CrossScope(Exception error) => new(typeof(TEntity).Name, error);

    private static void DemandAcknowledged(bool acknowledged)
    {
        if (!acknowledged)
            throw new InvalidOperationException("MongoDB returned an unacknowledged write; no exact outcome is available.");
    }

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings)
        => (settings.TryGetValue("AllowProductionProvisioning", out var a) && bool.TryParse(a, out var aa) && aa)
        || (settings.TryGetValue("AllowProductionDdl", out var b) && bool.TryParse(b, out var ba) && ba);

    private static TResult Cast<TResult>(object? value)
    {
        if (value is TResult typed) return typed;
        if (value is null) return default!;
        return (TResult)Convert.ChangeType(value, typeof(TResult), CultureInfo.InvariantCulture);
    }
}
