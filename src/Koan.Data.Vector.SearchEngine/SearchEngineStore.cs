using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared Lucene search-engine <see cref="IVectorStore{TKey}"/> parameterized by <see cref="ISearchEngineVectorDialect"/>.</summary>
public sealed class SearchEngineStore<TKey>(
    Func<AdapterHttp> getHttp,
    SearchEngineVectorOptions options,
    ISearchEngineVectorDialect dialect) :
    IVectorStore<TKey>,
    IVectorSpaceShape,
    IFilteredNearest<JsonObject>,
    IDisposable
    where TKey : notnull
{
    private readonly Func<AdapterHttp> _getHttp = getHttp ?? throw new ArgumentNullException(nameof(getHttp));
    private readonly SearchEngineVectorOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly ISearchEngineVectorDialect _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
    private int _disposed;

    public double ToCanonical(VectorMetric metric, double nativeScore) => metric switch
    {
        VectorMetric.Cosine => (2d * nativeScore) - 1d,
        VectorMetric.Euclidean => nativeScore > 0d
            ? Math.Sqrt(Math.Max(0d, (1d / nativeScore) - 1d))
            : double.PositiveInfinity,
        VectorMetric.DotProduct => nativeScore >= 1d
            ? nativeScore - 1d
            : nativeScore > 0d ? 1d - (1d / nativeScore) : double.NegativeInfinity,
        _ => throw new NotSupportedException($"{_dialect.DisplayName} does not support metric '{metric}'.")
    };

    public FilterSupport Support => SearchEngineFilterSpelling.Instance.Support;
    public JsonObject And(IReadOnlyList<JsonObject> operands) => SearchEngineFilterSpelling.Instance.And(operands);
    public JsonObject Or(IReadOnlyList<JsonObject> operands) => SearchEngineFilterSpelling.Instance.Or(operands);
    public JsonObject Not(JsonObject operand) => SearchEngineFilterSpelling.Instance.Not(operand);
    public JsonObject Eq(FilterField field, object? value, bool ignoreCase) => SearchEngineFilterSpelling.Instance.Eq(field, value, ignoreCase);
    public JsonObject Ne(FilterField field, object? value, bool ignoreCase) => SearchEngineFilterSpelling.Instance.Ne(field, value, ignoreCase);
    public JsonObject Gt(FilterField field, object? value) => SearchEngineFilterSpelling.Instance.Gt(field, value);
    public JsonObject Gte(FilterField field, object? value) => SearchEngineFilterSpelling.Instance.Gte(field, value);
    public JsonObject Lt(FilterField field, object? value) => SearchEngineFilterSpelling.Instance.Lt(field, value);
    public JsonObject Lte(FilterField field, object? value) => SearchEngineFilterSpelling.Instance.Lte(field, value);
    public JsonObject In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => SearchEngineFilterSpelling.Instance.In(field, values, ignoreCase);
    public JsonObject Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => SearchEngineFilterSpelling.Instance.Nin(field, values, ignoreCase);
    public JsonObject Has(FilterField field, object? value, bool ignoreCase) => SearchEngineFilterSpelling.Instance.Has(field, value, ignoreCase);
    public JsonObject HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => SearchEngineFilterSpelling.Instance.HasAny(field, values, ignoreCase);
    public JsonObject HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => SearchEngineFilterSpelling.Instance.HasAll(field, values, ignoreCase);
    public JsonObject HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => SearchEngineFilterSpelling.Instance.HasNone(field, values, ignoreCase);
    public JsonObject HasContains(FilterField field, string value, bool ignoreCase) => SearchEngineFilterSpelling.Instance.HasContains(field, value, ignoreCase);
    public JsonObject Size(FilterField field, int size) => SearchEngineFilterSpelling.Instance.Size(field, size);
    public JsonObject Exists(FilterField field, bool exists) => SearchEngineFilterSpelling.Instance.Exists(field, exists);

    public async Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        var alias = IndexAlias(space);
        using var request = SearchEngineHttp.JsonRequest(HttpMethod.Get, Escape(alias), null);

        HttpResponseMessage response;
        try
        {
            response = await _getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return null;
        }

        using (response)
        {
            using var document = await SearchEngineHttp.ReadJson(response, ct).ConfigureAwait(false);
            var root = document?.RootElement
                ?? throw new InvalidOperationException($"{_dialect.DisplayName} returned no description for alias '{alias}'.");
            return ReadShape(alias, space.Plan, root);
        }
    }

    public async Task Create(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        var alias = IndexAlias(space);
        var body = Json(writer => _dialect.WriteIndexDefinition(writer, space.Plan, alias));
        DemandRequest(body.Length);
        using var request = SearchEngineHttp.JsonRequest(HttpMethod.Put, Escape(Backing(alias)), body);
        try
        {
            using var response = await _getHttp().Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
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

        if (found.Details is not null && found.Details.TryGetValue("shape_error", out var shapeError))
        {
            mismatches.Add(new ShapeMismatch("Mapping", "valid Koan vector index", shapeError));
            return mismatches;
        }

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

        if (space.Plan.Model is not null)
        {
            string? actualModel = null;
            found.Details?.TryGetValue(SearchEngineConstants.Wire.Model, out actualModel);
            if (!string.Equals(actualModel, space.Plan.Model, StringComparison.Ordinal))
                mismatches.Add(new ShapeMismatch("Model", space.Plan.Model, actualModel ?? "missing"));
        }

        _dialect.ValidateEngineMapping(space.Plan, found, mismatches);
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

        var alias = IndexAlias(space);
        var body = Bulk(writer =>
        {
            for (var i = 0; i < batch.Items.Count; i++)
            {
                var item = batch.Items[i];
                Line(writer, json =>
                {
                    json.WriteStartObject();
                    json.WritePropertyName("index");
                    json.WriteStartObject();
                    json.WriteString("_index", alias);
                    json.WriteString("_id", item.Id.Value);
                    json.WriteEndObject();
                    json.WriteEndObject();
                });
                Line(writer, json => WriteDocument(json, item, space.ScopeIdentity));
            }
        });
        DemandRequest(body.Length);

        var refresh = space.Plan.Visibility == VectorVisibility.Session ? "true" : "false";
        using var request = SearchEngineHttp.NdjsonRequest(
            HttpMethod.Post,
            $"_bulk?refresh={refresh}&require_alias=true",
            body);
        using var response = await _getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        using var document = await SearchEngineHttp.ReadJson(response, ct).ConfigureAwait(false);
        return ParseWriteOutcomes(document, batch.Items.Count);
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

        var distinctIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i++) distinctIds.Add(ids[i].Value);

        var alias = IndexAlias(space);
        var body = Json(writer => WriteReadQuery(writer, distinctIds, space.ScopeIdentity, withEmbedding));
        DemandRequest(body.Length);

        using var request = SearchEngineHttp.JsonRequest(HttpMethod.Post, $"{Escape(alias)}/_search", body);
        HttpResponseMessage response;
        try
        {
            response = await _getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return output;
        }

        using (response)
        {
            using var document = await SearchEngineHttp.ReadJson(response, ct).ConfigureAwait(false);
            var byStorageId = new Dictionary<string, StoredVector>(StringComparer.Ordinal);
            foreach (var hit in Hits(document))
            {
                var storageId = hit.GetProperty("_id").GetString()
                    ?? throw new InvalidOperationException($"{_dialect.DisplayName} returned a point without a physical identity.");
                byStorageId[storageId] = ReadPoint(hit, storageId, space.Plan, withEmbedding);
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
        var positions = new List<int>(ids.Count);
        var alias = IndexAlias(space);
        var body = Bulk(writer =>
        {
            for (var i = 0; i < ids.Count; i++)
            {
                if (existing[i] is null) continue;
                positions.Add(i);
                Line(writer, json =>
                {
                    json.WriteStartObject();
                    json.WritePropertyName("delete");
                    json.WriteStartObject();
                    json.WriteString("_index", alias);
                    json.WriteString("_id", ids[i].Value);
                    json.WriteEndObject();
                    json.WriteEndObject();
                });
            }
        });
        if (positions.Count == 0) return removed;

        DemandRequest(body.Length);
        var refresh = space.Plan.Visibility == VectorVisibility.Session ? "true" : "false";
        using var request = SearchEngineHttp.NdjsonRequest(
            HttpMethod.Post,
            $"_bulk?refresh={refresh}&require_alias=true",
            body);
        using var response = await _getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        using var document = await SearchEngineHttp.ReadJson(response, ct).ConfigureAwait(false);
        ParseDeleteOutcomes(document, positions, removed);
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

    /// <summary>Deterministic lowercase index alias matching the search-engine 240-byte grammar.</summary>
    public static string IndexAlias(VectorSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        var container = PhysicalIndexToken(space.Container.Value);
        var spaceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(space.Plan.Name)))
            .ToLowerInvariant()[..16];
        var available = 240 - spaceHash.Length - 1;
        if (container.Length > available)
            container = container[..available].TrimEnd('-', '_');
        return $"{container}-{spaceHash}";
    }

    private static string Backing(string alias) => $"{alias}-000001";

    private async Task<IReadOnlyList<NativeHit>> NearestCore(
        NearestRequest request,
        JsonObject? filter,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(space);

        var alias = IndexAlias(space);
        var combinedFilter = SearchEngineFilterSpelling.CombineWithScope(filter, space.ScopeIdentity);
        var body = Json(writer => _dialect.WriteKnnSearchBody(
            writer, request, space, combinedFilter, _options.MaxSearchCandidates));
        DemandRequest(body.Length);

        using var httpRequest = SearchEngineHttp.JsonRequest(HttpMethod.Post, $"{Escape(alias)}/_search", body);
        HttpResponseMessage response;
        try
        {
            response = await _getHttp().Send(httpRequest, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return Array.Empty<NativeHit>();
        }

        using (response)
        {
            using var document = await SearchEngineHttp.ReadJson(response, ct).ConfigureAwait(false);
            var rawHits = Hits(document);
            var hits = new List<NativeHit>(rawHits.Length);
            foreach (var hit in rawHits)
            {
                var storageId = hit.GetProperty("_id").GetString()
                    ?? throw new InvalidOperationException($"{_dialect.DisplayName} returned a match without a physical identity.");
                if (!hit.TryGetProperty("_source", out var source) ||
                    !source.TryGetProperty(SearchEngineConstants.Wire.Id, out var original) ||
                    original.GetString() is not { } logicalKey)
                {
                    throw new InvalidOperationException($"{_dialect.DisplayName} returned a match without its Koan identity.");
                }

                var rawScore = hit.GetProperty("_score").GetDouble();
                var metadata = source.TryGetProperty(SearchEngineConstants.Wire.Metadata, out var stored)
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
        var alias = IndexAlias(space);
        var combinedFilter = SearchEngineFilterSpelling.CombineWithScope(scopeFilter, space.ScopeIdentity);
        var body = Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("query");
            if (combinedFilter is null)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("match_all");
                writer.WriteStartObject();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            else
            {
                combinedFilter.WriteTo(writer);
            }
            writer.WriteEndObject();
        });
        DemandRequest(body.Length);

        var refresh = space.Plan.Visibility == VectorVisibility.Session ? "true" : "false";
        using var request = SearchEngineHttp.JsonRequest(
            HttpMethod.Post,
            $"{Escape(alias)}/_delete_by_query?refresh={refresh}&conflicts=proceed",
            body);

        HttpResponseMessage response;
        try
        {
            response = await _getHttp().Send(request, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return 0L;
        }

        using (response)
        {
            using var document = await SearchEngineHttp.ReadJson(response, ct).ConfigureAwait(false);
            if (document?.RootElement is { ValueKind: JsonValueKind.Object } root &&
                root.TryGetProperty("deleted", out var deleted) &&
                deleted.TryGetInt64(out var count))
            {
                return count;
            }
            return null;
        }
    }

    private NativeShape ReadShape(string alias, VectorSpacePlan plan, JsonElement root)
    {
        static NativeShape Invalid(string message) => new(
            0, null, "incompatible",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["shape_error"] = message });

        var indexes = root.EnumerateObject().ToArray();
        if (indexes.Length != 1)
            return Invalid($"index alias '{alias}' does not resolve to exactly one backing index.");

        var index = indexes[0].Value;
        if (!index.TryGetProperty("aliases", out var aliases) ||
            !aliases.TryGetProperty(alias, out var aliasNode) ||
            !aliasNode.TryGetProperty("is_write_index", out var write) ||
            !write.GetBoolean())
        {
            return Invalid($"storage address '{alias}' is not a single write alias.");
        }

        if (!index.TryGetProperty("mappings", out var mappings) ||
            !mappings.TryGetProperty("_meta", out var meta) ||
            !SearchEngineIndexSchema.HasText(meta, SearchEngineConstants.Wire.Contract, SearchEngineConstants.Wire.ContractVersion) ||
            !SearchEngineIndexSchema.HasText(meta, SearchEngineConstants.Wire.Space, plan.Name))
        {
            return Invalid("the Koan space contract metadata is absent or incompatible.");
        }

        if (!mappings.TryGetProperty("properties", out var properties))
            return Invalid("the index mapping has no properties.");

        if (!HasType(properties, SearchEngineConstants.Wire.Id, "keyword") ||
            !HasType(properties, SearchEngineConstants.Wire.Scope, "keyword") ||
            !HasType(properties, SearchEngineConstants.Wire.Metadata, "object"))
        {
            return Invalid("required Koan identity or metadata fields are missing or mistyped.");
        }

        if (!properties.TryGetProperty(SearchEngineConstants.Wire.Index, out var projection) ||
            !projection.TryGetProperty("properties", out var projectionProperties) ||
            !HasProjection(projectionProperties, SearchEngineConstants.Wire.Values) ||
            !HasType(projectionProperties, SearchEngineConstants.Wire.Exists, "keyword") ||
            !HasProjection(projectionProperties, SearchEngineConstants.Wire.Sizes))
        {
            return Invalid($"field '{SearchEngineConstants.Wire.Index}' must carry nested filter projection mappings.");
        }

        return _dialect.DescribeEngineMapping(plan, meta, properties);
    }

    private static bool HasType(JsonElement properties, string field, string type) =>
        properties.TryGetProperty(field, out var value) && SearchEngineIndexSchema.HasText(value, "type", type);

    private static bool HasProjection(JsonElement properties, string field) =>
        HasType(properties, field, "nested") &&
        properties.GetProperty(field).TryGetProperty("properties", out var nested) &&
        HasType(nested, SearchEngineConstants.Wire.Path, "keyword") &&
        HasType(nested, SearchEngineConstants.Wire.Value, "keyword");

    private static void WriteDocument(Utf8JsonWriter writer, VectorWriteItem item, string scopeIdentity)
    {
        writer.WriteStartObject();
        writer.WriteString(SearchEngineConstants.Wire.Id, item.Id.LogicalKey);
        writer.WriteString(SearchEngineConstants.Wire.Scope, scopeIdentity);
        writer.WritePropertyName(SearchEngineConstants.Wire.Vector);
        SearchEngineIndexSchema.WriteFloatArray(writer, item.Embedding.Span);
        var metadataJson = VectorMetadata.ToJson(item.Metadata);
        if (metadataJson is not null)
        {
            writer.WritePropertyName(SearchEngineConstants.Wire.Metadata);
            writer.WriteRawValue(metadataJson);
        }
        if (item.Metadata is not null)
        {
            writer.WritePropertyName(SearchEngineConstants.Wire.Index);
            SearchEngineFilterSpelling.WriteProjection(writer, item.Metadata);
        }
        writer.WriteEndObject();
    }

    private static void WriteReadQuery(
        Utf8JsonWriter writer,
        HashSet<string> storageIds,
        string scopeIdentity,
        bool withEmbedding)
    {
        writer.WriteStartObject();
        writer.WriteNumber("size", storageIds.Count);
        writer.WriteBoolean("track_total_hits", false);
        writer.WritePropertyName("query");
        writer.WriteStartObject();
        writer.WritePropertyName("bool");
        writer.WriteStartObject();
        writer.WritePropertyName("filter");
        writer.WriteStartArray();
        writer.WriteStartObject();
        writer.WritePropertyName("ids");
        writer.WriteStartObject();
        writer.WritePropertyName("values");
        writer.WriteStartArray();
        foreach (var id in storageIds) writer.WriteStringValue(id);
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();
        if (!string.IsNullOrEmpty(scopeIdentity))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("term");
            writer.WriteStartObject();
            writer.WriteString(SearchEngineConstants.Wire.Scope, scopeIdentity);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WritePropertyName("_source");
        writer.WriteStartArray();
        writer.WriteStringValue(SearchEngineConstants.Wire.Id);
        if (withEmbedding)
            writer.WriteStringValue(SearchEngineConstants.Wire.Vector);
        writer.WriteStringValue(SearchEngineConstants.Wire.Metadata);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private StoredVector ReadPoint(
        JsonElement hit,
        string storageId,
        VectorSpacePlan plan,
        bool withEmbedding)
    {
        if (!hit.TryGetProperty("_source", out var source) || source.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"{_dialect.DisplayName} point '{storageId}' has no source object.");

        var logicalKey = source.TryGetProperty(SearchEngineConstants.Wire.Id, out var idProp) &&
            idProp.GetString() is { } logical
            ? logical
            : storageId;

        ReadOnlyMemory<float> embedding = ReadOnlyMemory<float>.Empty;
        if (withEmbedding)
        {
            if (!source.TryGetProperty(SearchEngineConstants.Wire.Vector, out var vector) ||
                vector.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException($"{_dialect.DisplayName} point '{logicalKey}' has no vector source.");
            }

            var values = vector.EnumerateArray().Select(static item => item.GetSingle()).ToArray();
            if (values.Length != plan.Dimensions)
                throw new InvalidOperationException(
                    $"{_dialect.DisplayName} point '{logicalKey}' has {values.Length} dimensions; expected {plan.Dimensions}.");
            embedding = values;
        }

        var metadata = source.TryGetProperty(SearchEngineConstants.Wire.Metadata, out var stored)
            ? VectorMetadata.FromJson(stored.GetRawText())
            : null;
        return new StoredVector(new StorageId(storageId, logicalKey), embedding, metadata);
    }

    private WriteOutcome[] ParseWriteOutcomes(JsonDocument? document, int expected)
    {
        var items = BulkItems(document, expected);
        var outcomes = new WriteOutcome[expected];
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i].GetProperty("index");
            var status = item.GetProperty("status").GetInt32();
            if (status == 409)
            {
                throw new AdapterFailureException(
                    AdapterFailureKind.Conflict,
                    "409",
                    retrySafe: false,
                    $"{_dialect.DisplayName} batch save item {i} conflicted (HTTP 409).");
            }

            outcomes[i] = status is >= 200 and < 300
                ? item.GetProperty("result").GetString() == "created"
                    ? WriteOutcome.Inserted
                    : WriteOutcome.Updated
                : throw BulkFailure("save", i, status);
        }
        return outcomes;
    }

    private void ParseDeleteOutcomes(JsonDocument? document, List<int> positions, bool[] removed)
    {
        var items = BulkItems(document, positions.Count);
        for (var i = 0; i < items.Length; i++)
        {
            var position = positions[i];
            var item = items[i].GetProperty("delete");
            var status = item.GetProperty("status").GetInt32();
            var result = item.TryGetProperty("result", out var resultNode) ? resultNode.GetString() : null;
            if (status == 404 || result == "not_found")
                removed[position] = false;
            else if (status == 409)
                throw new AdapterFailureException(
                    AdapterFailureKind.Conflict,
                    "409",
                    retrySafe: false,
                    $"{_dialect.DisplayName} batch delete item {position} conflicted (HTTP 409).");
            else if (status is >= 200 and < 300)
                removed[position] = true;
            else
                throw BulkFailure("delete", position, status);
        }
    }

    private JsonElement[] BulkItems(JsonDocument? document, int expected)
    {
        var root = document?.RootElement
            ?? throw new InvalidOperationException($"{_dialect.DisplayName} returned no bulk receipt.");
        if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"{_dialect.DisplayName} returned an invalid bulk receipt.");
        var output = items.EnumerateArray().ToArray();
        if (output.Length != expected)
            throw new InvalidOperationException(
                $"{_dialect.DisplayName} bulk receipt contains {output.Length} items; expected {expected}.");
        return output;
    }

    private InvalidOperationException BulkFailure(string operation, int index, int status) => new(
        $"{_dialect.DisplayName} batch {operation} item {index} failed with HTTP {status}; earlier item outcomes may have committed.");

    private JsonElement[] Hits(JsonDocument? document)
    {
        var root = document?.RootElement
            ?? throw new InvalidOperationException($"{_dialect.DisplayName} returned no search result.");
        if (!root.TryGetProperty("hits", out var hitRoot) ||
            !hitRoot.TryGetProperty("hits", out var hits) || hits.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException($"{_dialect.DisplayName} returned an invalid search result.");
        }
        return hits.EnumerateArray().ToArray();
    }

    private static string PhysicalIndexToken(string logical)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(logical)))
            .ToLowerInvariant()[..24];
        var readable = new StringBuilder(Math.Min(logical.Length, 190));
        foreach (var value in logical)
        {
            if (readable.Length == 190) break;
            if (value is >= 'A' and <= 'Z') readable.Append((char)(value + ('a' - 'A')));
            else if (value is >= 'a' and <= 'z' or >= '0' and <= '9' || value is '-' or '_' or '.')
                readable.Append(value);
            else readable.Append('-');
        }
        var prefix = readable.ToString().Trim('-', '_', '.');
        if (prefix.Length == 0) prefix = "space";
        return $"koan-{prefix}-{digest}";
    }

    private void DemandRequest(int bytes)
    {
        if (bytes > _options.MaxRequestBytes)
            throw new InvalidOperationException(
                $"{_dialect.DisplayName} request contains {bytes} bytes; configured maximum is {_options.MaxRequestBytes}.");
    }

    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] Bulk(Action<ArrayBufferWriter<byte>> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        write(buffer);
        return buffer.WrittenSpan.ToArray();
    }

    private static void Line(ArrayBufferWriter<byte> buffer, Action<Utf8JsonWriter> write)
    {
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        buffer.GetSpan(1)[0] = (byte)'\n';
        buffer.Advance(1);
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
