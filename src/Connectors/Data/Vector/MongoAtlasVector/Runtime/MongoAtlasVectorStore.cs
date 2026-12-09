using System.ComponentModel;
using System.Globalization;
using Koan.Core.Failures;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Connector.Mongo;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Tools;
using Koan.Mongo;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Koan.Data.Vector.Connector.MongoAtlasVector;

/// <summary>
/// One Atlas Search index per vector container over the shared Mongo client: the composite <see cref="StorageId"/> is
/// the document identity, the scope identity is an indexed string, and metadata terms are projected into token fields
/// so both the Atlas search filter and the ordinary Mongo match read the same values.
/// </summary>
internal sealed class MongoAtlasVectorStore<TKey>(
    IMongoClientProvider clients,
    string connectionString,
    string database,
    MongoAtlasVectorOptions options) :
    IVectorStore<TKey>,
    IVectorSpaceShape,
    IFilteredNearest<MongoAtlasFilter>,
    IVisibilityBarrier,
    IDisposable
    where TKey : notnull
{
    private const string ShapeVersionField = "__koan_shape_version";
    private const string ShapeSpaceField = "__koan_shape_space";
    private const string ShapeDimensionsField = "__koan_shape_dimensions";
    private const string ShapeMetricField = "__koan_shape_metric";
    private const string ShapeModelField = "__koan_shape_model";
    private const int ShapeVersion = 2;

    private int _disposed;

    private IMongoDatabase Database => clients.GetDatabase(connectionString, database);

    public TimeSpan MaxWait => TimeSpan.FromSeconds(options.MutationVisibilityTimeoutSeconds);

    public FilterSupport Support => MongoAtlasVectorSpelling.Instance.Support;
    public MongoAtlasFilter And(IReadOnlyList<MongoAtlasFilter> operands) => MongoAtlasVectorSpelling.Instance.And(operands);
    public MongoAtlasFilter Or(IReadOnlyList<MongoAtlasFilter> operands) => MongoAtlasVectorSpelling.Instance.Or(operands);
    public MongoAtlasFilter Not(MongoAtlasFilter operand) => MongoAtlasVectorSpelling.Instance.Not(operand);
    public MongoAtlasFilter Eq(FilterField field, object? value, bool ignoreCase) => MongoAtlasVectorSpelling.Instance.Eq(field, value, ignoreCase);
    public MongoAtlasFilter Ne(FilterField field, object? value, bool ignoreCase) => MongoAtlasVectorSpelling.Instance.Ne(field, value, ignoreCase);
    public MongoAtlasFilter Gt(FilterField field, object? value) => MongoAtlasVectorSpelling.Instance.Gt(field, value);
    public MongoAtlasFilter Gte(FilterField field, object? value) => MongoAtlasVectorSpelling.Instance.Gte(field, value);
    public MongoAtlasFilter Lt(FilterField field, object? value) => MongoAtlasVectorSpelling.Instance.Lt(field, value);
    public MongoAtlasFilter Lte(FilterField field, object? value) => MongoAtlasVectorSpelling.Instance.Lte(field, value);
    public MongoAtlasFilter In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => MongoAtlasVectorSpelling.Instance.In(field, values, ignoreCase);
    public MongoAtlasFilter Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => MongoAtlasVectorSpelling.Instance.Nin(field, values, ignoreCase);
    public MongoAtlasFilter Has(FilterField field, object? value, bool ignoreCase) => MongoAtlasVectorSpelling.Instance.Has(field, value, ignoreCase);
    public MongoAtlasFilter HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => MongoAtlasVectorSpelling.Instance.HasAny(field, values, ignoreCase);
    public MongoAtlasFilter HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => MongoAtlasVectorSpelling.Instance.HasAll(field, values, ignoreCase);
    public MongoAtlasFilter HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => MongoAtlasVectorSpelling.Instance.HasNone(field, values, ignoreCase);
    public MongoAtlasFilter Size(FilterField field, int size) => MongoAtlasVectorSpelling.Instance.Size(field, size);
    public MongoAtlasFilter Exists(FilterField field, bool exists) => MongoAtlasVectorSpelling.Instance.Exists(field, exists);

    public double ToCanonical(VectorMetric metric, double nativeScore) => metric switch
    {
        // Atlas Search reports Lucene-style cosine similarity in [0,1]: (cosine + 1) / 2.
        VectorMetric.Cosine => 2d * nativeScore - 1d,
        // Atlas Reports 1 / (1 + squared Euclidean distance).
        VectorMetric.Euclidean => nativeScore <= 0d
            ? double.MaxValue
            : Math.Sqrt(Math.Max(0d, (1d / nativeScore) - 1d)),
        VectorMetric.DotProduct => 2d * nativeScore - 1d,
        _ => throw new NotSupportedException($"MongoAtlasVector does not support metric '{metric}'.")
    };

    public async Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var collection = Collection(space);
        if (!await CollectionExists(collection, ct).ConfigureAwait(false)) return null;
        var index = await ReadIndex(collection, ct).ConfigureAwait(false);
        if (index is null) return null;

        var vector = VectorField(index);
        var rawMetric = vector.GetValue("similarity", "").AsString;
        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Analyzer"] = index.GetValue("latestDefinition", index.GetValue("definition", BsonNull.Value))
                .AsBsonDocument.GetValue("analyzer", "").AsString,
            ["Dynamic"] = index.GetValue("latestDefinition", index.GetValue("definition", BsonNull.Value))
                .AsBsonDocument.GetValue("mappings", new BsonDocument()).AsBsonDocument.GetValue("dynamic", false).ToString(),
            ["EmbeddingType"] = vector.GetValue("type", "").AsString,
            ["Status"] = index.GetValue("status", "").AsString,
            ["Queryable"] = index.GetValue("queryable", false).ToString()
        };
        if (await ReadMarker(collection, ct).ConfigureAwait(false) is { } marker)
        {
            details["MarkerVersion"] = marker.GetValue(ShapeVersionField, -1).ToString();
            details["MarkerSpace"] = marker.GetValue(ShapeSpaceField, "").AsString;
            details["MarkerDimensions"] = marker.GetValue(ShapeDimensionsField, -1).ToString();
            details["MarkerMetric"] = marker.GetValue(ShapeMetricField, "").AsString;
            details["MarkerModel"] = marker.GetValue(ShapeModelField, BsonNull.Value).IsBsonNull
                ? "<none>"
                : marker.GetValue(ShapeModelField, "").AsString;
        }
        else
        {
            foreach (var key in new[] { "MarkerVersion", "MarkerSpace", "MarkerDimensions", "MarkerMetric", "MarkerModel" })
                details[key] = "missing";
        }

        return new NativeShape(
            vector.GetValue("numDimensions", 0).ToInt32(),
            Metric(rawMetric),
            rawMetric,
            details);
    }

    public async Task Create(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var collection = Collection(space);
        if (!await CollectionExists(collection, ct).ConfigureAwait(false))
        {
            try
            {
                await Database.CreateCollectionAsync(space.Container.Value, cancellationToken: ct).ConfigureAwait(false);
            }
            catch (MongoCommandException error) when (Conflicts(error))
            {
                // Another host won the collection-create race; validate its shape below.
            }
        }

        try
        {
            _ = await collection.SearchIndexes.CreateOneAsync(
                    new CreateSearchIndexModel(
                        Infrastructure.Constants.Wire.Index,
                        SearchIndexType.Search,
                        IndexDefinition(space.Plan)),
                    ct)
                .ConfigureAwait(false);
        }
        catch (MongoCommandException error) when (Conflicts(error))
        {
            // Another host won the index-create race; inspect the winner.
        }
        catch (MongoCommandException error)
        {
            throw AtlasRequired(error);
        }

        _ = await WaitForIndex(collection, ct).ConfigureAwait(false);
        await EnsureMarker(collection, space.Plan, ct).ConfigureAwait(false);
    }

    public IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(found);
        var mismatches = new List<ShapeMismatch>();
        if (found.Dimensions != space.Plan.Dimensions)
            mismatches.Add(new ShapeMismatch("Dimensions",
                space.Plan.Dimensions.ToString(CultureInfo.InvariantCulture),
                found.Dimensions.ToString(CultureInfo.InvariantCulture)));
        if (found.Metric != space.Plan.Metric)
            mismatches.Add(new ShapeMismatch("Metric", space.Plan.Metric.ToString(), found.RawMetric ?? "absent"));
        if (found.Details is not { } details) return mismatches;

        foreach (var (property, expected) in Expected(space.Plan))
        {
            details.TryGetValue(property, out var actual);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                mismatches.Add(new ShapeMismatch(property, expected, actual ?? "missing"));
        }
        return mismatches;
    }

    public async Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var outcomes = new WriteOutcome[batch.Items.Count];
        if (outcomes.Length == 0) return outcomes;

        var collection = Collection(space);
        var existing = await ExistingIds(collection, batch.Items.Select(static item => item.Id.Value), ct)
            .ConfigureAwait(false);
        var writes = batch.Items
            .Select(item => (WriteModel<BsonDocument>)new ReplaceOneModel<BsonDocument>(
                new BsonDocument("_id", item.Id.Value), Document(item, space)) { IsUpsert = true })
            .ToArray();
        _ = await collection.BulkWriteAsync(writes, new BulkWriteOptions { IsOrdered = true }, ct).ConfigureAwait(false);
        for (var index = 0; index < batch.Items.Count; index++)
            outcomes[index] = existing.Contains(batch.Items[index].Id.Value)
                ? WriteOutcome.Updated
                : WriteOutcome.Inserted;
        return outcomes;
    }

    public async Task<IReadOnlyList<StoredVector?>> Read(
        IReadOnlyList<StorageId> ids,
        VectorSpace space,
        bool withEmbedding,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var output = new StoredVector?[ids.Count];
        if (ids.Count == 0) return output;

        var collection = Collection(space);
        var values = ids.Select(static id => id.Value).ToArray();
        var documents = await collection
            .Find(new BsonDocument("_id", new BsonDocument("$in", new BsonArray(values))))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var byId = documents.ToDictionary(static document => document["_id"].AsString, StringComparer.Ordinal);
        for (var index = 0; index < ids.Count; index++)
        {
            if (!byId.TryGetValue(ids[index].Value, out var document)) continue;
            var logical = document.GetValue(Infrastructure.Constants.Wire.Id, ids[index].LogicalKey).AsString;
            output[index] = new StoredVector(
                new StorageId(ids[index].Value, logical),
                withEmbedding ? Embedding(document) : ReadOnlyMemory<float>.Empty,
                Metadata(document));
        }
        return output;
    }

    public async Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var removed = new bool[ids.Count];
        if (ids.Count == 0) return removed;

        var collection = Collection(space);
        var values = ids.Select(static id => id.Value).ToArray();
        var existing = await ExistingIds(collection, values, ct).ConfigureAwait(false);
        _ = await collection.DeleteManyAsync(
                new BsonDocument("_id", new BsonDocument("$in", new BsonArray(values))), ct)
            .ConfigureAwait(false);
        for (var index = 0; index < ids.Count; index++) removed[index] = existing.Contains(ids[index].Value);
        return removed;
    }

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        => NearestCore(request, null, space, ct);

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, MongoAtlasFilter filter, VectorSpace space, CancellationToken ct)
        => NearestCore(request, filter, space, ct);

    public Task<long?> Clear(VectorSpace space, CancellationToken ct) => ClearCore(space, null, ct);

    public Task<long?> Clear(VectorSpace space, MongoAtlasFilter scope, CancellationToken ct) => ClearCore(space, scope, ct);

    public Task MakeVisible(VectorSpace space, IReadOnlyList<StorageId> written, bool present, CancellationToken ct)
        => VectorVisibilityPoll.WaitByNearest(
            this,
            space,
            written,
            present,
            MaxWait,
            candidates: options.MaxSearchCandidates,
            pollInterval: TimeSpan.FromMilliseconds(options.VisibilityPollMilliseconds),
            ct: ct);

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

    private async Task<IReadOnlyList<NativeHit>> NearestCore(
        NearestRequest request,
        MongoAtlasFilter? filter,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var collection = Collection(space);
        var search = Combine(ScopeClause(space.ScopeIdentity), filter?.Search);
        var native = new BsonDocument
        {
            ["path"] = Infrastructure.Constants.Wire.Embedding,
            ["queryVector"] = EmbeddingArray(request.Embedding.Span),
            ["exact"] = true,
            ["limit"] = request.Candidates
        };
        if (search is not null) native["filter"] = search;

        var stages = new[]
        {
            new BsonDocument("$search", new BsonDocument
            {
                ["index"] = Infrastructure.Constants.Wire.Index,
                ["vectorSearch"] = native
            }),
            new BsonDocument("$project", new BsonDocument
            {
                [Infrastructure.Constants.Wire.Id] = 1,
                [Infrastructure.Constants.Wire.Storage] = 1,
                [Infrastructure.Constants.Wire.Metadata] = 1,
                [Infrastructure.Constants.Wire.Score] = new BsonDocument("$meta", "searchScore")
            })
        };

        try
        {
            var pipeline = PipelineDefinition<BsonDocument, BsonDocument>.Create(stages);
            using var cursor = await collection.AggregateAsync(pipeline, cancellationToken: ct).ConfigureAwait(false);
            var documents = await cursor.ToListAsync(ct).ConfigureAwait(false);
            var output = new List<NativeHit>(documents.Count);
            foreach (var document in documents)
            {
                if (!document.TryGetValue(Infrastructure.Constants.Wire.Id, out var logical) || !logical.IsString)
                    throw new InvalidOperationException("Atlas Search returned a result without Koan logical identity.");
                var storage = document.GetValue(Infrastructure.Constants.Wire.Storage, BsonNull.Value);
                if (!storage.IsString)
                    throw new InvalidOperationException("Atlas Search returned a result without Koan storage identity.");
                var score = document.GetValue(Infrastructure.Constants.Wire.Score, BsonNull.Value);
                if (!score.IsNumeric)
                    throw new InvalidOperationException("Atlas Search returned a result without a numeric vector score.");
                var value = score.ToDouble();
                if (!double.IsFinite(value))
                    throw new InvalidOperationException("Atlas Search returned a non-finite vector score.");
                output.Add(new NativeHit(
                    new StorageId(storage.AsString, logical.AsString),
                    value,
                    Metadata(document)));
            }
            return output;
        }
        catch (MongoCommandException error)
        {
            throw AtlasRequired(error);
        }
    }

    private async Task<long?> ClearCore(VectorSpace space, MongoAtlasFilter? scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var collection = Collection(space);
        var clauses = new List<BsonDocument>(3)
        {
            new("_id", new BsonDocument("$ne", Infrastructure.Constants.Wire.ShapeId))
        };
        if (!string.IsNullOrEmpty(space.ScopeIdentity))
            clauses.Add(new BsonDocument(Infrastructure.Constants.Wire.Scope, space.ScopeIdentity));
        if (scope is not null && scope.Match.ElementCount > 0) clauses.Add(scope.Match);
        var filter = clauses.Count == 1
            ? clauses[0]
            : new BsonDocument("$and", new BsonArray(clauses));
        var result = await collection.DeleteManyAsync(filter, ct).ConfigureAwait(false);
        return result.DeletedCount;
    }

    private BsonDocument Document(VectorWriteItem item, VectorSpace space)
    {
        var projection = MongoAtlasVectorSpelling.Project(item.Metadata);
        return new BsonDocument
        {
            ["_id"] = item.Id.Value,
            [Infrastructure.Constants.Wire.Id] = item.Id.LogicalKey,
            [Infrastructure.Constants.Wire.Storage] = item.Id.Value,
            [Infrastructure.Constants.Wire.Scope] = space.ScopeIdentity,
            [Infrastructure.Constants.Wire.Embedding] = EmbeddingArray(item.Embedding.Span),
            [Infrastructure.Constants.Wire.Metadata] =
                VectorMetadata.ToJson(item.Metadata) is { } metadata ? metadata : BsonNull.Value,
            [Infrastructure.Constants.Wire.Scalar] = projection.Scalar,
            [Infrastructure.Constants.Wire.Elements] = projection.Elements,
            [Infrastructure.Constants.Wire.Present] = projection.Present,
            [Infrastructure.Constants.Wire.Numeric] = projection.Numeric,
            [Infrastructure.Constants.Wire.Size] = projection.Size
        };
    }

    private static ReadOnlyMemory<float> Embedding(BsonDocument document)
    {
        if (!document.TryGetValue(Infrastructure.Constants.Wire.Embedding, out var value) || !value.IsBsonArray)
            throw new InvalidOperationException("Atlas vector point has no Koan embedding.");
        return value.AsBsonArray.Select(static item => (float)item.ToDouble()).ToArray();
    }

    private static DataObject? Metadata(BsonDocument document) =>
        document.TryGetValue(Infrastructure.Constants.Wire.Metadata, out var stored) && stored.IsString
            ? VectorMetadata.FromJson(stored.AsString)
            : null;

    private static BsonArray EmbeddingArray(ReadOnlySpan<float> embedding)
    {
        var values = new BsonArray(embedding.Length);
        foreach (var value in embedding) values.Add((double)value);
        return values;
    }

    private static BsonDocument? Combine(BsonDocument? scope, BsonDocument? filter)
    {
        var clauses = new List<BsonDocument>(2);
        if (scope is not null) clauses.Add(scope);
        if (filter is not null && filter.ElementCount > 0) clauses.Add(filter);
        return clauses.Count switch
        {
            0 => null,
            1 => clauses[0],
            _ => new BsonDocument("compound", new BsonDocument("filter", new BsonArray(clauses)))
        };
    }

    private static BsonDocument? ScopeClause(string identity) =>
        string.IsNullOrEmpty(identity) ? null : MongoAtlasFilter.SearchText(Infrastructure.Constants.Wire.Scope, identity);

    private IMongoCollection<BsonDocument> Collection(VectorSpace space) =>
        Database.GetCollection<BsonDocument>(space.Container.Value);

    private async Task<BsonDocument> WaitForIndex(IMongoCollection<BsonDocument> collection, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.IndexReadyTimeoutSeconds));
        Exception? last = null;
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                var current = await ReadIndex(collection, timeout.Token).ConfigureAwait(false);
                if (current is not null && Ready(current)) return current;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                break;
            }
            catch (MongoConnectionException error) when (!timeout.IsCancellationRequested)
            {
                last = error;
            }

            try
            {
                await Task.Delay(options.VisibilityPollMilliseconds, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                break;
            }
        }

        ct.ThrowIfCancellationRequested();
        throw new TimeoutException(
            $"Atlas Search index '{Infrastructure.Constants.Wire.Index}' did not become READY within " +
            $"{options.IndexReadyTimeoutSeconds} seconds.", last);
    }

    private async Task<BsonDocument?> ReadIndex(IMongoCollection<BsonDocument> collection, CancellationToken ct)
    {
        try
        {
            using var cursor = await collection.SearchIndexes.ListAsync(
                    Infrastructure.Constants.Wire.Index,
                    cancellationToken: ct)
                .ConfigureAwait(false);
            return await cursor.FirstOrDefaultAsync(ct).ConfigureAwait(false);
        }
        catch (MongoCommandException error) when (error.Code == 26)
        {
            return null;
        }
        catch (MongoCommandException error)
        {
            throw AtlasRequired(error);
        }
    }

    private static bool Ready(BsonDocument index) =>
        index.GetValue("queryable", false).ToBoolean() &&
        index.GetValue("status", "").AsString.Equals("READY", StringComparison.OrdinalIgnoreCase);

    private async Task EnsureMarker(IMongoCollection<BsonDocument> collection, VectorSpacePlan plan, CancellationToken ct)
    {
        try
        {
            _ = await collection.UpdateOneAsync(
                    new BsonDocument("_id", Infrastructure.Constants.Wire.ShapeId),
                    new BsonDocument("$setOnInsert", Marker(plan)),
                    new UpdateOptions { IsUpsert = true },
                    ct)
                .ConfigureAwait(false);
        }
        catch (MongoWriteException error) when (error.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            // Another host claimed the immutable marker; the shape comparison validates the winner.
        }
    }

    private async Task<BsonDocument?> ReadMarker(IMongoCollection<BsonDocument> collection, CancellationToken ct) =>
        await collection.Find(new BsonDocument("_id", Infrastructure.Constants.Wire.ShapeId))
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

    private static BsonDocument Marker(VectorSpacePlan plan) => new()
    {
        ["_id"] = Infrastructure.Constants.Wire.ShapeId,
        [ShapeVersionField] = ShapeVersion,
        [ShapeSpaceField] = plan.Name,
        [ShapeDimensionsField] = plan.Dimensions,
        [ShapeMetricField] = MetricName(plan.Metric),
        [ShapeModelField] = plan.Model is null ? BsonNull.Value : plan.Model
    };

    private static BsonDocument IndexDefinition(VectorSpacePlan plan) => new()
    {
        ["analyzer"] = "lucene.keyword",
        ["searchAnalyzer"] = "lucene.keyword",
        ["mappings"] = new BsonDocument
        {
            ["dynamic"] = true,
            ["fields"] = new BsonDocument
            {
                [Infrastructure.Constants.Wire.Embedding] = new BsonDocument
                {
                    ["type"] = "vector",
                    ["numDimensions"] = plan.Dimensions,
                    ["similarity"] = MetricName(plan.Metric)
                }
            }
        }
    };

    private static BsonDocument VectorField(BsonDocument index)
    {
        var definition = index.GetValue("latestDefinition", index.GetValue("definition", BsonNull.Value));
        if (!definition.IsBsonDocument)
            throw new InvalidOperationException(
                $"Atlas Search index '{Infrastructure.Constants.Wire.Index}' has no readable definition.");
        if (!definition.AsBsonDocument.TryGetValue("mappings", out var mappings) ||
            !mappings.IsBsonDocument ||
            !mappings.AsBsonDocument.TryGetValue("fields", out var fields) ||
            !fields.IsBsonDocument ||
            !fields.AsBsonDocument.TryGetValue(Infrastructure.Constants.Wire.Embedding, out var vector) ||
            !vector.IsBsonDocument)
            throw new InvalidOperationException(
                $"Atlas Search index '{Infrastructure.Constants.Wire.Index}' has no Koan embedding mapping.");
        return vector.AsBsonDocument;
    }

    private static IEnumerable<(string Property, string Expected)> Expected(VectorSpacePlan plan)
    {
        yield return ("Analyzer", "lucene.keyword");
        yield return ("Dynamic", "true");
        yield return ("EmbeddingType", "vector");
        yield return ("Status", "READY");
        yield return ("Queryable", "true");
        yield return ("MarkerVersion", ShapeVersion.ToString(CultureInfo.InvariantCulture));
        yield return ("MarkerSpace", plan.Name);
        yield return ("MarkerDimensions", plan.Dimensions.ToString(CultureInfo.InvariantCulture));
        yield return ("MarkerMetric", MetricName(plan.Metric));
        yield return ("MarkerModel", plan.Model ?? "<none>");
    }

    private static VectorMetric? Metric(string raw) => raw.ToUpperInvariant() switch
    {
        "COSINE" => VectorMetric.Cosine,
        "EUCLIDEAN" => VectorMetric.Euclidean,
        "DOTPRODUCT" => VectorMetric.DotProduct,
        _ => null
    };

    private static string MetricName(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "cosine",
        VectorMetric.Euclidean => "euclidean",
        VectorMetric.DotProduct => "dotProduct",
        _ => throw new NotSupportedException($"MongoAtlasVector does not support metric '{metric}'.")
    };

    private static async Task<bool> CollectionExists(IMongoCollection<BsonDocument> collection, CancellationToken ct)
    {
        using var cursor = await collection.Database.ListCollectionNamesAsync(
                new ListCollectionNamesOptions
                {
                    Filter = new BsonDocument("name", collection.CollectionNamespace.CollectionName)
                },
                ct)
            .ConfigureAwait(false);
        return await cursor.AnyAsync(ct).ConfigureAwait(false);
    }

    private static async Task<HashSet<string>> ExistingIds(
        IMongoCollection<BsonDocument> collection,
        IEnumerable<string> ids,
        CancellationToken ct)
    {
        var values = ids.ToArray();
        var projection = Builders<BsonDocument>.Projection.Include("_id");
        var documents = await collection.Find(new BsonDocument("_id", new BsonDocument("$in", new BsonArray(values))))
            .Project(projection)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return documents.Select(static document => document["_id"].AsString)
            .ToHashSet(StringComparer.Ordinal);
    }

    // NamespaceExists, IndexAlreadyExists, IndexOptionsConflict and IndexKeySpecsConflict are Conflict in Mongo's map.
    private static bool Conflicts(MongoCommandException error) =>
        MongoAdapterFactory.DataFailures.Classify(error, out _).Kind == AdapterFailureKind.Conflict;

    private InvalidOperationException AtlasRequired(Exception error) => new(
        $"MongoAtlasVector source requires a MongoDB Atlas deployment with Search and Vector Search enabled; " +
        "ordinary MongoDB cannot execute this connector. Select Atlas or MongoDB Atlas Local, or choose another vector adapter.",
        error);

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
