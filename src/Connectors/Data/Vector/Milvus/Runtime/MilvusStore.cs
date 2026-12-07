using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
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

namespace Koan.Data.Vector.Connector.Milvus;

internal static class MilvusHttp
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
            ("100", AdapterFailureKind.NotFound),
            ("101", AdapterFailureKind.NotFound),
            ("102", AdapterFailureKind.NotFound),
            ("700", AdapterFailureKind.NotFound),
            ("1001", AdapterFailureKind.NotFound),
            ("1100", AdapterFailureKind.NotFound),
            ("1801", AdapterFailureKind.Conflict),
            ("1103", AdapterFailureKind.Conflict),
            ("1804", AdapterFailureKind.Transient),
            ("2", AdapterFailureKind.InvalidRequest),
            ("800", AdapterFailureKind.InvalidRequest),
            ("1101", AdapterFailureKind.InvalidRequest),
            ("1102", AdapterFailureKind.InvalidRequest),
            ("1700", AdapterFailureKind.InvalidRequest),
            ("6", AdapterFailureKind.Unauthenticated),
            ("1000", AdapterFailureKind.Unauthenticated),
            ("8", AdapterFailureKind.RateLimited),
            ("5", AdapterFailureKind.Timeout),
            ("2001", AdapterFailureKind.Timeout),
            ("1", AdapterFailureKind.Transient),
            ("2000", AdapterFailureKind.Transient),
            ("2002", AdapterFailureKind.Transient),
            ("2003", AdapterFailureKind.Transient))
        .For<HttpRequestException>(AdapterFailureKind.Unreachable)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    internal static HttpProfile CreateProfile(MilvusOptions options) => new()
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
                if (code.ValueKind == JsonValueKind.Number && code.TryGetInt64(out var numeric) && numeric is not 0 and not 200)
                    yield return numeric.ToString(CultureInfo.InvariantCulture);
                else if (code.ValueKind == JsonValueKind.String &&
                         long.TryParse(code.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                         parsed is not 0 and not 200)
                    yield return parsed.ToString(CultureInfo.InvariantCulture);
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

    internal static async Task<JsonDocument?> SendEnvelope(
        AdapterHttp http,
        string path,
        byte[] body,
        RetryScope retry,
        bool allowNotFound,
        TimeProvider time,
        TimeSpan transientRetryBudget,
        CancellationToken ct)
    {
        var started = time.GetTimestamp();
        while (true)
        {
            JsonDocument? document;
            try
            {
                using var request = JsonRequest(HttpMethod.Post, path, body);
                using var response = await http.Send(request, retry, ct: ct).ConfigureAwait(false);
                document = await ReadJson(response, ct).ConfigureAwait(false);
            }
            catch (AdapterFailureException ex) when (allowNotFound && ex.Kind == AdapterFailureKind.NotFound)
            {
                return null;
            }

            if (document is null)
            {
                if (allowNotFound) return null;
                throw new InvalidOperationException($"Milvus returned no JSON body for '{path}'.");
            }

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("code", out var codeProp))
            {
                document.Dispose();
                throw new InvalidOperationException($"Milvus returned an invalid envelope for '{path}'.");
            }

            long code;
            if (codeProp.ValueKind == JsonValueKind.Number && codeProp.TryGetInt64(out var numeric))
            {
                code = numeric;
            }
            else if (codeProp.ValueKind == JsonValueKind.String &&
                     long.TryParse(codeProp.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                code = parsed;
            }
            else
            {
                document.Dispose();
                throw new InvalidOperationException($"Milvus returned an unparseable status code for '{path}'.");
            }

            if (code is 0 or 200) return document;

            document.Dispose();

            var codeText = code.ToString(CultureInfo.InvariantCulture);
            var meaning = Failures.Classify(codeText);
            if (allowNotFound && meaning.Kind == AdapterFailureKind.NotFound)
                return null;

            if (code == 1804 &&
                retry == RetryScope.Safe &&
                time.GetElapsedTime(started) < transientRetryBudget)
            {
                await Delay(time, TimeSpan.FromMilliseconds(Infrastructure.Constants.Defaults.VisibilityPollMilliseconds), ct)
                    .ConfigureAwait(false);
                continue;
            }

            var retrySafe = retry == RetryScope.Safe && meaning.Kind is
                AdapterFailureKind.Transient or
                AdapterFailureKind.Timeout or
                AdapterFailureKind.RateLimited or
                AdapterFailureKind.Overloaded or
                AdapterFailureKind.Unreachable;

            throw new AdapterFailureException(
                meaning,
                codeText,
                retrySafe,
                $"Milvus rejected '{path}' with code {codeText}.");
        }
    }

    internal static Task Delay(TimeProvider time, TimeSpan duration, CancellationToken ct) =>
        time == TimeProvider.System
            ? Task.Delay(duration, ct)
            : Task.Delay(duration, time, ct);
}

