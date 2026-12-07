using System.Buffers;
using System.Globalization;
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

namespace Koan.Data.Vector.Connector.Qdrant;

internal static class QdrantHttp
{
    private static readonly MediaTypeHeaderValue JsonMediaType = new("application/json");

    internal static readonly FailureMap Failures = new FailureMap(
            ("400", AdapterFailureKind.InvalidRequest),
            ("401", AdapterFailureKind.Unauthenticated),
            ("403", AdapterFailureKind.Forbidden),
            ("404", AdapterFailureKind.NotFound),
            ("408", AdapterFailureKind.Timeout),
            ("409", AdapterFailureKind.Conflict),
            ("422", AdapterFailureKind.InvalidRequest),
            ("429", AdapterFailureKind.RateLimited),
            ("500", AdapterFailureKind.Transient),
            ("502", AdapterFailureKind.Transient),
            ("503", AdapterFailureKind.Overloaded),
            ("504", AdapterFailureKind.Timeout))
        .For<HttpRequestException>(AdapterFailureKind.Unreachable)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    internal static HttpProfile CreateProfile(QdrantOptions options) => new()
    {
        Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
        MaxResponseBytes = options.MaxResponseBytes,
        CredentialHeader = Infrastructure.Constants.ApiKeyHeader,
        SecretHeaders = [Infrastructure.Constants.ApiKeyHeader],
        Failures = Failures,
        ReadCodes = ReadErrorCodes
    };

    internal static IEnumerable<string> ReadErrorCodes(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) yield break;
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(body); }
        catch (JsonException) { yield break; }

        if (parsed is JsonObject obj &&
            obj["status"] is JsonObject status &&
            status["error"]?.GetValue<string>() is { Length: > 0 } error)
        {
            yield return error;
        }
    }

    internal static HttpRequestMessage JsonRequest(HttpMethod method, string relativePath, byte[]? body)
    {
        var request = new HttpRequestMessage(method, relativePath);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = JsonMediaType;
        }
        return request;
    }
}

