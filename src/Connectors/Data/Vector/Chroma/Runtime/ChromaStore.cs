using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;

namespace Koan.Data.Vector.Connector.Chroma;

internal static class ChromaHttp
{
    private static readonly MediaTypeHeaderValue JsonMediaType = new("application/json");

    internal static readonly FailureMap Failures = new FailureMap(
            ("400", AdapterFailureKind.InvalidRequest),
            ("401", AdapterFailureKind.Unauthenticated),
            ("403", AdapterFailureKind.Forbidden),
            ("404", AdapterFailureKind.NotFound),
            ("408", AdapterFailureKind.Timeout),
            ("409", AdapterFailureKind.Conflict),
            ("413", AdapterFailureKind.InvalidRequest),
            ("415", AdapterFailureKind.InvalidRequest),
            ("422", AdapterFailureKind.InvalidRequest),
            ("429", AdapterFailureKind.RateLimited),
            ("500", AdapterFailureKind.Transient),
            ("502", AdapterFailureKind.Transient),
            ("503", AdapterFailureKind.Overloaded),
            ("504", AdapterFailureKind.Timeout),
            ("UniqueConstraintError", AdapterFailureKind.Conflict),
            ("NotFoundError", AdapterFailureKind.NotFound),
            ("InvalidArgumentError", AdapterFailureKind.InvalidRequest))
        .For<HttpRequestException>(AdapterFailureKind.Unreachable)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    internal static HttpProfile CreateProfile(ChromaOptions options) => new()
    {
        Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
        MaxResponseBytes = options.MaxResponseBytes,
        CredentialHeader = "Authorization",
        CredentialScheme = "Bearer",
        Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/json"
        },
        SecretHeaders = ["Authorization"],
        Failures = Failures,
        ReadCodes = ReadErrorCodes
    };

    internal static IEnumerable<string> ReadErrorCodes(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) yield break;
        JsonDocument document;
        try { document = JsonDocument.Parse(body); }
        catch (JsonException) { yield break; }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String &&
                error.GetString() is { Length: > 0 } code)
            {
                yield return code;
            }
        }
    }

    internal static HttpRequestMessage JsonRequest(HttpMethod method, string relativePath, byte[]? body)
    {
        var request = new HttpRequestMessage(method, relativePath.TrimStart('/'));
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = JsonMediaType;
        }
        return request;
    }

    internal static async Task<JsonDocument?> ReadJson(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.NotFound || response.Content.Headers.ContentLength == 0)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (stream.CanSeek && stream.Length == 0)
            return null;

        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }
}

