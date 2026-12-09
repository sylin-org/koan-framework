using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Redis;
using StackExchange.Redis;

namespace Koan.Data.Vector.Connector.RedisVector;

/// <summary>
/// One Redis Search FLAT index per vector container over the shared Redis connection: <see cref="StorageId"/> is the
/// hash identity, the scope identity is a TAG for hard isolation, and metadata terms live in fixed TAG fields so
/// filtering never alters the index.
/// </summary>
internal sealed class RedisVectorStore<TKey>(
    IConnectionMultiplexer connection,
    RedisVectorOptions options) :
    IVectorStore<TKey>,
    IVectorSpaceShape,
    IFilteredNearest<string>,
    IDisposable
    where TKey : notnull
{
    private int _disposed;

    private IDatabase Data => connection.GetDatabase();

    public double ToCanonical(VectorMetric metric, double nativeScore) => metric switch
    {
        VectorMetric.Cosine => 1d - nativeScore,
        // Redis Search's L2 distance is the squared Euclidean distance.
        VectorMetric.Euclidean => Math.Sqrt(Math.Max(0d, nativeScore)),
        // Redis Search's IP distance is 1 - dot product.
        VectorMetric.DotProduct => 1d - nativeScore,
        _ => throw new NotSupportedException($"RedisVector does not support metric '{metric}'.")
    };

    public FilterSupport Support => RedisVectorSpelling.Instance.Support;
    public string And(IReadOnlyList<string> operands) => RedisVectorSpelling.Instance.And(operands);
    public string Or(IReadOnlyList<string> operands) => RedisVectorSpelling.Instance.Or(operands);
    public string Not(string operand) => RedisVectorSpelling.Instance.Not(operand);
    public string Eq(FilterField field, object? value, bool ignoreCase) => RedisVectorSpelling.Instance.Eq(field, value, ignoreCase);
    public string Ne(FilterField field, object? value, bool ignoreCase) => RedisVectorSpelling.Instance.Ne(field, value, ignoreCase);
    public string In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => RedisVectorSpelling.Instance.In(field, values, ignoreCase);
    public string Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => RedisVectorSpelling.Instance.Nin(field, values, ignoreCase);
    public string Has(FilterField field, object? value, bool ignoreCase) => RedisVectorSpelling.Instance.Has(field, value, ignoreCase);
    public string HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => RedisVectorSpelling.Instance.HasAny(field, values, ignoreCase);
    public string HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => RedisVectorSpelling.Instance.HasAll(field, values, ignoreCase);
    public string HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => RedisVectorSpelling.Instance.HasNone(field, values, ignoreCase);
    public string Size(FilterField field, int size) => RedisVectorSpelling.Instance.Size(field, size);
    public string Exists(FilterField field, bool exists) => RedisVectorSpelling.Instance.Exists(field, exists);

    public async Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var layout = Layout(space);
        var info = await TryInfo(layout, ct).ConfigureAwait(false);
        return info is null ? null : await Shape(layout, info, space.Plan, ct).ConfigureAwait(false);
    }

    public async Task Create(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var layout = Layout(space);
        // Redis Search gives no code for an index that already exists, so the store asks before it creates.
        if (!await IndexExists(layout, ct).ConfigureAwait(false))
            await CreateIndex(layout, space.Plan, ct).ConfigureAwait(false);
        await WriteMarker(layout, space.Plan, ct).ConfigureAwait(false);
    }

    private async Task CreateIndex(IndexLayout layout, VectorSpacePlan plan, CancellationToken ct)
    {
        try
        {
            _ = await Data.ExecuteAsync(
                    Infrastructure.Constants.Commands.Create,
                    layout.Index,
                    "ON", "HASH",
                    "PREFIX", 1, layout.Prefix,
                    "SCHEMA",
                    Infrastructure.Constants.Wire.Scope, "TAG", "SEPARATOR", Infrastructure.Constants.Wire.TagSeparator,
                    Infrastructure.Constants.Wire.Present, "TAG", "SEPARATOR", Infrastructure.Constants.Wire.TagSeparator,
                    Infrastructure.Constants.Wire.Scalar, "TAG", "SEPARATOR", Infrastructure.Constants.Wire.TagSeparator,
                    Infrastructure.Constants.Wire.Elements, "TAG", "SEPARATOR", Infrastructure.Constants.Wire.TagSeparator,
                    Infrastructure.Constants.Wire.Sizes, "TAG", "SEPARATOR", Infrastructure.Constants.Wire.TagSeparator,
                    Infrastructure.Constants.Wire.Embedding, "VECTOR", "FLAT", 6,
                    "TYPE", "FLOAT32",
                    "DIM", plan.Dimensions,
                    "DISTANCE_METRIC", MetricName(plan.Metric))
                .WaitAsync(ct)
                .ConfigureAwait(false);
        }
        catch (RedisServerException)
        {
            // Another host may have created the index between the question and the create; ask again, and keep the
            // failure only when the index is still absent. The caller compares the winner's shape.
            if (!await IndexExists(layout, ct).ConfigureAwait(false)) throw;
        }
    }

    public IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(found);
        var layout = Layout(space);
        var mismatches = new List<ShapeMismatch>();
        if (found.Dimensions != space.Plan.Dimensions)
            mismatches.Add(new ShapeMismatch("Dimensions",
                space.Plan.Dimensions.ToString(CultureInfo.InvariantCulture),
                found.Dimensions.ToString(CultureInfo.InvariantCulture)));
        if (found.Metric != space.Plan.Metric)
            mismatches.Add(new ShapeMismatch("Metric", space.Plan.Metric.ToString(), found.RawMetric ?? "absent"));
        if (found.Details is not { } details) return mismatches;

        Expected(space.Plan, layout.Prefix).ToList().ForEach(item =>
        {
            details.TryGetValue(item.Key, out var actual);
            if (!string.Equals(actual, item.Value, StringComparison.OrdinalIgnoreCase))
                mismatches.Add(new ShapeMismatch(item.Key, item.Value, actual ?? "missing"));
        });
        return mismatches;
    }

    public async Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var outcomes = new WriteOutcome[batch.Items.Count];
        if (outcomes.Length == 0) return outcomes;

        var layout = Layout(space);
        var scope = Scope(space.ScopeIdentity);
        var pipe = Data.CreateBatch();
        var pending = new Task<RedisResult>[batch.Items.Count];
        for (var index = 0; index < batch.Items.Count; index++)
        {
            var item = batch.Items[index];
            pending[index] = pipe.ScriptEvaluateAsync(
                Infrastructure.Constants.Scripts.ReplaceHash,
                [Key(layout, item.Id)],
                HashValues(item, scope));
        }
        pipe.Execute();
        var results = await Task.WhenAll(pending).WaitAsync(ct).ConfigureAwait(false);
        for (var index = 0; index < results.Length; index++)
            outcomes[index] = (long)results[index] == 0 ? WriteOutcome.Inserted : WriteOutcome.Updated;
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

        var layout = Layout(space);
        var pipe = Data.CreateBatch();
        var pending = ids
            .Select(id => pipe.HashGetAsync(
                Key(layout, id),
                withEmbedding
                    ? [Infrastructure.Constants.Wire.Embedding, Infrastructure.Constants.Wire.Metadata, Infrastructure.Constants.Wire.Id]
                    : [Infrastructure.Constants.Wire.Metadata, Infrastructure.Constants.Wire.Id]))
            .ToArray();
        pipe.Execute();
        var values = await Task.WhenAll(pending).WaitAsync(ct).ConfigureAwait(false);
        for (var index = 0; index < values.Length; index++)
            output[index] = Materialize(ids[index], values[index], withEmbedding, space.Plan);
        return output;
    }

    public async Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var removed = new bool[ids.Count];
        if (ids.Count == 0) return removed;

        var layout = Layout(space);
        var pipe = Data.CreateBatch();
        var pending = ids.Select(id => pipe.KeyDeleteAsync(Key(layout, id))).ToArray();
        pipe.Execute();
        var values = await Task.WhenAll(pending).WaitAsync(ct).ConfigureAwait(false);
        for (var index = 0; index < values.Length; index++) removed[index] = values[index];
        return removed;
    }

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        => NearestCore(request, null, space, ct);

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, string filter, VectorSpace space, CancellationToken ct)
        => NearestCore(request, filter, space, ct);

    public Task<long?> Clear(VectorSpace space, CancellationToken ct) => ClearCore(space, null, ct);

    public Task<long?> Clear(VectorSpace space, string scope, CancellationToken ct) => ClearCore(space, scope, ct);

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

    private async Task<IReadOnlyList<NativeHit>> NearestCore(
        NearestRequest request,
        string? filter,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var layout = Layout(space);
        if (await TryInfo(layout, ct).ConfigureAwait(false) is null) return [];

        var query = Combine(Scope(space.ScopeIdentity), filter) +
                    $" =>[KNN {request.Candidates} @{Infrastructure.Constants.Wire.Embedding} $BLOB AS {Infrastructure.Constants.Wire.Distance}]";
        var result = await Data.ExecuteAsync(
                Infrastructure.Constants.Commands.Search,
                layout.Index,
                query,
                "PARAMS", 2, "BLOB", EmbeddingBytes(request.Embedding.Span),
                "SORTBY", Infrastructure.Constants.Wire.Distance, "ASC",
                "RETURN", 4,
                Infrastructure.Constants.Wire.Id,
                Infrastructure.Constants.Wire.Storage,
                Infrastructure.Constants.Wire.Metadata,
                Infrastructure.Constants.Wire.Distance,
                "LIMIT", 0, request.Candidates,
                "DIALECT", 2)
            .WaitAsync(ct)
            .ConfigureAwait(false);

        return ParseSearch(result)
            .Select(item => new NativeHit(
                new StorageId(item.Storage, item.LogicalId),
                item.Distance,
                string.IsNullOrWhiteSpace(item.Metadata) ? null : VectorMetadata.FromJson(item.Metadata)))
            .ToArray();
    }

    private async Task<long?> ClearCore(VectorSpace space, string? scopeFilter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        ThrowIfDisposed();
        var layout = Layout(space);
        if (await TryInfo(layout, ct).ConfigureAwait(false) is null) return 0;

        var query = Combine(Scope(space.ScopeIdentity), scopeFilter);
        long removed = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var result = await Data.ExecuteAsync(
                    Infrastructure.Constants.Commands.Search,
                    layout.Index,
                    query,
                    "NOCONTENT",
                    "LIMIT", 0, options.MaxBatchPoints,
                    "DIALECT", 2)
                .WaitAsync(ct)
                .ConfigureAwait(false);
            var keys = ParseDocumentKeys(result);
            if (keys.Count == 0) return removed;
            var pipe = Data.CreateBatch();
            var pending = keys.Select(key => pipe.KeyDeleteAsync(key)).ToArray();
            pipe.Execute();
            var deleted = await Task.WhenAll(pending).WaitAsync(ct).ConfigureAwait(false);
            removed += deleted.Count(static value => value);
        }
    }

    private static RedisValue[] HashValues(VectorWriteItem item, string scope)
    {
        var projection = RedisVectorSpelling.Project(item.Metadata);
        var values = new List<RedisValue>(14)
        {
            Infrastructure.Constants.Wire.Id, item.Id.LogicalKey,
            Infrastructure.Constants.Wire.Storage, item.Id.Value,
            Infrastructure.Constants.Wire.Scope, scope,
            Infrastructure.Constants.Wire.Embedding, EmbeddingBytes(item.Embedding.Span)
        };
        if (VectorMetadata.ToJson(item.Metadata) is { } metadata)
        {
            values.Add(Infrastructure.Constants.Wire.Metadata);
            values.Add(metadata);
        }
        Add(values, Infrastructure.Constants.Wire.Present, projection.Present);
        Add(values, Infrastructure.Constants.Wire.Scalar, projection.Scalar);
        Add(values, Infrastructure.Constants.Wire.Elements, projection.Elements);
        Add(values, Infrastructure.Constants.Wire.Sizes, projection.Sizes);
        return values.ToArray();
    }

    private static void Add(ICollection<RedisValue> values, string field, string value)
    {
        if (value.Length == 0) return;
        values.Add(field);
        values.Add(value);
    }

    private static StoredVector? Materialize(
        StorageId requested,
        IReadOnlyList<RedisValue> values,
        bool withEmbedding,
        VectorSpacePlan plan)
    {
        if (values.Count == 0) return null;
        var offset = withEmbedding ? 1 : 0;
        if (withEmbedding)
        {
            if (values[0].IsNull) return null;
            if ((byte[]?)values[0] is not { } bytes || bytes.Length != plan.Dimensions * sizeof(float))
                throw new InvalidOperationException(
                    $"RedisVector returned an invalid embedding for space '{plan.Name}'. Expected {plan.Dimensions} FLOAT32 values.");
        }
        var metadata = values.Count > offset && !values[offset].IsNull
            ? VectorMetadata.FromJson(values[offset].ToString())
            : null;
        var logical = values.Count > offset + 1 && !values[offset + 1].IsNull
            ? values[offset + 1].ToString()
            : requested.LogicalKey;
        return new StoredVector(
            new StorageId(requested.Value, logical),
            withEmbedding ? Decode(values[0]) : ReadOnlyMemory<float>.Empty,
            metadata);
    }

    private static ReadOnlyMemory<float> Decode(RedisValue value)
    {
        var bytes = (byte[]?)value
            ?? throw new InvalidOperationException("RedisVector returned a null embedding.");
        var embedding = new float[bytes.Length / sizeof(float)];
        for (var index = 0; index < embedding.Length; index++)
        {
            embedding[index] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(index * sizeof(float), sizeof(float)));
            if (!float.IsFinite(embedding[index]))
                throw new InvalidOperationException("RedisVector returned a non-finite embedding value.");
        }
        return embedding;
    }

    private async Task<RedisResult?> TryInfo(IndexLayout layout, CancellationToken ct)
    {
        // Redis Search gives no code for an unknown index, so the store asks for the index list before FT.INFO.
        if (!await IndexExists(layout, ct).ConfigureAwait(false)) return null;
        return await Data.ExecuteAsync(Infrastructure.Constants.Commands.Info, layout.Index)
            .WaitAsync(ct)
            .ConfigureAwait(false);
    }

    private async Task<bool> IndexExists(IndexLayout layout, CancellationToken ct)
    {
        var indexes = await Data.ExecuteAsync(Infrastructure.Constants.Commands.List)
            .WaitAsync(ct)
            .ConfigureAwait(false);
        for (var index = 0; index < indexes.Length; index++)
        {
            if (string.Equals((string?)indexes[index], layout.Index, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private async Task<NativeShape> Shape(
        IndexLayout layout,
        RedisResult info,
        VectorSpacePlan plan,
        CancellationToken ct)
    {
        var attributes = Attributes(layout, info);
        var definition = Definition(layout, info);
        var embedding = attributes.TryGetValue(Infrastructure.Constants.Wire.Embedding, out var descriptor)
            ? descriptor
            : new Dictionary<string, RedisResult>(StringComparer.OrdinalIgnoreCase);
        var rawMetric = Value(embedding, "distance_metric");
        VectorMetric? metric = rawMetric.ToUpperInvariant() switch
        {
            "COSINE" => VectorMetric.Cosine,
            "L2" => VectorMetric.Euclidean,
            "IP" => VectorMetric.DotProduct,
            _ => null
        };
        var dimensions = int.TryParse(Value(embedding, "dim"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;

        var details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Algorithm"] = Value(embedding, "algorithm"),
            ["DataType"] = Value(embedding, "data_type"),
            ["KeyType"] = definition.KeyType,
            ["Prefix"] = definition.PrefixCount == 1 ? definition.Prefix : $"{definition.PrefixCount}:{definition.Prefix}"
        };
        foreach (var (field, _) in Required)
            details[$"Field:{field}"] = attributes.TryGetValue(field, out var found)
                ? FieldForm(found)
                : "missing";

        if (await ReadMarker(layout, ct).ConfigureAwait(false) is { } marker)
        {
            details["MarkerVersion"] = marker.Version;
            details["MarkerSpace"] = marker.Space;
            details["MarkerDimensions"] = marker.Dimensions.ToString(CultureInfo.InvariantCulture);
            details["MarkerMetric"] = marker.Metric;
            details["MarkerModel"] = marker.Model ?? "<none>";
        }
        else
        {
            foreach (var key in new[] { "MarkerVersion", "MarkerSpace", "MarkerDimensions", "MarkerMetric", "MarkerModel" })
                details[key] = "missing";
        }

        return new NativeShape(dimensions, metric, rawMetric, details);
    }

    private static IEnumerable<KeyValuePair<string, string>> Expected(VectorSpacePlan plan, string prefix)
    {
        yield return new("KeyType", "HASH");
        yield return new("Prefix", prefix);
        yield return new("Algorithm", "FLAT");
        yield return new("DataType", "FLOAT32");
        foreach (var (field, form) in Required) yield return new($"Field:{field}", form);
        yield return new("MarkerVersion", Infrastructure.Constants.Wire.MarkerVersion);
        yield return new("MarkerSpace", plan.Name);
        yield return new("MarkerDimensions", plan.Dimensions.ToString(CultureInfo.InvariantCulture));
        yield return new("MarkerMetric", plan.Metric.ToString());
        yield return new("MarkerModel", plan.Model ?? "<none>");
    }

    private static readonly (string Field, string Form)[] Required =
    [
        (Infrastructure.Constants.Wire.Scope, "TAG|"),
        (Infrastructure.Constants.Wire.Present, "TAG|"),
        (Infrastructure.Constants.Wire.Scalar, "TAG|"),
        (Infrastructure.Constants.Wire.Elements, "TAG|"),
        (Infrastructure.Constants.Wire.Sizes, "TAG|"),
        (Infrastructure.Constants.Wire.Embedding, "VECTOR")
    ];

    private static (string KeyType, string Prefix, int PrefixCount) Definition(IndexLayout layout, RedisResult info)
    {
        try
        {
            var root = info.ToDictionary(StringComparer.OrdinalIgnoreCase);
            var definition = root["index_definition"].ToDictionary(StringComparer.OrdinalIgnoreCase);
            var prefixes = definition["prefixes"];
            return (
                Text(definition["key_type"]),
                prefixes.Length > 0 ? Text(prefixes[0]) : string.Empty,
                prefixes.Length);
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidCastException or IndexOutOfRangeException)
        {
            throw new InvalidOperationException(
                $"RedisVector index '{layout.Index}' returned an FT.INFO definition that cannot be interpreted.", error);
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, RedisResult>> Attributes(
        IndexLayout layout,
        RedisResult info)
    {
        try
        {
            var root = info.ToDictionary(StringComparer.OrdinalIgnoreCase);
            var attributes = new Dictionary<string, IReadOnlyDictionary<string, RedisResult>>(StringComparer.OrdinalIgnoreCase);
            var list = root["attributes"];
            for (var index = 0; index < list.Length; index++)
            {
                var descriptor = list[index].ToDictionary(StringComparer.OrdinalIgnoreCase);
                var identifier = descriptor.TryGetValue("identifier", out var value)
                    ? Text(value)
                    : descriptor.TryGetValue("attribute", out value) ? Text(value) : string.Empty;
                if (identifier.Length > 0) attributes[identifier] = descriptor;
            }
            return attributes;
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidCastException or IndexOutOfRangeException)
        {
            throw new InvalidOperationException(
                $"RedisVector index '{layout.Index}' returned an FT.INFO shape that cannot be interpreted.", error);
        }
    }

    private static string FieldForm(IReadOnlyDictionary<string, RedisResult> descriptor)
    {
        var type = Value(descriptor, "type");
        if (!string.Equals(type, "TAG", StringComparison.OrdinalIgnoreCase)) return type;
        var separator = Value(descriptor, "separator");
        return separator == Infrastructure.Constants.Wire.TagSeparator ? "TAG|" : $"TAG(separator={separator})";
    }

    private static string Value(IReadOnlyDictionary<string, RedisResult> values, string key) =>
        values.TryGetValue(key, out var value) ? Text(value) : string.Empty;

    private static string Text(RedisResult result) => result.IsNull ? string.Empty : (string?)result ?? string.Empty;

    private async Task<PlanMarker?> ReadMarker(IndexLayout layout, CancellationToken ct)
    {
        var value = await Data.StringGetAsync(layout.Marker).WaitAsync(ct).ConfigureAwait(false);
        if (value.IsNull) return null;
        try
        {
            return JsonSerializer.Deserialize<PlanMarker>(value.ToString());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Task WriteMarker(IndexLayout layout, VectorSpacePlan plan, CancellationToken ct) =>
        Data.StringSetAsync(
                layout.Marker,
                JsonSerializer.Serialize(new PlanMarker(
                    Infrastructure.Constants.Wire.MarkerVersion,
                    layout.Index,
                    layout.Prefix,
                    plan.Name,
                    plan.Dimensions,
                    plan.Metric.ToString(),
                    plan.Model)),
                when: When.NotExists)
            .WaitAsync(ct);

    private IndexLayout Layout(VectorSpace space)
    {
        ThrowIfDisposed();
        var container = space.Container.Value;
        return new IndexLayout(
            Infrastructure.Constants.Wire.IndexPrefix + container,
            Infrastructure.Constants.Wire.KeyPrefixStart + container + Infrastructure.Constants.Wire.KeyPrefixEnd,
            Infrastructure.Constants.Wire.MarkerPrefix + container);
    }

    private static RedisKey Key(IndexLayout layout, StorageId id) => layout.Prefix + id.Value;

    private static string Scope(string identity) =>
        string.IsNullOrEmpty(identity) ? "0" : identity;

    private static string Scope(VectorSpace space) => Scope(space.ScopeIdentity);

    private static string Combine(string scope, string? filter)
    {
        var scoped = $"@{Infrastructure.Constants.Wire.Scope}:{{{scope}}}";
        return string.IsNullOrEmpty(filter) || filter == "*"
            ? scoped
            : $"({scoped} {filter})";
    }

    private static string MetricName(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "COSINE",
        VectorMetric.Euclidean => "L2",
        VectorMetric.DotProduct => "IP",
        _ => throw new NotSupportedException($"RedisVector does not support metric '{metric}'.")
    };

    private static byte[] EmbeddingBytes(ReadOnlySpan<float> embedding)
    {
        var bytes = new byte[embedding.Length * sizeof(float)];
        for (var index = 0; index < embedding.Length; index++)
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * sizeof(float), sizeof(float)), embedding[index]);
        return bytes;
    }

    private IReadOnlyList<SearchRow> ParseSearch(RedisResult result)
    {
        if (result.Resp3Type == ResultType.Map)
            return ParseSearchMap(result);

        if (result.Length == 0) return [];
        var rows = new List<SearchRow>(Math.Min(ResultCount(result), options.MaxSearchCandidates));
        for (var index = 1; index + 1 < result.Length; index += 2)
            rows.Add(ParseSearchFields(result[index + 1]));
        return rows;
    }

    private IReadOnlyList<SearchRow> ParseSearchMap(RedisResult result)
    {
        var envelope = result.ToDictionary(StringComparer.OrdinalIgnoreCase);
        var count = ResultCount(envelope);
        if (!envelope.TryGetValue("results", out var documents))
        {
            if (count == 0) return [];
            throw MalformedSearchResponse();
        }

        var rows = new List<SearchRow>(Math.Min(count, options.MaxSearchCandidates));
        for (var index = 0; index < documents.Length; index++)
        {
            var document = documents[index].ToDictionary(StringComparer.OrdinalIgnoreCase);
            if (!document.TryGetValue("extra_attributes", out var fields))
                throw MalformedSearchResponse();
            rows.Add(ParseSearchFields(fields));
        }
        return rows;
    }

    private static SearchRow ParseSearchFields(RedisResult fields)
    {
        if (fields.IsNull || fields.Length == 0)
            throw MalformedSearchResponse();

        string? logical = null;
        string? storage = null;
        string? metadata = null;
        double? distance = null;
        var values = fields.Resp3Type == ResultType.Map
            ? fields.ToDictionary(StringComparer.Ordinal)
            : null;
        if (values is not null)
        {
            if (values.TryGetValue(Infrastructure.Constants.Wire.Id, out var value)) logical = Text(value);
            if (values.TryGetValue(Infrastructure.Constants.Wire.Storage, out value)) storage = Text(value);
            if (values.TryGetValue(Infrastructure.Constants.Wire.Metadata, out value)) metadata = Text(value);
            if (values.TryGetValue(Infrastructure.Constants.Wire.Distance, out value) &&
                double.TryParse(Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                distance = parsed;
        }
        else
        {
            for (var field = 0; field + 1 < fields.Length; field += 2)
            {
                var name = Text(fields[field]);
                var value = fields[field + 1];
                if (name == Infrastructure.Constants.Wire.Id) logical = Text(value);
                else if (name == Infrastructure.Constants.Wire.Storage) storage = Text(value);
                else if (name == Infrastructure.Constants.Wire.Metadata) metadata = Text(value);
                else if (name == Infrastructure.Constants.Wire.Distance &&
                         double.TryParse(Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                    distance = parsed;
            }
        }

        if (logical is null || storage is null || distance is null || !double.IsFinite(distance.Value))
            throw MalformedSearchResponse();
        return new SearchRow(logical, storage, metadata, distance.Value);
    }

    private static IReadOnlyList<RedisKey> ParseDocumentKeys(RedisResult result)
    {
        if (result.Resp3Type == ResultType.Map)
        {
            var envelope = result.ToDictionary(StringComparer.OrdinalIgnoreCase);
            var count = ResultCount(envelope);
            if (!envelope.TryGetValue("results", out var documents))
            {
                if (count == 0) return [];
                throw MalformedSearchResponse();
            }

            var mappedKeys = new List<RedisKey>(Math.Min(count, documents.Length));
            for (var index = 0; index < documents.Length; index++)
            {
                var document = documents[index].ToDictionary(StringComparer.OrdinalIgnoreCase);
                if (!document.TryGetValue("id", out var key) || key.IsNull)
                    throw MalformedSearchResponse();
                mappedKeys.Add((RedisKey)key);
            }
            return mappedKeys;
        }

        if (result.Length <= 1) return [];
        var keys = new List<RedisKey>(result.Length - 1);
        for (var index = 1; index < result.Length; index++)
            keys.Add((RedisKey)result[index]);
        return keys;
    }

    private static int ResultCount(RedisResult result) => result.Resp3Type == ResultType.Map
        ? ResultCount(result.ToDictionary(StringComparer.OrdinalIgnoreCase))
        : result.Length == 0 ? 0 : checked((int)(long)result[0]);

    private static int ResultCount(IReadOnlyDictionary<string, RedisResult> envelope)
    {
        if (!envelope.TryGetValue("total_results", out var count) || count.IsNull)
            throw MalformedSearchResponse();
        return checked((int)(long)count);
    }

    private static InvalidOperationException MalformedSearchResponse() =>
        new("RedisVector received a malformed FT.SEARCH response.");

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private sealed record IndexLayout(string Index, string Prefix, string Marker);

    private sealed record PlanMarker(
        string Version,
        string Index,
        string Prefix,
        string Space,
        int Dimensions,
        string Metric,
        string? Model);

    private sealed record SearchRow(string LogicalId, string Storage, string? Metadata, double Distance);
}