internal sealed class QdrantStore<TKey>(Func<AdapterHttp> getHttp) :
    IVectorStore<TKey>,
    IVectorSpaceShape,
    IFilteredNearest<JsonObject>,
    IDisposable
    where TKey : notnull
{
    private int _disposed;

    public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;

    public FilterSupport Support => QdrantFilterSpelling.Instance.Support;
    public JsonObject And(IReadOnlyList<JsonObject> operands) => QdrantFilterSpelling.Instance.And(operands);
    public JsonObject Or(IReadOnlyList<JsonObject> operands) => QdrantFilterSpelling.Instance.Or(operands);
    public JsonObject Not(JsonObject operand) => QdrantFilterSpelling.Instance.Not(operand);
    public JsonObject Eq(FilterField field, object? value, bool ignoreCase) => QdrantFilterSpelling.Instance.Eq(field, value, ignoreCase);
    public JsonObject Ne(FilterField field, object? value, bool ignoreCase) => QdrantFilterSpelling.Instance.Ne(field, value, ignoreCase);
    public JsonObject Gt(FilterField field, object? value) => QdrantFilterSpelling.Instance.Gt(field, value);
    public JsonObject Gte(FilterField field, object? value) => QdrantFilterSpelling.Instance.Gte(field, value);
    public JsonObject Lt(FilterField field, object? value) => QdrantFilterSpelling.Instance.Lt(field, value);
    public JsonObject Lte(FilterField field, object? value) => QdrantFilterSpelling.Instance.Lte(field, value);
    public JsonObject In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => QdrantFilterSpelling.Instance.In(field, values, ignoreCase);
    public JsonObject Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => QdrantFilterSpelling.Instance.Nin(field, values, ignoreCase);
    public JsonObject Has(FilterField field, object? value, bool ignoreCase) => QdrantFilterSpelling.Instance.Has(field, value, ignoreCase);
    public JsonObject HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => QdrantFilterSpelling.Instance.HasAny(field, values, ignoreCase);
    public JsonObject HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => QdrantFilterSpelling.Instance.HasAll(field, values, ignoreCase);
    public JsonObject HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => QdrantFilterSpelling.Instance.HasNone(field, values, ignoreCase);
    public JsonObject Size(FilterField field, int size) => QdrantFilterSpelling.Instance.Size(field, size);
    public JsonObject Exists(FilterField field, bool exists) => QdrantFilterSpelling.Instance.Exists(field, exists);

    public async Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        var http = getHttp();
        using var request = QdrantHttp.JsonRequest(HttpMethod.Get, $"collections/{Escape(space.Container.Value)}", null);
        HttpResponseMessage response;
        try
        {
            response = await http.Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return null;
        }

        using (response)
        {
            using var document = await ReadJson(response, ct).ConfigureAwait(false);
            var root = document?.RootElement
                ?? throw new InvalidOperationException($"Qdrant returned no description for collection '{space.Container.Value}'.");
            if (!root.TryGetProperty("result", out var result) ||
                !result.TryGetProperty("config", out var config) ||
                !config.TryGetProperty("params", out var parameters) ||
                !parameters.TryGetProperty("vectors", out var vectors) ||
                vectors.ValueKind != JsonValueKind.Object ||
                !vectors.TryGetProperty(space.Plan.Name, out var slot) ||
                !slot.TryGetProperty("size", out var size) ||
                !slot.TryGetProperty("distance", out var distance))
            {
                return new NativeShape(0, null, "absent", new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["slot_missing"] = "true"
                });
            }

            var rawMetric = distance.GetString();
            VectorMetric? metric = rawMetric?.ToUpperInvariant() switch
            {
                "COSINE" => VectorMetric.Cosine,
                "EUCLID" => VectorMetric.Euclidean,
                "DOT" => VectorMetric.DotProduct,
                _ => null
            };
            Dictionary<string, string>? details = null;
            if (result.TryGetProperty("metadata", out var metadata) &&
                metadata.ValueKind == JsonValueKind.Object &&
                metadata.TryGetProperty(Infrastructure.Constants.Wire.CollectionModel, out var model) &&
                model.GetString() is { } modelValue)
            {
                details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Infrastructure.Constants.Wire.CollectionModel] = modelValue
                };
            }

            return new NativeShape(size.GetInt32(), metric, rawMetric, details);
        }
    }

    public async Task Create(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        var http = getHttp();
        var body = Json(writer => WriteCollection(writer, space.Plan));
        using var request = QdrantHttp.JsonRequest(HttpMethod.Put, $"collections/{Escape(space.Container.Value)}", body);
        try
        {
            using var response = await http.Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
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
        if (found.Details is not null && found.Details.ContainsKey("slot_missing"))
        {
            mismatches.Add(new ShapeMismatch("VectorSlot", space.Plan.Name, "absent"));
            return mismatches;
        }

        if (found.Dimensions != space.Plan.Dimensions)
            mismatches.Add(new ShapeMismatch(
                "Dimensions",
                space.Plan.Dimensions.ToString(CultureInfo.InvariantCulture),
                found.Dimensions.ToString(CultureInfo.InvariantCulture)));

        if (found.Metric != space.Plan.Metric)
            mismatches.Add(new ShapeMismatch(
                "Metric",
                space.Plan.Metric.ToString(),
                found.Metric?.ToString() ?? found.RawMetric ?? "unknown"));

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

        var body = Json(writer => WriteUpsert(writer, batch.Items, space));
        var wait = space.Plan.Visibility == VectorVisibility.Session ? "true" : "false";
        using var request = QdrantHttp.JsonRequest(
            HttpMethod.Put,
            $"collections/{Escape(space.Container.Value)}/points?wait={wait}",
            body);
        using var response = await getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        using var document = await ReadJson(response, ct).ConfigureAwait(false);
        if (space.Plan.Visibility == VectorVisibility.Session)
            RequireCompleted(document, "point save");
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

        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("ids");
            WriteIds(writer, ids);
            writer.WriteBoolean("with_payload", true);
            writer.WriteBoolean("with_vector", withEmbedding);
            writer.WriteEndObject();
        });

        using var request = QdrantHttp.JsonRequest(
            HttpMethod.Post,
            $"collections/{Escape(space.Container.Value)}/points",
            body);

        HttpResponseMessage response;
        try
        {
            response = await getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return output;
        }

        using (response)
        {
            using var document = await ReadJson(response, ct).ConfigureAwait(false);
            var points = Result(document);
            if (points.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Qdrant point retrieval returned an invalid result shape.");

            var byStorageId = new Dictionary<string, StoredVector>(StringComparer.Ordinal);
            foreach (var item in points.EnumerateArray())
            {
                var storageId = ResponseId(item.GetProperty("id"));
                byStorageId[storageId] = ReadPoint(item, storageId, space.Plan, withEmbedding);
            }

            for (var i = 0; i < ids.Count; i++)
            {
                if (byStorageId.TryGetValue(ids[i].Value, out var stored))
                    output[i] = new StoredVector(ids[i], stored.Embedding, VectorMetadata.Clone(stored.Metadata));
            }

            return output;
        }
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
        var targets = new List<StorageId>(ids.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i++)
        {
            if (existing[i] is not null)
            {
                removed[i] = true;
                if (seen.Add(ids[i].Value))
                    targets.Add(ids[i]);
            }
        }

        if (targets.Count == 0) return removed;

        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("points");
            WriteIds(writer, targets);
            writer.WriteEndObject();
        });
        var wait = space.Plan.Visibility == VectorVisibility.Session ? "true" : "false";
        using var request = QdrantHttp.JsonRequest(
            HttpMethod.Post,
            $"collections/{Escape(space.Container.Value)}/points/delete?wait={wait}",
            body);
        using var response = await getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        using var document = await ReadJson(response, ct).ConfigureAwait(false);
        if (space.Plan.Visibility == VectorVisibility.Session)
            RequireCompleted(document, "point delete");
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

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private async Task<IReadOnlyList<NativeHit>> NearestCore(
        NearestRequest request,
        JsonObject? filter,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(space);

        var combinedFilter = CombineWithScope(filter, space.ScopeIdentity);
        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("query");
            writer.WriteStartArray();
            foreach (var value in request.Embedding.Span) writer.WriteNumberValue(value);
            writer.WriteEndArray();
            writer.WriteString("using", space.Plan.Name);
            writer.WriteNumber("limit", request.Candidates);
            writer.WriteBoolean("with_payload", true);
            writer.WriteBoolean("with_vector", false);
            writer.WritePropertyName("params");
            writer.WriteStartObject();
            writer.WriteBoolean("exact", false);
            writer.WriteEndObject();
            if (combinedFilter is not null)
            {
                writer.WritePropertyName("filter");
                combinedFilter.WriteTo(writer);
            }
            writer.WriteEndObject();
        });

        using var httpRequest = QdrantHttp.JsonRequest(
            HttpMethod.Post,
            $"collections/{Escape(space.Container.Value)}/points/query",
            body);

        HttpResponseMessage response;
        try
        {
            response = await getHttp().Send(httpRequest, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return Array.Empty<NativeHit>();
        }

        using (response)
        {
            using var document = await ReadJson(response, ct).ConfigureAwait(false);
            var result = Result(document);
            if (!result.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Qdrant vector query returned an invalid result shape.");

            var hits = new List<NativeHit>(points.GetArrayLength());
            foreach (var point in points.EnumerateArray())
            {
                var storageId = ResponseId(point.GetProperty("id"));
                if (!point.TryGetProperty("payload", out var payload) ||
                    !payload.TryGetProperty(Infrastructure.Constants.Wire.Id, out var original) ||
                    original.GetString() is not { } logicalKey)
                {
                    throw new InvalidOperationException("Qdrant query returned a point without its Koan identity payload.");
                }

                var rawScore = point.GetProperty("score").GetDouble();
                var metadata = payload.TryGetProperty(Infrastructure.Constants.Wire.Metadata, out var stored)
                    ? VectorMetadata.FromJson(stored.GetRawText())
                    : null;
                hits.Add(new NativeHit(new StorageId(storageId, logicalKey), rawScore, metadata));
            }

            return hits;
        }
    }

    private async Task<long?> ClearCore(VectorSpace space, JsonObject? scopeFilter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);

        var combinedFilter = CombineWithScope(scopeFilter, space.ScopeIdentity)
            ?? new JsonObject { ["must"] = new JsonArray() };
        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("filter");
            combinedFilter.WriteTo(writer);
            writer.WriteEndObject();
        });

        var wait = space.Plan.Visibility == VectorVisibility.Session ? "true" : "false";
        using var request = QdrantHttp.JsonRequest(
            HttpMethod.Post,
            $"collections/{Escape(space.Container.Value)}/points/delete?wait={wait}",
            body);

        HttpResponseMessage response;
        try
        {
            response = await getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return 0L;
        }

        using (response)
        {
            using var document = await ReadJson(response, ct).ConfigureAwait(false);
            if (space.Plan.Visibility == VectorVisibility.Session)
                RequireCompleted(document, "space clear");
            return null;
        }
    }

    private static JsonObject? CombineWithScope(JsonObject? filter, string scopeIdentity)
    {
        var hasScope = !string.IsNullOrEmpty(scopeIdentity);
        if (filter is null && !hasScope)
            return null;

        if (filter is null)
            return new JsonObject { ["must"] = new JsonArray(QdrantFilterSpelling.MatchScope(scopeIdentity)) };

        if (!hasScope)
        {
            return IsFilterEnvelope(filter)
                ? filter
                : new JsonObject { ["must"] = new JsonArray(filter.DeepClone()) };
        }

        return new JsonObject
        {
            ["must"] = new JsonArray(filter.DeepClone(), QdrantFilterSpelling.MatchScope(scopeIdentity))
        };
    }

    private static bool IsFilterEnvelope(JsonObject node) =>
        node.ContainsKey("must") || node.ContainsKey("should") || node.ContainsKey("min_should") || node.ContainsKey("must_not");

    private static void WriteCollection(Utf8JsonWriter writer, VectorSpacePlan plan)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("vectors");
        writer.WriteStartObject();
        writer.WritePropertyName(plan.Name);
        writer.WriteStartObject();
        writer.WriteNumber("size", plan.Dimensions);
        writer.WriteString("distance", Distance(plan.Metric));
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

    private static void WriteUpsert(Utf8JsonWriter writer, IReadOnlyList<VectorWriteItem> items, VectorSpace space)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("points");
        writer.WriteStartArray();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            writer.WriteStartObject();
            writer.WriteString("id", item.Id.Value);
            writer.WritePropertyName("vector");
            writer.WriteStartObject();
            writer.WritePropertyName(space.Plan.Name);
            writer.WriteStartArray();
            foreach (var value in item.Embedding.Span) writer.WriteNumberValue(value);
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WritePropertyName("payload");
            writer.WriteStartObject();
            writer.WriteString(Infrastructure.Constants.Wire.Id, item.Id.LogicalKey);
            writer.WriteString(Infrastructure.Constants.Wire.Scope, space.ScopeIdentity);
            writer.WriteNumber(Infrastructure.Constants.Wire.Norm, Norm(item.Embedding.Span));
            var metadataJson = VectorMetadata.ToJson(item.Metadata);
            if (metadataJson is not null)
            {
                writer.WritePropertyName(Infrastructure.Constants.Wire.Metadata);
                writer.WriteRawValue(metadataJson);
            }
            if (item.Metadata is not null)
            {
                writer.WritePropertyName(Infrastructure.Constants.Wire.Index);
                QdrantFilterSpelling.WriteIndex(writer, item.Metadata);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static StoredVector ReadPoint(
        JsonElement point,
        string storageId,
        VectorSpacePlan plan,
        bool withEmbedding)
    {
        if (!point.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Qdrant point '{storageId}' has no Koan payload.");

        var logicalKey = payload.TryGetProperty(Infrastructure.Constants.Wire.Id, out var idProp)
            && idProp.GetString() is { } logical
            ? logical
            : storageId;

        ReadOnlyMemory<float> embedding = ReadOnlyMemory<float>.Empty;
        if (withEmbedding)
        {
            if (!point.TryGetProperty("vector", out var vectors) ||
                !vectors.TryGetProperty(plan.Name, out var vector) ||
                vector.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException($"Qdrant point '{logicalKey}' has no vector for space '{plan.Name}'.");
            }

            var values = vector.EnumerateArray().Select(static value => value.GetSingle()).ToArray();
            if (values.Length != plan.Dimensions)
                throw new InvalidOperationException(
                    $"Qdrant point '{logicalKey}' has {values.Length} dimensions; expected {plan.Dimensions}.");

            if (plan.Metric == VectorMetric.Cosine &&
                payload.TryGetProperty(Infrastructure.Constants.Wire.Norm, out var norm))
            {
                var scale = norm.GetSingle();
                for (var index = 0; index < values.Length; index++) values[index] *= scale;
            }

            embedding = values;
        }

        var metadata = payload.TryGetProperty(Infrastructure.Constants.Wire.Metadata, out var stored)
            ? VectorMetadata.FromJson(stored.GetRawText())
            : null;
        return new StoredVector(new StorageId(storageId, logicalKey), embedding, metadata);
    }

    private static async Task<JsonDocument?> ReadJson(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength == 0)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (stream.CanSeek && stream.Length == 0)
            return null;

        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    private static string Distance(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "Cosine",
        VectorMetric.Euclidean => "Euclid",
        VectorMetric.DotProduct => "Dot",
        _ => throw new NotSupportedException($"Qdrant does not support metric '{metric}'.")
    };

    private static double Norm(ReadOnlySpan<float> embedding)
    {
        double squared = 0d;
        foreach (var value in embedding) squared += value * (double)value;
        return Math.Sqrt(squared);
    }

    private static JsonElement Result(JsonDocument? document)
    {
        var root = document?.RootElement
            ?? throw new InvalidOperationException("Qdrant returned no JSON result.");
        return root.TryGetProperty("result", out var result)
            ? result
            : throw new InvalidOperationException("Qdrant returned JSON without a result value.");
    }

    private static void RequireCompleted(JsonDocument? document, string operation)
    {
        var result = Result(document);
        if (!result.TryGetProperty("status", out var status) ||
            !string.Equals(status.GetString(), "completed", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Qdrant {operation} did not confirm completed visibility for the awaited mutation.");
        }
    }

    private static string ResponseId(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.String => Guid.TryParse(id.GetString(), out var guid)
            ? guid.ToString("D")
            : id.GetString()!,
        JsonValueKind.Number => id.GetUInt64().ToString(CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException("Qdrant returned an unsupported point identity shape.")
    };

    private static void WriteIds(Utf8JsonWriter writer, IReadOnlyList<StorageId> ids)
    {
        writer.WriteStartArray();
        for (var i = 0; i < ids.Count; i++) writer.WriteStringValue(ids[i].Value);
        writer.WriteEndArray();
    }

    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        return buffer.WrittenSpan.ToArray();
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);
}
