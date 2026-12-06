using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Connector.Mongo.Infrastructure;
using Koan.Mongo;
using MongoDB.Bson;
using MongoDB.Driver;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.Mongo.Runtime;

internal sealed class MongoSchema<TEntity, TKey>(
    MongoRoute route,
    IMongoClientProvider clients,
    MongoEntityPlan<TEntity, TKey> entity,
    ILogger<MongoSchema<TEntity, TKey>> logger)
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly object _gate = new();
    // The repository fixes source/database/entity; the remaining physical identity is the collection.
    // Successful initialization retains resolved names. Normal operations perform no further index I/O.
    // The memo holds the most recently used collections up to a bound and forgets the least recently used one when a
    // new collection is admitted: ensuring a collection is idempotent, so a forgotten one costs a re-ensure on its next
    // use, never a failure, and a partition or tenant container past the bound keeps working.
    private readonly Dictionary<string, LinkedListNode<(string Collection, Lazy<Task<string[]>> Entry)>> _entries =
        new(StringComparer.Ordinal);
    private readonly LinkedList<(string Collection, Lazy<Task<string[]>> Entry)> _recency = new();

    public Task Ensure(string collection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Lazy<Task<string[]>> entry;
        lock (_gate)
        {
            if (_entries.TryGetValue(collection, out var held))
            {
                if (!ReferenceEquals(_recency.First, held))
                {
                    _recency.Remove(held);
                    _recency.AddFirst(held);
                }
                entry = held.Value.Entry;
            }
            else
            {
                if (_entries.Count >= Constants.Provider.RememberedCollectionsPerRepository && _recency.Last is { } oldest)
                {
                    _recency.RemoveLast();
                    _entries.Remove(oldest.Value.Collection);
                }
                entry = new Lazy<Task<string[]>>(() => EnsureCore(collection, ct), LazyThreadSafetyMode.ExecutionAndPublication);
                _entries.Add(collection, _recency.AddFirst((collection, entry)));
            }
        }
        return Observe(collection, entry);
    }

    private async Task Observe(string collection, Lazy<Task<string[]>> entry)
    {
        try { await entry.Value.ConfigureAwait(false); }
        catch
        {
            lock (_gate)
                if (_entries.TryGetValue(collection, out var current) && ReferenceEquals(current.Value.Entry, entry))
                {
                    _recency.Remove(current);
                    _entries.Remove(collection);
                }
            throw;
        }
    }

    private async Task<string[]> EnsureCore(string collection, CancellationToken ct)
    {
        var database = clients.GetDatabase(route.ConnectionString, route.Database);
        var metadata = await Describe(database, collection, ct).ConfigureAwait(false);
        if (metadata is null && route.StorageLifecycle == StorageLifecycle.External)
            throw new InvalidOperationException(
                $"External MongoDB collection '{route.Database}/{collection}' does not exist. " +
                "Create it outside Koan or select StorageLifecycle=Managed.");
        // ReadOnly forbids storage-lifecycle mutation (DataSourcePlan: SchemaOrAdmin), so a read-only source never
        // creates a collection or an index, even on first use and even when the credentials would allow it (NK-030).
        if (metadata is null && route.Access == DataSourceAccess.ReadOnly)
            throw new InvalidOperationException(
                $"MongoDB collection '{route.Database}/{collection}' does not exist, and source '{route.Source}' is " +
                "ReadOnly, so Koan will not create it. Create it outside Koan, or provision through a ReadWrite source.");
        if (metadata is null) await database.CreateCollectionAsync(collection, cancellationToken: ct).ConfigureAwait(false);
        if (route.StorageLifecycle == StorageLifecycle.External || route.Access == DataSourceAccess.ReadOnly) return [];
        var collation = metadata?.GetValue(Constants.Index.Options, new BsonDocument()).AsBsonDocument
            .GetValue(Constants.Index.Collation, BsonNull.Value) ?? BsonNull.Value;
        return await EnsureIndexes(database.GetCollection<BsonDocument>(collection), collation, ct).ConfigureAwait(false);
    }

    private async Task<string[]> EnsureIndexes(IMongoCollection<BsonDocument> collection, BsonValue collation, CancellationToken ct)
    {
        // Each declared index, with the keys an older Koan created it under when those differ (DATA-0145), and for a
        // tenant-scoped unique index the global keys an older Koan created it under (DATA-0150).
        var indexes = new List<(CreateIndexModel<BsonDocument> Model, IndexKeysDefinition<BsonDocument>? Legacy,
            IndexKeysDefinition<BsonDocument>[] Global)>();
        if (entity.Mapping is { } mapping)
        {
            foreach (var index in mapping.Indexes.Where(static index => !index.Primary))
            {
                var keys = index.Bindings.Select(binding =>
                    Builders<BsonDocument>.IndexKeys.Ascending(MongoValues.Path(binding.PhysicalPath)));
                indexes.Add((new CreateIndexModel<BsonDocument>(
                    Builders<BsonDocument>.IndexKeys.Combine(keys),
                    new CreateIndexOptions
                    {
                        Name = index.Name,
                        Unique = index.Unique,
                        ExpireAfter = index.Ttl ? TimeSpan.Zero : null
                    }), null, []));
            }
        }
        else
        {
            foreach (var index in Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).Indexes.Where(static index => !index.IsPrimaryKey))
            {
                var stored = new List<string>();
                var legacy = new List<string>();
                foreach (var property in index.Properties)
                {
                    var path = FieldPath.Of(property.Name);
                    var resolved = FieldPathResolver.Resolve(typeof(TEntity), path);
                    var field = entity.Field(path, resolved, MappingConsumer.Index);
                    stored.Add(field);
                    legacy.Add(resolved.IsManaged ? field : entity.LegacyIndexField(path) ?? field);
                }
                // DATA-0150: a unique index on a row-scoped entity is unique per tenant, so it leads with the managed
                // fields. Its name differs from the global index an older Koan built, which therefore stays in place.
                if (index.Unique && entity.ScopeFields.Count != 0)
                {
                    IndexKeysDefinition<BsonDocument>[] global = legacy.SequenceEqual(stored)
                        ? [Keys(stored)]
                        : [Keys(stored), Keys(legacy)];
                    indexes.Add((new CreateIndexModel<BsonDocument>(
                        Keys(entity.ScopeFields.Concat(stored)),
                        new CreateIndexOptions
                        {
                            Name = index.Name is null ? null : $"{index.Name}_{string.Join('_', entity.ScopeFields)}",
                            Unique = true,
                            ExpireAfter = index.Ttl ? TimeSpan.Zero : null
                        }), null, global));
                    continue;
                }
                indexes.Add((new CreateIndexModel<BsonDocument>(
                    Keys(stored),
                    new CreateIndexOptions
                    {
                        Name = index.Name,
                        Unique = index.Unique,
                        ExpireAfter = index.Ttl ? TimeSpan.Zero : null
                    }),
                    legacy.SequenceEqual(stored) ? null : Keys(legacy), []));
            }
        }
        if (indexes.Count == 0 && Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).Search is not { HasExplicitAttribute: true, Fields.Count: > 0 })
            return [];

        using var cursor = await collection.Indexes.ListAsync(ct).ConfigureAwait(false);
        var existing = await cursor.ToListAsync(ct).ConfigureAwait(false);
        var pending = new List<CreateIndexModel<BsonDocument>>();
        var names = new List<string>(indexes.Count + 1);
        var render = new RenderArgs<BsonDocument>(collection.DocumentSerializer,
            MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry);
        foreach (var (index, legacy, superseded) in indexes)
        {
            var keys = index.Keys.Render(render);
            var legacyKeys = legacy?.Render(render);
            // The global unique index an older Koan built for this declaration stays; Koan never drops an index. Until
            // it is dropped it still refuses, for every tenant, a value one tenant holds.
            var globalKeys = superseded.Select(candidate => candidate.Render(render)).ToArray();
            foreach (var old in existing.Where(candidate => candidate.GetValue(Constants.Index.Unique, false).ToBoolean()
                         && globalKeys.Any(global => candidate[Constants.Index.Key].Equals(global))))
                logger.LogWarning(
                    "MongoDB collection {Collection} keeps the global unique index {Index} on {GlobalKeys}, built by an " +
                    "earlier Koan before unique indexes became unique per tenant. Koan builds the per-tenant index on {Keys} beside it " +
                    "and never drops an index. Until {Index} is dropped, a value one tenant holds is still refused for every " +
                    "other tenant. Confirm the new index exists, then drop the old one: " +
                    "db.getCollection(\"{Collection}\").dropIndex(\"{Index}\").",
                    collection.CollectionNamespace.CollectionName, old[Constants.Index.Name].AsString,
                    old[Constants.Index.Key].ToJson(), keys.ToJson(), old[Constants.Index.Name].AsString,
                    collection.CollectionNamespace.CollectionName, old[Constants.Index.Name].AsString);
            var sameKeys = existing.Where(candidate => candidate[Constants.Index.Key].Equals(keys)).ToArray();
            var equivalent = sameKeys.FirstOrDefault(candidate => Equivalent(candidate, index.Options, collation)
                && (index.Options.Name is null || candidate[Constants.Index.Name].AsString == index.Options.Name));
            if (equivalent is not null)
            {
                names.Add(equivalent[Constants.Index.Name].AsString);
                logger.LogDebug("MongoDB collection {Collection} reuses equivalent index {Index} for {Entity}.",
                    collection.CollectionNamespace.CollectionName, equivalent[Constants.Index.Name].AsString, typeof(TEntity).FullName);
                continue;
            }

            var conflict = sameKeys.FirstOrDefault()
                ?? existing.FirstOrDefault(candidate => index.Options.Name is not null
                    && candidate[Constants.Index.Name].AsString == index.Options.Name);
            if (conflict is not null)
            {
                if (legacyKeys is not null && conflict[Constants.Index.Key].Equals(legacyKeys))
                    throw new InvalidOperationException(
                        $"MongoDB index '{conflict[Constants.Index.Name].AsString}' on '{collection.CollectionNamespace.CollectionName}' " +
                        $"has the keys {legacyKeys.ToJson()}, the spelling Koan used before index keys followed the stored field names; " +
                        $"'{typeof(TEntity).FullName}' declares it on {keys.ToJson()}, so the old index covers no stored field. " +
                        $"Drop the old index, then restart: db.getCollection(\"{collection.CollectionNamespace.CollectionName}\")" +
                        $".dropIndex(\"{conflict[Constants.Index.Name].AsString}\"). Koan creates the correctly keyed index when it is gone " +
                        "and will not drop or rename existing indexes.");
                throw new InvalidOperationException(
                    $"MongoDB index '{conflict[Constants.Index.Name].AsString}' on '{collection.CollectionNamespace.CollectionName}' " +
                    $"is incompatible with the declared index for '{typeof(TEntity).FullName}'. " +
                    "Compare ordered keys, uniqueness, sparse/partial coverage, collation, visibility, TTL and any explicit name; " +
                    "resolve the difference with an explicit migration. Koan will not drop or rename existing indexes.");
            }
            // An index an older Koan created on the legacy spelling stays; the correctly keyed one is created beside it.
            foreach (var old in legacyKeys is null ? [] : existing.Where(candidate => candidate[Constants.Index.Key].Equals(legacyKeys)))
                logger.LogWarning(
                    "MongoDB collection {Collection} keeps index {Index} on {LegacyKeys}, which covers no stored field of {Entity} " +
                    "(the field is {Keys}). It is redundant and, when unique, rejects a second document; drop it with " +
                    "db.getCollection(\"{Collection}\").dropIndex(\"{Index}\").",
                    collection.CollectionNamespace.CollectionName, old[Constants.Index.Name].AsString, legacyKeys!.ToJson(),
                    typeof(TEntity).FullName, keys.ToJson(),
                    collection.CollectionNamespace.CollectionName, old[Constants.Index.Name].AsString);
            pending.Add(index);
        }

        if (BuildTextIndexPlan(collection, existing, collation, pending, names, out var textName))
            names.Add(textName!);

        if (pending.Count != 0)
            names.AddRange(await collection.Indexes.CreateManyAsync(pending, cancellationToken: ct).ConfigureAwait(false));
        return names.ToArray();
    }

    internal static bool IsTextIndex(BsonDocument index) =>
        index.TryGetValue(Constants.Index.Key, out var keyValue) &&
        keyValue is BsonDocument keyDoc &&
        keyDoc.TryGetValue(Constants.Index.FtsKey, out var fts) &&
        fts.IsString &&
        string.Equals(fts.AsString, Constants.Index.TextType, StringComparison.Ordinal);

    private bool BuildTextIndexPlan(
        IMongoCollection<BsonDocument> collection,
        IReadOnlyList<BsonDocument> existing,
        BsonValue collation,
        List<CreateIndexModel<BsonDocument>> pending,
        List<string> names,
        out string? reusedName)
    {
        reusedName = null;
        var searchable = Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).Search;
        if (searchable is not { HasExplicitAttribute: true } || searchable.Fields.Count == 0)
            return false;

        var weights = new BsonDocument();
        var keys = new List<IndexKeysDefinition<BsonDocument>>(entity.ScopeFields.Count + searchable.Fields.Count);
        foreach (var scopeField in entity.ScopeFields)
            keys.Add(Builders<BsonDocument>.IndexKeys.Ascending(scopeField));

        var minWeight = searchable.Fields.Min(static field => field.Weight);
        var scale = minWeight > 0 && minWeight < 1.0 ? 1.0 / minWeight : 1.0;

        foreach (var field in searchable.Fields)
        {
            var path = FieldPath.Of(field.Property.Name);
            var resolved = FieldPathResolver.Resolve(typeof(TEntity), path);
            var bsonField = entity.Field(path, resolved, MappingConsumer.Index);
            keys.Add(Builders<BsonDocument>.IndexKeys.Text(bsonField));

            var scaled = Math.Clamp(Math.Round(field.Weight * scale, 4), 1.0, 99999.0);
            weights[bsonField] = scaled == Math.Floor(scaled)
                ? new BsonInt32((int)scaled)
                : new BsonDouble(scaled);
        }

        var defaultLanguage = MapTextLanguage(searchable.Language);
        var indexName = $"LX_{collection.CollectionNamespace.CollectionName}";
        var existingText = existing.FirstOrDefault(IsTextIndex);
        if (existingText is not null)
        {
            if (TextIndexEquivalent(existingText, entity.ScopeFields, weights, defaultLanguage, collation))
            {
                reusedName = existingText[Constants.Index.Name].AsString;
                logger.LogDebug("MongoDB collection {Collection} reuses equivalent text index {Index} for {Entity}.",
                    collection.CollectionNamespace.CollectionName, reusedName, typeof(TEntity).FullName);
                return true;
            }

            throw new InvalidOperationException(
                $"MongoDB collection '{collection.CollectionNamespace.CollectionName}' already holds text index " +
                $"'{existingText[Constants.Index.Name].AsString}', which is incompatible with the [Searchable] " +
                $"declaration on '{typeof(TEntity).FullName}'. MongoDB allows at most one text index per collection, " +
                "and Koan will not drop or rename existing indexes; drop the existing text index explicitly before restarting.");
        }

        var nameConflict = existing.FirstOrDefault(candidate =>
            string.Equals(candidate[Constants.Index.Name].AsString, indexName, StringComparison.Ordinal));
        if (nameConflict is not null)
        {
            throw new InvalidOperationException(
                $"MongoDB index '{indexName}' on '{collection.CollectionNamespace.CollectionName}' conflicts with an " +
                $"existing non-text index for '{typeof(TEntity).FullName}'. Resolve the difference with an explicit migration.");
        }

        pending.Add(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Combine(keys),
            new CreateIndexOptions
            {
                Name = indexName,
                DefaultLanguage = defaultLanguage,
                LanguageOverride = Constants.Index.KoanLanguageOverride,
                Weights = weights
            }));
        return false;
    }

    private static string MapTextLanguage(string language) =>
        string.Equals(language, "simple", StringComparison.OrdinalIgnoreCase) ? "none" : language;

    private static bool TextIndexEquivalent(
        BsonDocument existing,
        IReadOnlyList<string> scopeFields,
        BsonDocument desiredWeights,
        string desiredLanguage,
        BsonValue collation)
    {
        if (existing.GetValue(Constants.Index.Sparse, false).ToBoolean() ||
            existing.GetValue(Constants.Index.Hidden, false).ToBoolean() ||
            existing.Contains(Constants.Index.PartialFilter) ||
            !existing.GetValue(Constants.Index.Collation, BsonNull.Value).Equals(collation))
        {
            return false;
        }

        var existingLanguage = existing.TryGetValue(Constants.Index.DefaultLanguage, out var langValue) && langValue.IsString
            ? langValue.AsString
            : "english";
        if (!string.Equals(existingLanguage, desiredLanguage, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!existing.TryGetValue(Constants.Index.Key, out var keyValue) || keyValue is not BsonDocument keyDoc)
            return false;

        var leading = keyDoc.Elements
            .Where(static element => !string.Equals(element.Name, Constants.Index.FtsKey, StringComparison.Ordinal) &&
                                     !string.Equals(element.Name, Constants.Index.FtsExtensionKey, StringComparison.Ordinal))
            .Select(static element => element.Name)
            .ToArray();
        if (!leading.SequenceEqual(scopeFields, StringComparer.Ordinal))
            return false;

        if (!existing.TryGetValue(Constants.Index.Weights, out var weightsValue) || weightsValue is not BsonDocument existingWeights)
            return false;
        if (existingWeights.ElementCount != desiredWeights.ElementCount)
            return false;

        foreach (var expected in desiredWeights)
        {
            if (!existingWeights.TryGetValue(expected.Name, out var actualWeight) || !actualWeight.IsNumeric)
                return false;
            if (Math.Abs(actualWeight.ToDouble() - expected.Value.ToDouble()) > 1e-6)
                return false;
        }

        return true;
    }

    private static IndexKeysDefinition<BsonDocument> Keys(IEnumerable<string> fields) =>
        Builders<BsonDocument>.IndexKeys.Combine(fields.Select(static field => Builders<BsonDocument>.IndexKeys.Ascending(field)));

    private static bool Equivalent(BsonDocument existing, CreateIndexOptions desired, BsonValue collation)
    {
        return existing.GetValue(Constants.Index.Unique, false).ToBoolean() == (desired.Unique ?? false)
            && !existing.GetValue(Constants.Index.Sparse, false).ToBoolean()
            && !existing.GetValue(Constants.Index.Hidden, false).ToBoolean()
            && !existing.Contains(Constants.Index.PartialFilter)
            && existing.GetValue(Constants.Index.Collation, BsonNull.Value).Equals(collation)
            && (desired.ExpireAfter is { } expiry
                ? existing.TryGetValue(Constants.Index.Expiry, out var seconds) && seconds.IsNumeric
                    && seconds.ToDouble() == expiry.TotalSeconds
                : !existing.Contains(Constants.Index.Expiry));
    }

    private static async Task<BsonDocument?> Describe(IMongoDatabase database, string collection, CancellationToken ct)
    {
        using var cursor = await database.ListCollectionsAsync(
            new ListCollectionsOptions
            {
                Filter = new BsonDocument(Constants.Index.Name, collection)
            },
            ct).ConfigureAwait(false);
        return await cursor.FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }
}
