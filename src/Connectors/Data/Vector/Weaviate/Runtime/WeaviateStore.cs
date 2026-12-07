using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Tools;

namespace Koan.Data.Vector.Connector.Weaviate;

internal static class WeaviateHttp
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
            ("504", AdapterFailureKind.Timeout))
        .For<HttpRequestException>(AdapterFailureKind.Unreachable)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    internal static HttpProfile CreateProfile(WeaviateOptions options) => new()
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
                root.TryGetProperty("code", out var code))
            {
                if (code.ValueKind == JsonValueKind.Number && code.TryGetInt64(out var numeric))
                    yield return numeric.ToString(CultureInfo.InvariantCulture);
                else if (code.ValueKind == JsonValueKind.String && code.GetString() is { Length: > 0 } text)
                    yield return text;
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

internal sealed class WeaviateStore<TKey>(
    Func<AdapterHttp> getHttp,
    WeaviateOptions options,
    TimeProvider time) :
    IVectorStore<TKey>,
    IVectorSpaceShape,
    IFilteredNearest<string>,
    IVisibilityBarrier,
    IDisposable
    where TKey : notnull
{
    private const string ContractMismatchKey = "contract_mismatch";
    private const string VectorizerMismatchKey = "vectorizer_mismatch";
    private const string SchemaMissingKey = "schema_missing";
    private int _disposed;

    public TimeSpan MaxWait { get; } = TimeSpan.FromSeconds(options.VisibilityTimeoutSeconds);

    public double ToCanonical(VectorMetric metric, double nativeScore) => metric switch
    {
        VectorMetric.Cosine => 1d - nativeScore,
        VectorMetric.Euclidean => Math.Sqrt(Math.Max(0d, nativeScore)),
        VectorMetric.DotProduct => -nativeScore,
        _ => throw new NotSupportedException($"Weaviate does not support metric '{metric}'.")
    };

    public FilterSupport Support => WeaviateFilterSpelling.Instance.Support;
    public string And(IReadOnlyList<string> operands) => WeaviateFilterSpelling.Instance.And(operands);
    public string Or(IReadOnlyList<string> operands) => WeaviateFilterSpelling.Instance.Or(operands);
    public string Not(string operand) => WeaviateFilterSpelling.Instance.Not(operand);
    public string Eq(FilterField field, object? value, bool ignoreCase) => WeaviateFilterSpelling.Instance.Eq(field, value, ignoreCase);
    public string Ne(FilterField field, object? value, bool ignoreCase) => WeaviateFilterSpelling.Instance.Ne(field, value, ignoreCase);
    public string In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => WeaviateFilterSpelling.Instance.In(field, values, ignoreCase);
    public string Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => WeaviateFilterSpelling.Instance.Nin(field, values, ignoreCase);
    public string Has(FilterField field, object? value, bool ignoreCase) => WeaviateFilterSpelling.Instance.Has(field, value, ignoreCase);
    public string HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => WeaviateFilterSpelling.Instance.HasAny(field, values, ignoreCase);
    public string HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => WeaviateFilterSpelling.Instance.HasAll(field, values, ignoreCase);
    public string HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => WeaviateFilterSpelling.Instance.HasNone(field, values, ignoreCase);
    public string Size(FilterField field, int size) => WeaviateFilterSpelling.Instance.Size(field, size);
    public string Exists(FilterField field, bool exists) => WeaviateFilterSpelling.Instance.Exists(field, exists);

    public async Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();

        var collection = ClassName(space);
        using var request = WeaviateHttp.JsonRequest(HttpMethod.Get, $"v1/schema/{Escape(collection)}", null);
        HttpResponseMessage response;
        try
        {
            response = await getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return null;
        }

        using (response)
        {
            using var document = await WeaviateHttp.ReadJson(response, ct).ConfigureAwait(false);
            var root = document?.RootElement
                ?? throw new InvalidOperationException($"Weaviate returned no description for collection '{collection}'.");
            return ParseShape(root, space.Plan);
        }
    }

    public async Task Create(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();

        var collection = ClassName(space);
        var body = Json(writer => WriteCollection(writer, collection, space.Plan));
        using var request = WeaviateHttp.JsonRequest(HttpMethod.Post, "v1/schema", body);
        try
        {
            using var _ = await getHttp().Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.Conflict || ex.NativeCode == "422")
        {
        }
    }

    public IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(found);
        var mismatches = new List<ShapeMismatch>();

        if (found.Dimensions != space.Plan.Dimensions)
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

        if (found.Details is not null)
        {
            if (found.Details.TryGetValue(ContractMismatchKey, out var actualContract))
                mismatches.Add(new ShapeMismatch("Contract", ContractMarker(space.Plan), actualContract));
            if (found.Details.TryGetValue(VectorizerMismatchKey, out var vectorizer))
                mismatches.Add(new ShapeMismatch("Vectorizer", "none", vectorizer));
            if (found.Details.TryGetValue(SchemaMissingKey, out var missing))
                mismatches.Add(new ShapeMismatch("Schema", "Koan Weaviate schema", $"missing:{missing}"));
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

        var collection = ClassName(space);
        var http = getHttp();

        foreach (var storageId in orderedKeys)
        {
            var item = deduplicated[storageId];
            var metadataJson = VectorMetadata.ToJson(item.Metadata);
            var encodedMetadata = metadataJson is null
                ? null
                : Convert.ToBase64String(Encoding.UTF8.GetBytes(metadataJson));
            var terms = WeaviateFilterSpelling.Project(item.Metadata, space.ScopeIdentity);
            var body = Json(writer => WriteObject(
                writer, collection, item.Id, item.Embedding, encodedMetadata, terms));

            try
            {
                using var createRequest = WeaviateHttp.JsonRequest(
                    HttpMethod.Post, "v1/objects?consistency_level=ALL", body);
                using var _ = await http.Send(createRequest, RetryScope.Never, ct: ct).ConfigureAwait(false);
            }
            catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.Conflict || ex.NativeCode == "422")
            {
                using var replaceRequest = WeaviateHttp.JsonRequest(
                    HttpMethod.Put,
                    $"v1/objects/{Escape(collection)}/{Escape(storageId)}?consistency_level=ALL",
                    body);
                using var _ = await http.Send(replaceRequest, RetryScope.Safe, ct: ct).ConfigureAwait(false);
            }
        }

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
        ThrowIfDisposed();

        var output = new StoredVector?[ids.Count];
        if (ids.Count == 0) return output;

        var unique = new List<StorageId>(ids.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i++)
        {
            if (seen.Add(ids[i].Value))
                unique.Add(ids[i]);
        }

        var collection = ClassName(space);
        var http = getHttp();
        var found = new Dictionary<string, StoredVector>(unique.Count, StringComparer.Ordinal);

        foreach (var id in unique)
        {
            var path = withEmbedding
                ? $"v1/objects/{Escape(collection)}/{Escape(id.Value)}?include=vector&consistency_level=ALL"
                : $"v1/objects/{Escape(collection)}/{Escape(id.Value)}?consistency_level=ALL";
            using var request = WeaviateHttp.JsonRequest(HttpMethod.Get, path, null);
            HttpResponseMessage response;
            try
            {
                response = await http.Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
            }
            catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
            {
                continue;
            }

            using (response)
            {
                using var document = await WeaviateHttp.ReadJson(response, ct).ConfigureAwait(false);
                var root = document?.RootElement
                    ?? throw new InvalidOperationException("Weaviate point retrieval returned no JSON object.");
                if (!root.TryGetProperty("properties", out var properties) ||
                    !properties.TryGetProperty(Infrastructure.Constants.Wire.Id, out var logicalProp) ||
                    logicalProp.GetString() is not { Length: > 0 } logicalKey)
                {
                    throw new InvalidOperationException("Weaviate point retrieval returned an invalid Koan identity projection.");
                }

                var embedding = withEmbedding
                    ? ReadVector(root, space.Plan.Dimensions, logicalKey)
                    : ReadOnlyMemory<float>.Empty;
                found[id.Value] = new StoredVector(
                    new StorageId(id.Value, logicalKey),
                    embedding,
                    ReadMetadata(properties));
            }
        }

        for (var i = 0; i < ids.Count; i++)
        {
            if (found.TryGetValue(ids[i].Value, out var stored))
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
        ThrowIfDisposed();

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

        var collection = ClassName(space);
        var http = getHttp();
        foreach (var target in targets)
            await DeleteObject(http, collection, target, ct).ConfigureAwait(false);

        return removed;
    }

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        => NearestCore(request, null, space, ct);

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, string filter, VectorSpace space, CancellationToken ct)
        => NearestCore(request, filter, space, ct);

    public Task<long?> Clear(VectorSpace space, CancellationToken ct)
        => ClearCore(space, null, ct);

    public Task<long?> Clear(VectorSpace space, string scope, CancellationToken ct)
        => ClearCore(space, scope, ct);

    public Task MakeVisible(VectorSpace space, IReadOnlyList<StorageId> written, bool present, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(written);
        ThrowIfDisposed();
        return WaitUntilReady(ClassName(space), ct);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }

    internal static string ClassName(VectorSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        return ClassName(space.Container.Value);
    }

    internal static string ClassName(string raw)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(raw);
        var sb = new StringBuilder(raw.Length + 2);
        foreach (var ch in raw)
            sb.Append(IsAsciiLetter(ch) || char.IsAsciiDigit(ch) || ch == '_' ? ch : '_');

        if (sb.Length == 0) return "K_Space";
        if (IsAsciiLetter(sb[0]))
        {
            sb[0] = char.ToUpperInvariant(sb[0]);
            return sb.ToString();
        }

        return sb[0] == '_' ? "K" + sb.ToString() : "K_" + sb.ToString();
    }

    private async Task<IReadOnlyList<NativeHit>> NearestCore(
        NearestRequest request,
        string? filter,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();

        var collection = ClassName(space);
        var candidates = Math.Min(request.Candidates, options.MaxSearchCandidates);
        var combinedWhere = WeaviateFilterSpelling.CombineWithScope(filter, space.ScopeIdentity);

        var args = new StringBuilder();
        args.Append("nearVector:{vector:[");
        var span = request.Embedding.Span;
        for (var i = 0; i < span.Length; i++)
        {
            if (i > 0) args.Append(',');
            args.Append(span[i].ToString("R", CultureInfo.InvariantCulture));
        }
        args.Append("]},limit:").Append(candidates.ToString(CultureInfo.InvariantCulture));
        if (combinedWhere is not null)
            args.Append(",where:").Append(combinedWhere);

        var query = $"{{Get{{{collection}({args}){{{Infrastructure.Constants.Wire.Id} {Infrastructure.Constants.Wire.Metadata} _additional{{distance id}}}}}}}}";
        using var document = await GraphQl(query, space, ct).ConfigureAwait(false);
        if (document is null) return Array.Empty<NativeHit>();

        if (!TryGetObjects(document.RootElement, collection, out var objects))
            return Array.Empty<NativeHit>();

        var output = new List<NativeHit>(objects.GetArrayLength());
        foreach (var item in objects.EnumerateArray())
        {
            if (!item.TryGetProperty(Infrastructure.Constants.Wire.Id, out var idProp) ||
                idProp.GetString() is not { Length: > 0 } logicalKey)
            {
                throw new InvalidOperationException("Weaviate query returned an invalid Koan identity projection.");
            }

            if (!item.TryGetProperty("_additional", out var additional) ||
                !additional.TryGetProperty("id", out var storageProp) ||
                storageProp.GetString() is not { Length: > 0 } storageId ||
                !additional.TryGetProperty("distance", out var distanceProp))
            {
                throw new InvalidOperationException($"Weaviate query hit '{logicalKey}' is missing identity or distance.");
            }

            var distance = distanceProp.GetDouble();
            output.Add(new NativeHit(new StorageId(storageId, logicalKey), distance, ReadMetadata(item)));
        }

        return output;
    }

    private async Task<long?> ClearCore(VectorSpace space, string? scopeFilter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();

        var collection = ClassName(space);
        var combinedWhere = WeaviateFilterSpelling.CombineWithScope(scopeFilter, space.ScopeIdentity);
        var where = combinedWhere is null ? string.Empty : ",where:" + combinedWhere;
        var limit = options.MaxClearPoints + 1;
        var query = $"{{Get{{{collection}(limit:{limit.ToString(CultureInfo.InvariantCulture)}{where}){{_additional{{id}}}}}}}}";

        using var document = await GraphQl(query, space, ct).ConfigureAwait(false);
        if (document is null) return null;

        if (!TryGetObjects(document.RootElement, collection, out var objects))
            return 0L;

        var ids = new List<string>(objects.GetArrayLength());
        foreach (var item in objects.EnumerateArray())
        {
            if (!item.TryGetProperty("_additional", out var additional) ||
                !additional.TryGetProperty("id", out var idProp) ||
                idProp.GetString() is not { Length: > 0 } id)
            {
                throw new InvalidOperationException("Weaviate returned an invalid object identity.");
            }
            ids.Add(id);
        }

        if (ids.Count == 0) return 0L;
        if (ids.Count > options.MaxClearPoints)
        {
            throw new InvalidOperationException(
                $"Weaviate clear exceeds the configured {options.MaxClearPoints} point safety bound.");
        }

        var http = getHttp();
        foreach (var id in ids)
            await DeleteObject(http, collection, id, ct).ConfigureAwait(false);

        await WaitUntilReady(collection, ct).ConfigureAwait(false);
        return ids.Count;
    }

    private async Task<JsonDocument?> GraphQl(string query, VectorSpace space, CancellationToken ct)
    {
        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("query", query);
            writer.WriteEndObject();
        });

        using var request = WeaviateHttp.JsonRequest(HttpMethod.Post, "v1/graphql", body);
        using var response = await getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        var document = await WeaviateHttp.ReadJson(response, ct).ConfigureAwait(false);
        var root = document?.RootElement
            ?? throw new InvalidOperationException("Weaviate GraphQL returned no JSON result.");

        if (root.TryGetProperty("errors", out var errors) &&
            errors.ValueKind == JsonValueKind.Array &&
            errors.GetArrayLength() > 0)
        {
            document.Dispose();
            if (await Describe(space, ct).ConfigureAwait(false) is null)
                return null;
            throw new InvalidOperationException("Weaviate GraphQL rejected the bounded vector operation.");
        }

        return document;
    }

    private static bool TryGetObjects(JsonElement root, string collection, out JsonElement objects)
    {
        objects = default;
        if (!root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("Get", out var get) ||
            get.ValueKind != JsonValueKind.Object ||
            !get.TryGetProperty(collection, out objects))
        {
            throw new InvalidOperationException("Weaviate GraphQL returned an invalid result shape.");
        }

        if (objects.ValueKind == JsonValueKind.Null) return false;
        if (objects.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Weaviate GraphQL returned an invalid result array.");
        return true;
    }

    private static async Task DeleteObject(AdapterHttp http, string collection, string storageId, CancellationToken ct)
    {
        using var request = WeaviateHttp.JsonRequest(
            HttpMethod.Delete,
            $"v1/objects/{Escape(collection)}/{Escape(storageId)}?consistency_level=ALL",
            null);
        try
        {
            using var _ = await http.Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
        }
    }

    private Task WaitUntilReady(string collection, CancellationToken ct) =>
        VectorVisibilityPoll.WaitUntil(
            async token =>
            {
                using var request = WeaviateHttp.JsonRequest(
                    HttpMethod.Get,
                    $"v1/nodes/{Escape(collection)}?output=verbose",
                    null);
                HttpResponseMessage response;
                try
                {
                    response = await getHttp().Send(request, RetryScope.Safe, ct: token).ConfigureAwait(false);
                }
                catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
                {
                    return true;
                }

                using (response)
                {
                    using var document = await WeaviateHttp.ReadJson(response, token).ConfigureAwait(false);
                    return IsIndexReady(document?.RootElement);
                }
            },
            MaxWait,
            TimeSpan.FromMilliseconds(Infrastructure.Constants.Defaults.VisibilityPollMilliseconds),
            time,
            $"Weaviate node visibility for '{collection}'",
            ct);

    private static bool IsIndexReady(JsonElement? rootElement)
    {
        if (rootElement is not { ValueKind: JsonValueKind.Object } root)
            throw new InvalidOperationException("Weaviate node inspection returned no JSON result.");
        if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Weaviate node inspection returned an invalid result shape.");

        var observed = false;
        foreach (var node in nodes.EnumerateArray())
        {
            if (!node.TryGetProperty("shards", out var shards) || shards.ValueKind != JsonValueKind.Array) continue;
            foreach (var shard in shards.EnumerateArray())
            {
                observed = true;
                if (shard.TryGetProperty("vectorQueueLength", out var queue) && queue.GetInt64() > 0)
                    return false;
                if (shard.TryGetProperty("vectorIndexingStatus", out var status) &&
                    !string.Equals(status.GetString(), "READY", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        return observed || nodes.GetArrayLength() > 0;
    }

    private static NativeShape ParseShape(JsonElement root, VectorSpacePlan expected)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        var description = root.TryGetProperty("description", out var descProp) && descProp.ValueKind == JsonValueKind.String
            ? descProp.GetString()
            : null;
        var expectedContract = ContractMarker(expected);
        if (!string.Equals(description, expectedContract, StringComparison.Ordinal))
            details[ContractMismatchKey] = description ?? "missing";

        var dimensions = TryReadContractDimensions(description, out var parsedDimensions)
            ? parsedDimensions
            : 0;

        if (!root.TryGetProperty("vectorizer", out var vecProp) ||
            vecProp.ValueKind != JsonValueKind.String ||
            !string.Equals(vecProp.GetString(), "none", StringComparison.OrdinalIgnoreCase))
        {
            details[VectorizerMismatchKey] = vecProp.ValueKind == JsonValueKind.String
                ? vecProp.GetString() ?? "missing"
                : "missing";
        }

        string? rawMetric = null;
        VectorMetric? metric = null;
        if (root.TryGetProperty("vectorIndexConfig", out var index) &&
            index.ValueKind == JsonValueKind.Object &&
            index.TryGetProperty("distance", out var distanceProp) &&
            distanceProp.ValueKind == JsonValueKind.String)
        {
            rawMetric = distanceProp.GetString();
            metric = rawMetric?.ToLowerInvariant() switch
            {
                "cosine" => VectorMetric.Cosine,
                "l2-squared" => VectorMetric.Euclidean,
                "dot" => VectorMetric.DotProduct,
                _ => null
            };
        }

        var presentProperties = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
        {
            foreach (var prop in props.EnumerateArray())
            {
                if (prop.TryGetProperty("name", out var nameProp) && nameProp.GetString() is { } name)
                    presentProperties.Add(name);
            }
        }

        var missing = new List<string>();
        if (!presentProperties.Contains(Infrastructure.Constants.Wire.Id)) missing.Add(Infrastructure.Constants.Wire.Id);
        if (!presentProperties.Contains(Infrastructure.Constants.Wire.Metadata)) missing.Add(Infrastructure.Constants.Wire.Metadata);
        if (!presentProperties.Contains(Infrastructure.Constants.Wire.Terms)) missing.Add(Infrastructure.Constants.Wire.Terms);
        if (missing.Count > 0) details[SchemaMissingKey] = string.Join(",", missing);

        return new NativeShape(dimensions, metric, rawMetric, details);
    }

    private static bool TryReadContractDimensions(string? marker, out int dimensions)
    {
        dimensions = 0;
        if (string.IsNullOrWhiteSpace(marker) ||
            !marker.StartsWith(Infrastructure.Constants.Wire.ContractPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var token = marker[Infrastructure.Constants.Wire.ContractPrefix.Length..];
        var padded = token.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }

        try
        {
            var bytes = Convert.FromBase64String(padded);
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("dimensions", out var dimProp) &&
                dimProp.ValueKind == JsonValueKind.Number &&
                dimProp.TryGetInt32(out var parsed))
            {
                dimensions = parsed;
                return true;
            }
        }
        catch (FormatException)
        {
        }
        catch (JsonException)
        {
        }

        return false;
    }

    private static void WriteCollection(Utf8JsonWriter writer, string collection, VectorSpacePlan plan)
    {
        writer.WriteStartObject();
        writer.WriteString("class", collection);
        writer.WriteString("description", ContractMarker(plan));
        writer.WriteString("vectorizer", "none");
        writer.WriteString("vectorIndexType", "hnsw");
        writer.WritePropertyName("vectorIndexConfig");
        writer.WriteStartObject();
        writer.WriteString("distance", Distance(plan.Metric));
        writer.WriteEndObject();
        writer.WritePropertyName("invertedIndexConfig");
        writer.WriteStartObject();
        writer.WriteBoolean("indexNullState", true);
        writer.WriteEndObject();
        writer.WritePropertyName("properties");
        writer.WriteStartArray();
        WriteProperty(writer, Infrastructure.Constants.Wire.Id, "text", tokenization: true);
        WriteProperty(writer, Infrastructure.Constants.Wire.Metadata, "blob", tokenization: false);
        WriteProperty(writer, Infrastructure.Constants.Wire.Terms, "text[]", tokenization: true);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteProperty(Utf8JsonWriter writer, string name, string type, bool tokenization)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WritePropertyName("dataType");
        writer.WriteStartArray();
        writer.WriteStringValue(type);
        writer.WriteEndArray();
        if (tokenization) writer.WriteString("tokenization", "field");
        writer.WriteBoolean("indexFilterable", tokenization);
        writer.WriteBoolean("indexSearchable", false);
        writer.WriteEndObject();
    }

    private static void WriteObject(
        Utf8JsonWriter writer,
        string collection,
        StorageId id,
        ReadOnlyMemory<float> embedding,
        string? encodedMetadata,
        IReadOnlyList<string> terms)
    {
        writer.WriteStartObject();
        writer.WriteString("class", collection);
        writer.WriteString("id", id.Value);
        writer.WritePropertyName("properties");
        writer.WriteStartObject();
        writer.WriteString(Infrastructure.Constants.Wire.Id, id.LogicalKey);
        if (encodedMetadata is not null)
            writer.WriteString(Infrastructure.Constants.Wire.Metadata, encodedMetadata);
        writer.WritePropertyName(Infrastructure.Constants.Wire.Terms);
        writer.WriteStartArray();
        foreach (var term in terms) writer.WriteStringValue(term);
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WritePropertyName("vector");
        writer.WriteStartArray();
        foreach (var value in embedding.Span) writer.WriteNumberValue(value);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static string ContractMarker(VectorSpacePlan plan)
    {
        var payload = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("dimensions", plan.Dimensions);
            writer.WriteString("metric", Distance(plan.Metric));
            writer.WriteString("space", plan.Name);
            if (plan.Model is not null) writer.WriteString("model", plan.Model);
            else writer.WriteNull("model");
            writer.WriteEndObject();
        });
        return Infrastructure.Constants.Wire.ContractPrefix +
               Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string Distance(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "cosine",
        VectorMetric.Euclidean => "l2-squared",
        VectorMetric.DotProduct => "dot",
        _ => throw new NotSupportedException($"Weaviate does not support metric '{metric}'.")
    };

    private static ReadOnlyMemory<float> ReadVector(JsonElement root, int expectedDimensions, string logicalKey)
    {
        if (!root.TryGetProperty("vector", out var vector))
            throw new InvalidOperationException($"Weaviate point '{logicalKey}' has no vector.");
        if (vector.ValueKind == JsonValueKind.Object && vector.TryGetProperty("default", out var named))
            vector = named;
        if (vector.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"Weaviate point '{logicalKey}' returned an invalid vector shape.");

        var values = new float[vector.GetArrayLength()];
        var index = 0;
        foreach (var element in vector.EnumerateArray())
            values[index++] = element.GetSingle();

        if (values.Length != expectedDimensions)
            throw new InvalidOperationException(
                $"Weaviate point '{logicalKey}' has {values.Length} dimensions; expected {expectedDimensions}.");

        return values;
    }

    private static DataObject? ReadMetadata(JsonElement properties)
    {
        if (!properties.TryGetProperty(Infrastructure.Constants.Wire.Metadata, out var metadata) ||
            metadata.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        var encoded = metadata.GetString()
            ?? throw new InvalidOperationException("Weaviate point returned invalid Koan metadata.");
        return VectorMetadata.FromJson(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private static bool IsAsciiLetter(char ch) => (uint)(ch - 'a') <= ('z' - 'a') || (uint)(ch - 'A') <= ('Z' - 'A');

    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        return buffer.WrittenSpan.ToArray();
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);
}
