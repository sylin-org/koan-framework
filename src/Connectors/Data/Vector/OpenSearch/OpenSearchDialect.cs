using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.SearchEngine;

namespace Koan.Data.Vector.Connector.OpenSearch;

internal sealed class OpenSearchDialect : ISearchEngineVectorDialect
{
    private const string EngineValidKey = "knn_vector_valid";
    internal static readonly OpenSearchDialect Instance = new();

    public string DisplayName => "OpenSearch";
    public string ProviderName => Infrastructure.Constants.Provider.Name;

    public string MapMetricToken(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "cosinesimil",
        VectorMetric.Euclidean => "l2",
        VectorMetric.DotProduct => "innerproduct",
        _ => throw new NotSupportedException($"OpenSearch does not support metric '{metric}'.")
    };

    public void WriteIndexDefinition(Utf8JsonWriter writer, VectorSpacePlan plan, string alias)
    {
        var spaceType = MapMetricToken(plan.Metric);
        writer.WriteStartObject();
        writer.WritePropertyName("settings");
        writer.WriteStartObject();
        writer.WritePropertyName("index");
        writer.WriteStartObject();
        writer.WriteBoolean("knn", true);
        writer.WriteNumber("number_of_shards", 1);
        writer.WriteNumber("number_of_replicas", 0);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WritePropertyName("mappings");
        writer.WriteStartObject();
        writer.WriteBoolean("dynamic", false);
        SearchEngineIndexSchema.WriteMeta(writer, plan, spaceType,
            meta => meta.WriteString(SearchEngineConstants.Wire.Engine, "lucene"));
        SearchEngineIndexSchema.WriteCommonProperties(writer, vector =>
        {
            vector.WriteString("type", "knn_vector");
            vector.WriteNumber("dimension", plan.Dimensions);
            vector.WritePropertyName("method");
            vector.WriteStartObject();
            vector.WriteString("name", "hnsw");
            vector.WriteString("engine", "lucene");
            vector.WriteString("space_type", spaceType);
            vector.WriteEndObject();
        });
        writer.WriteEndObject();
        SearchEngineIndexSchema.WriteAlias(writer, alias);
        writer.WriteEndObject();
    }

    public NativeShape DescribeEngineMapping(VectorSpacePlan plan, JsonElement meta, JsonElement properties)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (meta.TryGetProperty(SearchEngineConstants.Wire.Model, out var modelProp) &&
            modelProp.ValueKind == JsonValueKind.String &&
            modelProp.GetString() is { } modelValue)
        {
            details[SearchEngineConstants.Wire.Model] = modelValue;
        }

        if (!SearchEngineIndexSchema.HasText(meta, SearchEngineConstants.Wire.Engine, "lucene") ||
            !properties.TryGetProperty(SearchEngineConstants.Wire.Vector, out var vector) ||
            vector.ValueKind != JsonValueKind.Object ||
            !SearchEngineIndexSchema.HasText(vector, "type", "knn_vector") ||
            !vector.TryGetProperty("method", out var method) ||
            method.ValueKind != JsonValueKind.Object ||
            !SearchEngineIndexSchema.HasText(method, "name", "hnsw") ||
            !SearchEngineIndexSchema.HasText(method, "engine", "lucene"))
        {
            details[EngineValidKey] = "false";
            return new NativeShape(0, null, "absent", details);
        }

        var dimensions = vector.TryGetProperty("dimension", out var dimProp) && dimProp.TryGetInt32(out var d) ? d : 0;
        var rawMetric = method.TryGetProperty("space_type", out var spaceProp) ? spaceProp.GetString() : null;
        VectorMetric? metric = rawMetric?.ToLowerInvariant() switch
        {
            "cosinesimil" => VectorMetric.Cosine,
            "l2" => VectorMetric.Euclidean,
            "innerproduct" => VectorMetric.DotProduct,
            _ => null
        };
        details[EngineValidKey] = "true";
        return new NativeShape(dimensions, metric, rawMetric, details);
    }

    public void ValidateEngineMapping(VectorSpacePlan plan, NativeShape found, IList<ShapeMismatch> mismatches)
    {
        if (found.Details is not null &&
            found.Details.TryGetValue(EngineValidKey, out var valid) &&
            !string.Equals(valid, "true", StringComparison.Ordinal))
        {
            mismatches.Add(new ShapeMismatch("VectorMapping", "knn_vector (hnsw/lucene)", "incompatible"));
        }
    }

    public void WriteKnnSearchBody(
        Utf8JsonWriter writer,
        NearestRequest request,
        VectorSpace space,
        JsonObject? combinedFilter,
        int maxSearchCandidates)
    {
        writer.WriteStartObject();
        writer.WriteNumber("size", request.Candidates);
        writer.WriteBoolean("track_total_hits", false);
        writer.WritePropertyName("query");
        writer.WriteStartObject();
        writer.WritePropertyName("knn");
        writer.WriteStartObject();
        writer.WritePropertyName(SearchEngineConstants.Wire.Vector);
        writer.WriteStartObject();
        writer.WritePropertyName("vector");
        SearchEngineIndexSchema.WriteFloatArray(writer, request.Embedding.Span);
        writer.WriteNumber("k", request.Candidates);
        if (combinedFilter is not null)
        {
            writer.WritePropertyName("filter");
            combinedFilter.WriteTo(writer);
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        SearchEngineIndexSchema.WriteKnnSourceFields(writer);
        writer.WriteEndObject();
    }
}