internal sealed class ChromaStore<TKey>(
    Func<AdapterHttp> getHttp,
    string tenant,
    string database) :
    IVectorStore<TKey>,
    IVectorSpaceShape,
    IFilteredNearest<JsonObject>,
    IDisposable
    where TKey : notnull
{
    private const string DimensionUnpinnedKey = "dimension_unpinned";
    private const string SpaceMissingKey = "space_missing";
    private readonly string _basePath = $"{Infrastructure.Constants.ApiBase}/tenants/{Escape(tenant)}/databases/{Escape(database)}";
    private readonly ConcurrentDictionary<string, string> _collectionIds = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _shapeGate = new(1, 1);
    private int _disposed;

    public double ToCanonical(VectorMetric metric, double nativeScore) => metric switch
    {
        VectorMetric.Cosine => 1d - nativeScore,
        VectorMetric.Euclidean => Math.Sqrt(Math.Max(0d, nativeScore)),
        VectorMetric.DotProduct => 1d - nativeScore,
        _ => throw new NotSupportedException($"Chroma does not support metric '{metric}'.")
    };

    public FilterSupport Support => ChromaFilterSpelling.Instance.Support;
    public JsonObject And(IReadOnlyList<JsonObject> operands) => ChromaFilterSpelling.Instance.And(operands);
    public JsonObject Or(IReadOnlyList<JsonObject> operands) => ChromaFilterSpelling.Instance.Or(operands);
    public JsonObject Not(JsonObject operand) => ChromaFilterSpelling.Instance.Not(operand);
    public JsonObject Eq(FilterField field, object? value, bool ignoreCase) => ChromaFilterSpelling.Instance.Eq(field, value, ignoreCase);
    public JsonObject Ne(FilterField field, object? value, bool ignoreCase) => ChromaFilterSpelling.Instance.Ne(field, value, ignoreCase);
    public JsonObject Gt(FilterField field, object? value) => ChromaFilterSpelling.Instance.Gt(field, value);
    public JsonObject Gte(FilterField field, object? value) => ChromaFilterSpelling.Instance.Gte(field, value);
    public JsonObject Lt(FilterField field, object? value) => ChromaFilterSpelling.Instance.Lt(field, value);
    public JsonObject Lte(FilterField field, object? value) => ChromaFilterSpelling.Instance.Lte(field, value);
    public JsonObject In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => ChromaFilterSpelling.Instance.In(field, values, ignoreCase);
    public JsonObject Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => ChromaFilterSpelling.Instance.Nin(field, values, ignoreCase);

    public async Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        var collection = space.Container.Value;
        using var request = ChromaHttp.JsonRequest(HttpMethod.Get, CollectionPath(collection), null);
        HttpResponseMessage response;
        try
        {
            response = await getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            _collectionIds.TryRemove(collection, out _);
            return null;
        }

        using (response)
        {
            using var document = await ChromaHttp.ReadJson(response, ct).ConfigureAwait(false);
            var root = document?.RootElement
                ?? throw new InvalidOperationException($"Chroma returned no description for collection '{collection}'.");
            return ParseCollectionShape(collection, root);
        }
    }

    public async Task Create(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        var collection = space.Container.Value;
        var body = Json(writer => WriteCollection(writer, collection, space.Plan));
        using var request = ChromaHttp.JsonRequest(HttpMethod.Post, $"{_basePath}/collections", body);
        try
        {
            using var response = await getHttp().Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            using var document = await ChromaHttp.ReadJson(response, ct).ConfigureAwait(false);
            if (document?.RootElement is { ValueKind: JsonValueKind.Object } root &&
                root.TryGetProperty("id", out var idProp) &&
                idProp.ValueKind == JsonValueKind.String &&
                idProp.GetString() is { Length: > 0 } id)
            {
                _collectionIds[collection] = id;
            }
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.Conflict)
        {
        }
    }

    public IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(found);
        var mismatches = new List<ShapeMismatch>();

        if (found.Details is not null && found.Details.ContainsKey(SpaceMissingKey))
        {
            mismatches.Add(new ShapeMismatch("VectorIndex", space.Plan.Name, "absent"));
            return mismatches;
        }

        var dimensionUnpinned = found.Details is not null && found.Details.ContainsKey(DimensionUnpinnedKey);
        if (!dimensionUnpinned && found.Dimensions != space.Plan.Dimensions)
        {
            mismatches.Add(new ShapeMismatch(
                "Dimensions",
                space.Plan.Dimensions.ToString(CultureInfo.InvariantCulture),
                found.Dimensions.ToString(CultureInfo.InvariantCulture)));
        }

        if (found.Metric != space.Plan.Metric)
        {
            mismatches.Add(new ShapeMismatch(
                "Metric",
                space.Plan.Metric.ToString(),
                found.Metric?.ToString() ?? found.RawMetric ?? "unknown"));
        }

        if (space.Plan.Model is not null)
        {
            string? actualModel = null;
            found.Details?.TryGetValue(Infrastructure.Constants.Wire.CollectionModel, out actualModel);
            if (!string.Equals(actualModel, space.Plan.Model, StringComparison.Ordinal))
                mismatches.Add(new ShapeMismatch("Model", space.Plan.Model, actualModel ?? "missing"));
        }

        return mismatches;
    }

    public async Task<IReadOnlyList<WriteOutcome>?> Write(
        VectorWriteBatch batch,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        if (batch.Items.Count == 0) return Array.Empty<WriteOutcome>();

        var deduplicated = new Dictionary<string, VectorWriteItem>(batch.Items.Count, StringComparer.Ordinal);
        var orderedKeys = new List<string>(batch.Items.Count);
        for (var i = 0; i < batch.Items.Count; i++)
        {
            var item = batch.Items[i];
            if (!deduplicated.ContainsKey(item.Id.Value))
                orderedKeys.Add(item.Id.Value);
            deduplicated[item.Id.Value] = item;
        }

        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("ids");
            writer.WriteStartArray();
            foreach (var key in orderedKeys) writer.WriteStringValue(key);
            writer.WriteEndArray();
            writer.WritePropertyName("embeddings");
            writer.WriteStartArray();
            foreach (var key in orderedKeys)
            {
                writer.WriteStartArray();
                foreach (var value in deduplicated[key].Embedding.Span) writer.WriteNumberValue(value);
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
            writer.WritePropertyName("metadatas");
            writer.WriteStartArray();
            foreach (var key in orderedKeys)
            {
                var item = deduplicated[key];
                ChromaFilterSpelling.WritePointMetadata(
                    writer,
                    item.Id.LogicalKey,
                    space.ScopeIdentity,
                    VectorMetadata.ToJson(item.Metadata),
                    item.Metadata);
            }
            writer.WriteEndArray();
            writer.WriteNull("documents");
            writer.WriteEndObject();
        });

        await ExecuteAgainstCollection(space.Container.Value, async (collectionId, token) =>
        {
            using var request = ChromaHttp.JsonRequest(HttpMethod.Post, ItemPath(collectionId, "upsert"), body);
            using var response = await getHttp().Send(request, RetryScope.Safe, ct: token).ConfigureAwait(false);
            return 0;
        }, allowMissingCollection: false, ct).ConfigureAwait(false);

        return null;
    }

    public async Task<IReadOnlyList<StoredVector?>> Read(
        IReadOnlyList<StorageId> ids,
        VectorSpace space,
        bool withEmbedding,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(space);
        var output = new StoredVector?[ids.Count];
        if (ids.Count == 0) return output;

        var distinctIds = new HashSet<string>(ids.Count, StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i++) distinctIds.Add(ids[i].Value);

        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("ids");
            writer.WriteStartArray();
            foreach (var id in distinctIds) writer.WriteStringValue(id);
            writer.WriteEndArray();
            if (ChromaFilterSpelling.ScopeCondition(space.ScopeIdentity) is { } scopeCondition)
            {
                writer.WritePropertyName("where");
                scopeCondition.WriteTo(writer);
            }
            writer.WritePropertyName("include");
            writer.WriteStartArray();
            writer.WriteStringValue("metadatas");
            if (withEmbedding) writer.WriteStringValue("embeddings");
            writer.WriteEndArray();
            writer.WriteEndObject();
        });

        var byStorageId = await ExecuteAgainstCollection(space.Container.Value, async (collectionId, token) =>
        {
            using var request = ChromaHttp.JsonRequest(HttpMethod.Post, ItemPath(collectionId, "get"), body);
            using var response = await getHttp().Send(request, RetryScope.Safe, ct: token).ConfigureAwait(false);
            using var document = await ChromaHttp.ReadJson(response, token).ConfigureAwait(false);
            var root = document?.RootElement
                ?? throw new InvalidOperationException("Chroma returned no JSON result for point retrieval.");
            if (!root.TryGetProperty("ids", out var returned) || returned.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Chroma point retrieval returned an invalid result shape.");

            var embeddings = root.TryGetProperty("embeddings", out var storedEmbeddings) &&
                storedEmbeddings.ValueKind == JsonValueKind.Array
                ? storedEmbeddings
                : default;
            var metadatas = root.TryGetProperty("metadatas", out var storedMetadatas) &&
                storedMetadatas.ValueKind == JsonValueKind.Array
                ? storedMetadatas
                : default;

            var found = new Dictionary<string, StoredVector>(StringComparer.Ordinal);
            var index = 0;
            foreach (var storageIdProp in returned.EnumerateArray())
            {
                var storageId = storageIdProp.GetString()
                    ?? throw new InvalidOperationException("Chroma returned a blank point identity.");
                var metadata = metadatas.ValueKind == JsonValueKind.Array && index < metadatas.GetArrayLength()
                    ? metadatas[index]
                    : default;
                var vector = embeddings.ValueKind == JsonValueKind.Array && index < embeddings.GetArrayLength()
                    ? embeddings[index]
                    : default;
                found[storageId] = ReadPoint(storageId, metadata, vector, space.Plan, withEmbedding);
                index++;
            }
            return found;
        }, allowMissingCollection: true, ct).ConfigureAwait(false);

        if (byStorageId is null) return output;

        for (var i = 0; i < ids.Count; i++)
        {
            if (byStorageId.TryGetValue(ids[i].Value, out var stored))
                output[i] = new StoredVector(ids[i], stored.Embedding, VectorMetadata.Clone(stored.Metadata));
        }

        return output;
    }

    public async Task<IReadOnlyList<bool>> Remove(
        IReadOnlyList<StorageId> ids,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(space);
        var removed = new bool[ids.Count];
        if (ids.Count == 0) return removed;

        var existing = await Read(ids, space, withEmbedding: false, ct).ConfigureAwait(false);
        var targets = new List<string>(ids.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i++)
        {
            if (existing[i] is not null)
            {
                removed[i] = true;
                if (seen.Add(ids[i].Value))
                    targets.Add(ids[i].Value);
            }
        }

        if (targets.Count == 0) return removed;

        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("ids");
            writer.WriteStartArray();
            foreach (var id in targets) writer.WriteStringValue(id);
            writer.WriteEndArray();
            writer.WriteEndObject();
        });

        await ExecuteAgainstCollection(space.Container.Value, async (collectionId, token) =>
        {
            using var request = ChromaHttp.JsonRequest(HttpMethod.Post, ItemPath(collectionId, "delete"), body);
            using var response = await getHttp().Send(request, RetryScope.Safe, ct: token).ConfigureAwait(false);
            return 0;
        }, allowMissingCollection: true, ct).ConfigureAwait(false);

        return removed;
    }

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        => NearestCore(request, null, space, ct);

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, JsonObject filter, VectorSpace space, CancellationToken ct)
        => NearestCore(request, filter, space, ct);

    public Task<long?> Clear(VectorSpace space, CancellationToken ct)
        => ClearCore(space, null, ct);

    public Task<long?> Clear(VectorSpace space, JsonObject scope, CancellationToken ct)
        => ClearCore(space, scope, ct);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _shapeGate.Dispose();
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private async Task<IReadOnlyList<NativeHit>> NearestCore(
        NearestRequest request,
        JsonObject? filter,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(space);

        var combinedWhere = ChromaFilterSpelling.CombineWithScope(filter, space.ScopeIdentity);
        var hits = await ExecuteAgainstCollection<IReadOnlyList<NativeHit>>(space.Container.Value, async (collectionId, token) =>
        {
            var count = await CountCollection(collectionId, token).ConfigureAwait(false);
            if (count == 0) return Array.Empty<NativeHit>();

            var limit = Math.Min(count, request.Candidates);
            var body = Json(writer =>
            {
                writer.WriteStartObject();
                writer.WritePropertyName("query_embeddings");
                writer.WriteStartArray();
                writer.WriteStartArray();
                foreach (var value in request.Embedding.Span) writer.WriteNumberValue(value);
                writer.WriteEndArray();
                writer.WriteEndArray();
                writer.WriteNumber("n_results", limit);
                if (combinedWhere is not null)
                {
                    writer.WritePropertyName("where");
                    combinedWhere.WriteTo(writer);
                }
                writer.WritePropertyName("include");
                writer.WriteStartArray();
                writer.WriteStringValue("metadatas");
                writer.WriteStringValue("distances");
                writer.WriteEndArray();
                writer.WriteEndObject();
            });

            using var httpRequest = ChromaHttp.JsonRequest(HttpMethod.Post, ItemPath(collectionId, "query"), body);
            using var response = await getHttp().Send(httpRequest, RetryScope.Safe, ct: token).ConfigureAwait(false);
            using var document = await ChromaHttp.ReadJson(response, token).ConfigureAwait(false);
            var root = document?.RootElement
                ?? throw new InvalidOperationException("Chroma returned no JSON result for vector query.");
            if (!root.TryGetProperty("ids", out var idsProp) || idsProp.ValueKind != JsonValueKind.Array || idsProp.GetArrayLength() != 1 ||
                !root.TryGetProperty("distances", out var distProp) || distProp.ValueKind != JsonValueKind.Array || distProp.GetArrayLength() != 1)
            {
                throw new InvalidOperationException("Chroma vector query returned an invalid result shape.");
            }

            var points = idsProp[0];
            var distances = distProp[0];
            var metadatas = root.TryGetProperty("metadatas", out var storedMetadatas) &&
                storedMetadatas.ValueKind == JsonValueKind.Array && storedMetadatas.GetArrayLength() == 1
                ? storedMetadatas[0]
                : default;

            if (points.ValueKind != JsonValueKind.Array || distances.ValueKind != JsonValueKind.Array ||
                points.GetArrayLength() != distances.GetArrayLength())
            {
                throw new InvalidOperationException("Chroma vector query returned misaligned results.");
            }

            var output = new List<NativeHit>(points.GetArrayLength());
            var index = 0;
            foreach (var idProp in points.EnumerateArray())
            {
                var storageId = idProp.GetString()
                    ?? throw new InvalidOperationException("Chroma query returned a blank storage identity.");
                var metadata = metadatas.ValueKind == JsonValueKind.Array && index < metadatas.GetArrayLength()
                    ? metadatas[index]
                    : default;

                if (metadata.ValueKind != JsonValueKind.Object ||
                    !metadata.TryGetProperty(Infrastructure.Constants.Wire.Id, out var originalProp) ||
                    originalProp.GetString() is not { } logicalKey)
                {
                    throw new InvalidOperationException("Chroma query returned a point without its Koan identity metadata.");
                }

                var rawDistance = distances[index].GetDouble();
                var payload = metadata.TryGetProperty(Infrastructure.Constants.Wire.Metadata, out var stored) &&
                    stored.ValueKind == JsonValueKind.String
                    ? VectorMetadata.FromJson(stored.GetString())
                    : null;

                output.Add(new NativeHit(new StorageId(storageId, logicalKey), rawDistance, payload));
                index++;
            }

            return output;
        }, allowMissingCollection: true, ct).ConfigureAwait(false);

        return hits ?? Array.Empty<NativeHit>();
    }

    private async Task<long?> ClearCore(VectorSpace space, JsonObject? scopeFilter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        var where = ChromaFilterSpelling.BuildClearWhere(scopeFilter, space.ScopeIdentity);
        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("where");
            where.WriteTo(writer);
            writer.WriteEndObject();
        });

        var result = await ExecuteAgainstCollection<long?>(space.Container.Value, async (collectionId, token) =>
        {
            using var request = ChromaHttp.JsonRequest(HttpMethod.Post, ItemPath(collectionId, "delete"), body);
            using var response = await getHttp().Send(request, RetryScope.Safe, ct: token).ConfigureAwait(false);
            return null;
        }, allowMissingCollection: true, ct).ConfigureAwait(false);

        return result;
    }

    private async Task<int> CountCollection(string collectionId, CancellationToken ct)
    {
        using var request = ChromaHttp.JsonRequest(HttpMethod.Get, ItemPath(collectionId, "count"), null);
        using var response = await getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        using var document = await ChromaHttp.ReadJson(response, ct).ConfigureAwait(false);
        var root = document?.RootElement
            ?? throw new InvalidOperationException("Chroma returned no collection count.");
        if (root.ValueKind != JsonValueKind.Number)
            throw new InvalidOperationException("Chroma returned an invalid collection count.");

        var count = root.GetInt64();
        return count < 0 || count > int.MaxValue
            ? throw new InvalidOperationException($"Chroma reported an out-of-range collection count {count}.")
            : (int)count;
    }

    private async Task<T?> ExecuteAgainstCollection<T>(
        string collection,
        Func<string, CancellationToken, Task<T>> operation,
        bool allowMissingCollection,
        CancellationToken ct)
    {
        ThrowIfDisposed();
        var id = await ResolveCollectionId(collection, allowMissingCollection, ct).ConfigureAwait(false);
        if (id is null) return default;

        try
        {
            return await operation(id, ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            _collectionIds.TryRemove(collection, out _);
            id = await ResolveCollectionId(collection, allowMissingCollection, ct).ConfigureAwait(false);
            if (id is null) return default;
            return await operation(id, ct).ConfigureAwait(false);
        }
    }

    private async Task<string?> ResolveCollectionId(string collection, bool allowMissing, CancellationToken ct)
    {
        if (_collectionIds.TryGetValue(collection, out var cached)) return cached;

        await _shapeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_collectionIds.TryGetValue(collection, out var cachedTwice)) return cachedTwice;

            using var request = ChromaHttp.JsonRequest(HttpMethod.Get, CollectionPath(collection), null);
            HttpResponseMessage response;
            try
            {
                response = await getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
            }
            catch (AdapterFailureException ex) when (allowMissing && ex.Kind == AdapterFailureKind.NotFound)
            {
                return null;
            }

            using (response)
            {
                using var document = await ChromaHttp.ReadJson(response, ct).ConfigureAwait(false);
                var root = document?.RootElement
                    ?? throw new InvalidOperationException($"Chroma returned no description for collection '{collection}'.");
                if (!root.TryGetProperty("id", out var idProp) ||
                    idProp.ValueKind != JsonValueKind.String ||
                    idProp.GetString() is not { Length: > 0 } id)
                {
                    throw new InvalidOperationException($"Chroma collection '{collection}' returned no collection id.");
                }

                _collectionIds[collection] = id;
                return id;
            }
        }
        finally
        {
            _shapeGate.Release();
        }
    }

    private NativeShape ParseCollectionShape(string collection, JsonElement root)
    {
        if (root.TryGetProperty("id", out var idProp) &&
            idProp.ValueKind == JsonValueKind.String &&
            idProp.GetString() is { Length: > 0 } id)
        {
            _collectionIds[collection] = id;
        }

        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("metadata", out var metadata) &&
            metadata.ValueKind == JsonValueKind.Object &&
            metadata.TryGetProperty(Infrastructure.Constants.Wire.CollectionModel, out var modelProp) &&
            modelProp.ValueKind == JsonValueKind.String &&
            modelProp.GetString() is { } modelValue)
        {
            details[Infrastructure.Constants.Wire.CollectionModel] = modelValue;
        }

        if (!root.TryGetProperty("configuration_json", out var configuration) ||
            configuration.ValueKind != JsonValueKind.Object ||
            !configuration.TryGetProperty("hnsw", out var hnsw) ||
            hnsw.ValueKind != JsonValueKind.Object ||
            !hnsw.TryGetProperty("space", out var spaceProp))
        {
            details[SpaceMissingKey] = "true";
            return new NativeShape(0, null, "absent", details);
        }

        var rawMetric = spaceProp.GetString();
        VectorMetric? metric = rawMetric?.ToLowerInvariant() switch
        {
            "cosine" => VectorMetric.Cosine,
            "l2" => VectorMetric.Euclidean,
            "ip" => VectorMetric.DotProduct,
            _ => null
        };

        var dimensions = 0;
        if (root.TryGetProperty("dimension", out var dimProp) && dimProp.ValueKind == JsonValueKind.Number && dimProp.TryGetInt32(out var d))
        {
            dimensions = d;
        }
        else
        {
            details[DimensionUnpinnedKey] = "true";
        }

        return new NativeShape(dimensions, metric, rawMetric, details);
    }

    private static StoredVector ReadPoint(
        string storageId,
        JsonElement metadata,
        JsonElement vector,
        VectorSpacePlan plan,
        bool withEmbedding)
    {
        string? logicalKey = null;
        DataObject? payload = null;
        if (metadata.ValueKind == JsonValueKind.Object)
        {
            if (metadata.TryGetProperty(Infrastructure.Constants.Wire.Id, out var storedKey) &&
                storedKey.ValueKind == JsonValueKind.String)
            {
                logicalKey = storedKey.GetString();
            }

            if (metadata.TryGetProperty(Infrastructure.Constants.Wire.Metadata, out var stored) &&
                stored.ValueKind == JsonValueKind.String)
            {
                payload = VectorMetadata.FromJson(stored.GetString());
            }
        }

        logicalKey ??= storageId;

        ReadOnlyMemory<float> embedding = ReadOnlyMemory<float>.Empty;
        if (withEmbedding)
        {
            if (vector.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException($"Chroma point '{logicalKey}' has no embedding.");

            var values = vector.EnumerateArray().Select(static value => value.GetSingle()).ToArray();
            if (values.Length != plan.Dimensions)
                throw new InvalidOperationException(
                    $"Chroma point '{logicalKey}' has {values.Length} dimensions; expected {plan.Dimensions}.");
            embedding = values;
        }

        return new StoredVector(new StorageId(storageId, logicalKey), embedding, payload);
    }

    private static void WriteCollection(Utf8JsonWriter writer, string collection, VectorSpacePlan plan)
    {
        writer.WriteStartObject();
        writer.WriteString("name", collection);
        writer.WriteBoolean("get_or_create", false);
        writer.WritePropertyName("configuration");
        writer.WriteStartObject();
        writer.WritePropertyName("hnsw");
        writer.WriteStartObject();
        writer.WriteString("space", Distance(plan.Metric));
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WritePropertyName("metadata");
        writer.WriteStartObject();
        writer.WriteString(Infrastructure.Constants.Wire.CollectionSpace, plan.Name);
        if (plan.Model is not null)
            writer.WriteString(Infrastructure.Constants.Wire.CollectionModel, plan.Model);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static string Distance(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "cosine",
        VectorMetric.Euclidean => "l2",
        VectorMetric.DotProduct => "ip",
        _ => throw new NotSupportedException($"Chroma does not support metric '{metric}'.")
    };

    private string CollectionPath(string collection) =>
        $"{_basePath}/collections/{Escape(collection)}";

    private string ItemPath(string collectionId, string operation) =>
        $"{_basePath}/collections/{Escape(collectionId)}/{operation}";

    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        return buffer.WrittenSpan.ToArray();
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);
}