internal sealed class MilvusStore<TKey>(
    Func<AdapterHttp> getHttp,
    string database,
    MilvusOptions options,
    TimeProvider time) :
    IVectorStore<TKey>,
    IVectorSpaceShape,
    IFilteredNearest<string>,
    IVisibilityBarrier,
    IDisposable
    where TKey : notnull
{
    private const string PayloadField = "koan_payload";
    private const string SchemaMissingKey = "schema_missing";
    private const string ContractMismatchKey = "contract_mismatch";
    private const string IndexMissingKey = "index_missing";
    private const string DescribePath = "/v2/vectordb/collections/describe";
    private const string CreatePath = "/v2/vectordb/collections/create";
    private const string LoadPath = "/v2/vectordb/collections/load";
    private const string LoadStatePath = "/v2/vectordb/collections/get_load_state";
    private const string UpsertPath = "/v2/vectordb/entities/upsert";
    private const string GetPath = "/v2/vectordb/entities/get";
    private const string DeletePath = "/v2/vectordb/entities/delete";
    private const string SearchPath = "/v2/vectordb/entities/search";
    private const string QueryPath = "/v2/vectordb/entities/query";

    private static readonly TimeSpan TransientRetryBudget = TimeSpan.FromSeconds(5);

    private int _disposed;

    public TimeSpan MaxWait { get; } = TimeSpan.FromSeconds(options.VisibilityTimeoutSeconds);

    public double ToCanonical(VectorMetric metric, double nativeScore) => metric switch
    {
        VectorMetric.Cosine => nativeScore,
        VectorMetric.Euclidean => Math.Sqrt(Math.Max(0d, nativeScore)),
        VectorMetric.DotProduct => nativeScore,
        _ => throw new NotSupportedException($"Milvus does not support metric '{metric}'.")
    };

    public FilterSupport Support => MilvusFilterSpelling.Instance.Support;
    public string And(IReadOnlyList<string> operands) => MilvusFilterSpelling.Instance.And(operands);
    public string Or(IReadOnlyList<string> operands) => MilvusFilterSpelling.Instance.Or(operands);
    public string Not(string operand) => MilvusFilterSpelling.Instance.Not(operand);
    public string Eq(FilterField field, object? value, bool ignoreCase) => MilvusFilterSpelling.Instance.Eq(field, value, ignoreCase);
    public string Ne(FilterField field, object? value, bool ignoreCase) => MilvusFilterSpelling.Instance.Ne(field, value, ignoreCase);
    public string In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => MilvusFilterSpelling.Instance.In(field, values, ignoreCase);
    public string Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => MilvusFilterSpelling.Instance.Nin(field, values, ignoreCase);
    public string Has(FilterField field, object? value, bool ignoreCase) => MilvusFilterSpelling.Instance.Has(field, value, ignoreCase);
    public string HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => MilvusFilterSpelling.Instance.HasAny(field, values, ignoreCase);
    public string HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => MilvusFilterSpelling.Instance.HasAll(field, values, ignoreCase);
    public string HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => MilvusFilterSpelling.Instance.HasNone(field, values, ignoreCase);
    public string Exists(FilterField field, bool exists) => MilvusFilterSpelling.Instance.Exists(field, exists);

    public async Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();

        var collection = CollectionName(space);
        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("dbName", database);
            writer.WriteString("collectionName", collection);
            writer.WriteEndObject();
        });

        using var document = await MilvusHttp.SendEnvelope(
            getHttp(),
            DescribePath,
            body,
            RetryScope.Safe,
            allowNotFound: true,
            time,
            TransientRetryBudget,
            ct).ConfigureAwait(false);

        if (document is null) return null;

        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Milvus returned an invalid description for collection '{collection}'.");

        return ParseShape(data, space.Plan);
    }

    public async Task Create(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();

        var collection = CollectionName(space);
        var contractField = ContractField(space.Plan);
        var metric = Distance(space.Plan.Metric);

        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("dbName", database);
            writer.WriteString("collectionName", collection);
            writer.WritePropertyName("schema");
            writer.WriteStartObject();
            writer.WriteBoolean("autoID", false);
            writer.WriteBoolean("enableDynamicField", false);
            writer.WritePropertyName("fields");
            writer.WriteStartArray();

            WriteVarCharField(writer, Infrastructure.Constants.Wire.Id, Infrastructure.Constants.Defaults.PrimaryKeyLength, isPrimary: true);
            WriteVarCharField(writer, Infrastructure.Constants.Wire.LogicalId, Infrastructure.Constants.Defaults.PrimaryKeyLength, isPrimary: false);
            WriteVarCharField(writer, Infrastructure.Constants.Wire.Scope, Infrastructure.Constants.Defaults.PrimaryKeyLength, isPrimary: false);

            writer.WriteStartObject();
            writer.WriteString("fieldName", Infrastructure.Constants.Wire.Vector);
            writer.WriteString("dataType", "FloatVector");
            writer.WriteBoolean("isPrimary", false);
            writer.WritePropertyName("elementTypeParams");
            writer.WriteStartObject();
            writer.WriteNumber("dim", space.Plan.Dimensions);
            writer.WriteEndObject();
            writer.WriteEndObject();

            writer.WriteStartObject();
            writer.WriteString("fieldName", Infrastructure.Constants.Wire.Metadata);
            writer.WriteString("dataType", "JSON");
            writer.WriteBoolean("isPrimary", false);
            writer.WriteBoolean("nullable", true);
            writer.WriteEndObject();

            WriteVarCharField(writer, PayloadField, 65_535, isPrimary: false);

            writer.WriteStartObject();
            writer.WriteString("fieldName", contractField);
            writer.WriteString("dataType", "Bool");
            writer.WriteBoolean("isPrimary", false);
            writer.WriteBoolean("nullable", true);
            writer.WriteEndObject();

            writer.WriteEndArray();
            writer.WriteEndObject();

            writer.WritePropertyName("indexParams");
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WriteString("fieldName", Infrastructure.Constants.Wire.Vector);
            writer.WriteString("indexName", Infrastructure.Constants.Wire.Index);
            writer.WriteString("metricType", metric);
            writer.WritePropertyName("params");
            writer.WriteStartObject();
            writer.WriteString("index_type", "HNSW");
            writer.WriteNumber("M", Infrastructure.Constants.Defaults.HnswM);
            writer.WriteNumber("efConstruction", Infrastructure.Constants.Defaults.HnswEfConstruction);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndArray();

            writer.WritePropertyName("params");
            writer.WriteStartObject();
            writer.WriteString("consistencyLevel", "Strong");
            writer.WriteEndObject();
            writer.WriteEndObject();
        });

        try
        {
            using var _ = await MilvusHttp.SendEnvelope(
                getHttp(),
                CreatePath,
                body,
                RetryScope.Never,
                allowNotFound: false,
                time,
                TransientRetryBudget,
                ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.Conflict)
        {
        }

        await AwaitLoaded(collection, ct).ConfigureAwait(false);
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
            if (found.Details.ContainsKey(IndexMissingKey))
                mismatches.Add(new ShapeMismatch("VectorIndex", Infrastructure.Constants.Wire.Index, "absent"));
            if (found.Details.TryGetValue(SchemaMissingKey, out var missingFields))
                mismatches.Add(new ShapeMismatch("Schema", "Koan Milvus schema", $"missing:{missingFields}"));
            if (found.Details.TryGetValue(ContractMismatchKey, out var actualContract))
                mismatches.Add(new ShapeMismatch("Model", ContractField(space.Plan), actualContract));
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

        var collection = CollectionName(space);
        var contractField = ContractField(space.Plan);
        var batchSize = options.MaxBatchPoints;

        for (var offset = 0; offset < orderedKeys.Count; offset += batchSize)
        {
            var count = Math.Min(batchSize, orderedKeys.Count - offset);
            var body = Json(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("dbName", database);
                writer.WriteString("collectionName", collection);
                writer.WritePropertyName("data");
                writer.WriteStartArray();
                for (var i = 0; i < count; i++)
                {
                    var item = deduplicated[orderedKeys[offset + i]];
                    var payload = VectorMetadata.ToJson(item.Metadata) ?? string.Empty;
                    writer.WriteStartObject();
                    writer.WriteString(Infrastructure.Constants.Wire.Id, item.Id.Value);
                    writer.WriteString(Infrastructure.Constants.Wire.LogicalId, item.Id.LogicalKey);
                    writer.WriteString(Infrastructure.Constants.Wire.Scope, space.ScopeIdentity);
                    writer.WritePropertyName(Infrastructure.Constants.Wire.Vector);
                    writer.WriteStartArray();
                    foreach (var value in item.Embedding.Span) writer.WriteNumberValue(value);
                    writer.WriteEndArray();
                    writer.WritePropertyName(Infrastructure.Constants.Wire.Metadata);
                    if (item.Metadata is null)
                        writer.WriteNullValue();
                    else
                        MilvusFilterSpelling.WriteFilterJson(writer, item.Metadata);
                    writer.WriteString(PayloadField, payload);
                    writer.WriteBoolean(contractField, false);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            });

            await RunWithLoadRetry(collection, async token =>
            {
                using var _ = await MilvusHttp.SendEnvelope(
                    getHttp(),
                    UpsertPath,
                    body,
                    RetryScope.Safe,
                    allowNotFound: false,
                    time,
                    TransientRetryBudget,
                    token).ConfigureAwait(false);
                return 0;
            }, ct).ConfigureAwait(false);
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

        var uniqueIds = new List<string>(ids.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i++)
        {
            if (seen.Add(ids[i].Value)) uniqueIds.Add(ids[i].Value);
        }

        var collection = CollectionName(space);
        var found = new Dictionary<string, StoredVector>(uniqueIds.Count, StringComparer.Ordinal);
        var batchSize = options.MaxBatchPoints;

        for (var offset = 0; offset < uniqueIds.Count; offset += batchSize)
        {
            var count = Math.Min(batchSize, uniqueIds.Count - offset);
            var body = Json(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("dbName", database);
                writer.WriteString("collectionName", collection);
                writer.WritePropertyName("id");
                writer.WriteStartArray();
                for (var i = 0; i < count; i++) writer.WriteStringValue(uniqueIds[offset + i]);
                writer.WriteEndArray();
                WriteOutputFields(writer, withEmbedding);
                writer.WriteEndObject();
            });

            var missing = await RunWithLoadRetry(collection, async token =>
            {
                using var document = await MilvusHttp.SendEnvelope(
                    getHttp(),
                    GetPath,
                    body,
                    RetryScope.Safe,
                    allowNotFound: true,
                    time,
                    TransientRetryBudget,
                    token).ConfigureAwait(false);

                if (document is null) return true;
                if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    throw new InvalidOperationException($"Milvus returned an invalid entity list for '{collection}'.");

                foreach (var row in data.EnumerateArray())
                {
                    if (!TryReadId(row, Infrastructure.Constants.Wire.Id, out var storageId))
                        throw new InvalidOperationException($"Milvus entity in '{collection}' is missing primary identity.");

                    var logicalKey = TryReadId(row, Infrastructure.Constants.Wire.LogicalId, out var key)
                        ? key
                        : storageId;
                    var metadata = ReadPayload(row);
                    var embedding = ReadEmbedding(row, space.Plan.Dimensions, logicalKey, withEmbedding);
                    found[storageId] = new StoredVector(new StorageId(storageId, logicalKey), embedding, metadata);
                }

                return false;
            }, ct).ConfigureAwait(false);

            if (missing) return output;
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
                if (seen.Add(ids[i].Value)) targets.Add(ids[i].Value);
            }
        }

        if (targets.Count == 0) return removed;

        var collection = CollectionName(space);
        var batchSize = options.MaxBatchPoints;
        for (var offset = 0; offset < targets.Count; offset += batchSize)
        {
            var count = Math.Min(batchSize, targets.Count - offset);
            var literals = new string[count];
            for (var i = 0; i < count; i++)
                literals[i] = MilvusFilterSpelling.FormatStringLiteral(targets[offset + i]);
            var filter = $"{Infrastructure.Constants.Wire.Id} in [{string.Join(", ", literals)}]";
            var body = Json(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("dbName", database);
                writer.WriteString("collectionName", collection);
                writer.WriteString("filter", filter);
                writer.WriteEndObject();
            });

            await RunWithLoadRetry(collection, async token =>
            {
                using var _ = await MilvusHttp.SendEnvelope(
                    getHttp(),
                    DeletePath,
                    body,
                    RetryScope.Safe,
                    allowNotFound: true,
                    time,
                    TransientRetryBudget,
                    token).ConfigureAwait(false);
                return 0;
            }, ct).ConfigureAwait(false);
        }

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
        if (written.Count == 0) return Task.CompletedTask;

        var collection = CollectionName(space);
        var unique = new List<StorageId>(written.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < written.Count; i++)
        {
            if (seen.Add(written[i].Value))
                unique.Add(written[i]);
        }

        return VectorVisibilityPoll.WaitUntil(
            async token =>
            {
                var found = await Read(unique, space, withEmbedding: false, token).ConfigureAwait(false);
                for (var i = 0; i < found.Count; i++)
                {
                    if ((found[i] is not null) != present)
                        return false;
                }
                return true;
            },
            MaxWait,
            TimeSpan.FromMilliseconds(Infrastructure.Constants.Defaults.VisibilityPollMilliseconds),
            time,
            $"Milvus visibility ({(present ? "present" : "absent")}) for '{collection}'",
            ct);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }

    internal static string CollectionName(VectorSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        return CollectionName(space.Container.Value);
    }

    internal static string CollectionName(string raw)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(raw);
        if (raw.Length <= 230 &&
            (IsAsciiLetter(raw[0]) || raw[0] == '_') &&
            AllValidMilvusChars(raw))
        {
            return raw;
        }

        var sb = new StringBuilder(Math.Min(230, raw.Length + 6));
        if (string.IsNullOrEmpty(raw) || (!IsAsciiLetter(raw[0]) && raw[0] != '_'))
            sb.Append("koan_");

        foreach (var ch in raw)
            sb.Append(IsAsciiLetter(ch) || char.IsAsciiDigit(ch) || ch == '_' ? ch : '_');

        if (sb.Length <= 230) return sb.ToString();

        var suffix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
        return string.Concat(sb.ToString(0, 213), "_", suffix);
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

        var collection = CollectionName(space);
        var combinedFilter = MilvusFilterSpelling.CombineWithScope(filter, space.ScopeIdentity);
        var limit = Math.Min(request.Candidates, options.MaxSearchCandidates);
        var ef = Math.Max(limit, 64);
        var metric = Distance(space.Plan.Metric);

        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("dbName", database);
            writer.WriteString("collectionName", collection);
            writer.WritePropertyName("data");
            writer.WriteStartArray();
            writer.WriteStartArray();
            foreach (var value in request.Embedding.Span) writer.WriteNumberValue(value);
            writer.WriteEndArray();
            writer.WriteEndArray();
            writer.WriteString("annsField", Infrastructure.Constants.Wire.Vector);
            writer.WriteNumber("limit", limit);
            if (combinedFilter is not null)
                writer.WriteString("filter", combinedFilter);
            WriteOutputFields(writer, withEmbedding: false);
            writer.WriteString("consistencyLevel", "Strong");
            writer.WritePropertyName("searchParams");
            writer.WriteStartObject();
            writer.WriteString("metricType", metric);
            writer.WritePropertyName("params");
            writer.WriteStartObject();
            writer.WriteNumber("ef", ef);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        });

        return await RunWithLoadRetry(collection, async token =>
        {
            using var document = await MilvusHttp.SendEnvelope(
                getHttp(),
                SearchPath,
                body,
                RetryScope.Safe,
                allowNotFound: true,
                time,
                TransientRetryBudget,
                token).ConfigureAwait(false);

            if (document is null) return Array.Empty<NativeHit>();
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException($"Milvus search returned an invalid result shape for '{collection}'.");

            var output = new List<NativeHit>();
            foreach (var hit in data.EnumerateArray())
            {
                if (!TryReadId(hit, Infrastructure.Constants.Wire.Id, out var storageId) &&
                    !TryReadId(hit, "id", out storageId))
                {
                    throw new InvalidOperationException($"Milvus search hit in '{collection}' is missing identity.");
                }

                if (!TryReadId(hit, Infrastructure.Constants.Wire.LogicalId, out var logicalKey))
                    throw new InvalidOperationException($"Milvus search hit '{storageId}' is missing Koan logical identity.");

                double distance;
                if (hit.TryGetProperty("distance", out var distanceProp) && distanceProp.TryGetDouble(out distance))
                {
                }
                else if (hit.TryGetProperty("score", out var scoreProp) && scoreProp.TryGetDouble(out distance))
                {
                }
                else
                {
                    throw new InvalidOperationException($"Milvus search hit '{storageId}' is missing distance.");
                }

                var payload = ReadPayload(hit);
                output.Add(new NativeHit(new StorageId(storageId, logicalKey), distance, payload));
            }

            return (IReadOnlyList<NativeHit>)output;
        }, ct).ConfigureAwait(false);
    }

    private async Task<long?> ClearCore(VectorSpace space, string? scopeFilter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();

        var collection = CollectionName(space);
        var filter = MilvusFilterSpelling.BuildClearFilter(scopeFilter, space.ScopeIdentity);

        var ids = await RunWithLoadRetry(
            collection,
            token => QueryIds(collection, filter, options.MaxClearPoints + 1, token),
            ct).ConfigureAwait(false);

        if (ids is null) return null;
        if (ids.Count == 0) return 0L;
        if (ids.Count > options.MaxClearPoints)
        {
            throw new InvalidOperationException(
                $"Milvus clear exceeds the configured {options.MaxClearPoints} point safety bound.");
        }

        var batchSize = options.MaxBatchPoints;
        for (var offset = 0; offset < ids.Count; offset += batchSize)
        {
            var count = Math.Min(batchSize, ids.Count - offset);
            var literals = new string[count];
            for (var i = 0; i < count; i++)
                literals[i] = MilvusFilterSpelling.FormatStringLiteral(ids[offset + i]);
            var deleteFilter = $"{Infrastructure.Constants.Wire.Id} in [{string.Join(", ", literals)}]";
            var deleteBody = Json(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("dbName", database);
                writer.WriteString("collectionName", collection);
                writer.WriteString("filter", deleteFilter);
                writer.WriteEndObject();
            });

            await RunWithLoadRetry(collection, async token =>
            {
                using var _ = await MilvusHttp.SendEnvelope(
                    getHttp(),
                    DeletePath,
                    deleteBody,
                    RetryScope.Safe,
                    allowNotFound: true,
                    time,
                    TransientRetryBudget,
                    token).ConfigureAwait(false);
                return 0;
            }, ct).ConfigureAwait(false);
        }

        await VectorVisibilityPoll.WaitUntil(
            async token =>
            {
                var remaining = await QueryIds(collection, filter, 1, token).ConfigureAwait(false);
                return remaining is null || remaining.Count == 0;
            },
            MaxWait,
            TimeSpan.FromMilliseconds(Infrastructure.Constants.Defaults.VisibilityPollMilliseconds),
            time,
            $"Milvus clear visibility for '{collection}'",
            ct).ConfigureAwait(false);

        return ids.Count;
    }

    private async Task<IReadOnlyList<string>?> QueryIds(
        string collection,
        string filter,
        int limit,
        CancellationToken ct)
    {
        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("dbName", database);
            writer.WriteString("collectionName", collection);
            writer.WriteString("filter", filter);
            writer.WriteNumber("limit", limit);
            writer.WritePropertyName("outputFields");
            writer.WriteStartArray();
            writer.WriteStringValue(Infrastructure.Constants.Wire.Id);
            writer.WriteEndArray();
            writer.WriteString("consistencyLevel", "Strong");
            writer.WriteEndObject();
        });

        using var document = await MilvusHttp.SendEnvelope(
            getHttp(),
            QueryPath,
            body,
            RetryScope.Safe,
            allowNotFound: true,
            time,
            TransientRetryBudget,
            ct).ConfigureAwait(false);

        if (document is null) return null;
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();

        var ids = new List<string>(data.GetArrayLength());
        foreach (var row in data.EnumerateArray())
        {
            if (!TryReadId(row, Infrastructure.Constants.Wire.Id, out var id))
                throw new InvalidOperationException($"Milvus query in '{collection}' returned an invalid identity.");
            ids.Add(id);
        }
        return ids;
    }

    private async Task<T> RunWithLoadRetry<T>(
        string collection,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct)
    {
        var started = time.GetTimestamp();
        while (true)
        {
            try
            {
                return await action(ct).ConfigureAwait(false);
            }
            catch (AdapterFailureException ex) when (
                string.Equals(ex.NativeCode, "1804", StringComparison.Ordinal) &&
                time.GetElapsedTime(started) < MaxWait)
            {
                await AwaitLoaded(collection, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task AwaitLoaded(string collection, CancellationToken ct)
    {
        var loadStateBody = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("dbName", database);
            writer.WriteString("collectionName", collection);
            writer.WriteEndObject();
        });

        var loaded = await IsLoaded(loadStateBody, ct).ConfigureAwait(false);
        if (loaded) return;

        using (await MilvusHttp.SendEnvelope(
            getHttp(),
            LoadPath,
            loadStateBody,
            RetryScope.Safe,
            allowNotFound: false,
            time,
            TransientRetryBudget,
            ct).ConfigureAwait(false))
        {
        }

        await VectorVisibilityPoll.WaitUntil(
            async token => await IsLoaded(loadStateBody, token).ConfigureAwait(false),
            MaxWait,
            TimeSpan.FromMilliseconds(Infrastructure.Constants.Defaults.VisibilityPollMilliseconds),
            time,
            $"Milvus collection load for '{collection}'",
            ct).ConfigureAwait(false);
    }

    private async Task<bool> IsLoaded(byte[] loadStateBody, CancellationToken ct)
    {
        using var document = await MilvusHttp.SendEnvelope(
            getHttp(),
            LoadStatePath,
            loadStateBody,
            RetryScope.Safe,
            allowNotFound: false,
            time,
            TransientRetryBudget,
            ct).ConfigureAwait(false);

        return document is not null &&
               document.RootElement.TryGetProperty("data", out var data) &&
               data.ValueKind == JsonValueKind.Object &&
               data.TryGetProperty("loadState", out var state) &&
               string.Equals(state.GetString(), "LoadStateLoaded", StringComparison.Ordinal);
    }

    private static NativeShape ParseShape(JsonElement data, VectorSpacePlan expected)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        var presentFields = new HashSet<string>(StringComparer.Ordinal);
        string? actualContract = null;
        var dimensions = 0;

        if (data.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
        {
            foreach (var field in fields.EnumerateArray())
            {
                if (!field.TryGetProperty("name", out var nameProp) || nameProp.GetString() is not { } name)
                    continue;
                presentFields.Add(name);

                if (name.StartsWith(Infrastructure.Constants.Wire.ContractPrefix, StringComparison.Ordinal))
                    actualContract = name;

                if (string.Equals(name, Infrastructure.Constants.Wire.Vector, StringComparison.Ordinal) &&
                    field.TryGetProperty("params", out var fieldParams) &&
                    fieldParams.ValueKind == JsonValueKind.Array)
                {
                    foreach (var param in fieldParams.EnumerateArray())
                    {
                        if (param.TryGetProperty("key", out var k) &&
                            string.Equals(k.GetString(), "dim", StringComparison.Ordinal) &&
                            param.TryGetProperty("value", out var v) &&
                            int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDim))
                        {
                            dimensions = parsedDim;
                        }
                    }
                }
            }
        }

        var missing = new List<string>();
        CheckRequired(Infrastructure.Constants.Wire.Id);
        CheckRequired(Infrastructure.Constants.Wire.LogicalId);
        CheckRequired(Infrastructure.Constants.Wire.Scope);
        CheckRequired(Infrastructure.Constants.Wire.Vector);
        CheckRequired(Infrastructure.Constants.Wire.Metadata);
        CheckRequired(PayloadField);
        if (missing.Count > 0) details[SchemaMissingKey] = string.Join(",", missing);

        var expectedContract = ContractField(expected);
        if (!string.Equals(actualContract, expectedContract, StringComparison.Ordinal))
            details[ContractMismatchKey] = actualContract ?? "missing";

        string? rawMetric = null;
        VectorMetric? metric = null;
        var hasVectorIndex = false;

        if (data.TryGetProperty("indexes", out var indexes) && indexes.ValueKind == JsonValueKind.Array)
        {
            foreach (var index in indexes.EnumerateArray())
            {
                if (!index.TryGetProperty("fieldName", out var fieldName) ||
                    !string.Equals(fieldName.GetString(), Infrastructure.Constants.Wire.Vector, StringComparison.Ordinal))
                {
                    continue;
                }

                hasVectorIndex = true;
                if (index.TryGetProperty("metricType", out var metricProp) && metricProp.ValueKind == JsonValueKind.String)
                    rawMetric = metricProp.GetString();
                else if (index.TryGetProperty("params", out var idxParams) &&
                         idxParams.ValueKind == JsonValueKind.Object &&
                         idxParams.TryGetProperty("metric_type", out var nestedMetric))
                    rawMetric = nestedMetric.GetString();

                metric = rawMetric?.ToUpperInvariant() switch
                {
                    "COSINE" => VectorMetric.Cosine,
                    "L2" => VectorMetric.Euclidean,
                    "IP" => VectorMetric.DotProduct,
                    _ => null
                };
                break;
            }
        }

        if (!hasVectorIndex)
            details[IndexMissingKey] = "true";

        return new NativeShape(dimensions, metric, rawMetric, details);

        void CheckRequired(string fieldName)
        {
            if (!presentFields.Contains(fieldName)) missing.Add(fieldName);
        }
    }

    private static string ContractField(VectorSpacePlan plan)
    {
        var payload = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("dimensions", plan.Dimensions);
            writer.WriteString("metric", Distance(plan.Metric));
            if (plan.Model is not null) writer.WriteString("model", plan.Model);
            else writer.WriteNull("model");
            writer.WriteEndObject();
        });
        var hash = Convert.ToHexStringLower(SHA256.HashData(payload))[..32];
        return Infrastructure.Constants.Wire.ContractPrefix + hash;
    }

    private static string Distance(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "COSINE",
        VectorMetric.Euclidean => "L2",
        VectorMetric.DotProduct => "IP",
        _ => throw new NotSupportedException($"Milvus does not support metric '{metric}'.")
    };

    private static void WriteVarCharField(Utf8JsonWriter writer, string name, int maxLength, bool isPrimary)
    {
        writer.WriteStartObject();
        writer.WriteString("fieldName", name);
        writer.WriteString("dataType", "VarChar");
        writer.WriteBoolean("isPrimary", isPrimary);
        writer.WritePropertyName("elementTypeParams");
        writer.WriteStartObject();
        writer.WriteNumber("max_length", maxLength);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteOutputFields(Utf8JsonWriter writer, bool withEmbedding)
    {
        writer.WritePropertyName("outputFields");
        writer.WriteStartArray();
        writer.WriteStringValue(Infrastructure.Constants.Wire.Id);
        writer.WriteStringValue(Infrastructure.Constants.Wire.LogicalId);
        writer.WriteStringValue(PayloadField);
        if (withEmbedding) writer.WriteStringValue(Infrastructure.Constants.Wire.Vector);
        writer.WriteEndArray();
    }

    private static bool TryReadId(JsonElement obj, string property, out string value)
    {
        if (obj.TryGetProperty(property, out var prop) &&
            prop.ValueKind == JsonValueKind.String &&
            prop.GetString() is { Length: > 0 } text)
        {
            value = text;
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static DataObject? ReadPayload(JsonElement row)
    {
        if (row.TryGetProperty(PayloadField, out var payloadProp) &&
            payloadProp.ValueKind == JsonValueKind.String &&
            payloadProp.GetString() is { Length: > 0 } json)
        {
            return VectorMetadata.FromJson(json);
        }
        return null;
    }

    private static ReadOnlyMemory<float> ReadEmbedding(
        JsonElement row,
        int expectedDimensions,
        string logicalKey,
        bool withEmbedding)
    {
        if (!withEmbedding) return ReadOnlyMemory<float>.Empty;

        if (!row.TryGetProperty(Infrastructure.Constants.Wire.Vector, out var vector) ||
            vector.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException($"Milvus entity '{logicalKey}' has no embedding.");
        }

        var values = new float[vector.GetArrayLength()];
        var index = 0;
        foreach (var element in vector.EnumerateArray())
            values[index++] = element.GetSingle();

        if (values.Length != expectedDimensions)
            throw new InvalidOperationException(
                $"Milvus entity '{logicalKey}' has {values.Length} dimensions; expected {expectedDimensions}.");

        return values;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private static bool IsAsciiLetter(char ch) => (uint)(ch - 'a') <= ('z' - 'a') || (uint)(ch - 'A') <= ('Z' - 'A');

    private static bool AllValidMilvusChars(string text)
    {
        foreach (var ch in text)
        {
            if (!IsAsciiLetter(ch) && !char.IsAsciiDigit(ch) && ch != '_') return false;
        }
        return true;
    }

    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        return buffer.WrittenSpan.ToArray();
    }
}
