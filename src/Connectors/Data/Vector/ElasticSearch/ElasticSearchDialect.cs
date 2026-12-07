using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.SearchEngine;

namespace Koan.Data.Vector.Connector.ElasticSearch;

internal sealed class ElasticSearchDialect : ISearchEngineVectorDialect
{
    private const string EngineValidKey = "dense_vector_valid";
    internal static readonly ElasticSearchDialect Instance = new();

    public string DisplayName => "Elasticsearch";
    public string ProviderName => Infrastructure.Constants.Provider.Name;

    public string MapMetricToken(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "cosine",
        VectorMetric.Euclidean => "l2_norm",
        VectorMetric.DotProduct => "max_inner_product",
        _ => throw new NotSupportedException($"Elasticsearch does not support metric '{metric}'.")
    };

    public void WriteIndexDefinition(Utf8JsonWriter writer, VectorSpacePlan plan, string alias)
    {
        var similarity = MapMetricToken(plan.Metric);
        writer.WriteStartObject();
        writer.WritePropertyName("settings");
        writer.WriteStartObject();
        writer.WritePropertyName("index");
        writer.WriteStartObject();
        writer.WriteNumber("number_of_shards", 1);
        writer.WriteNumber("number_of_replicas", 0);
        writer.WritePropertyName("mapping");
        writer.WriteStartObject();
        writer.WriteBoolean("exclude_source_vectors", false);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WritePropertyName("mappings");
        writer.WriteStartObject();
        writer.WriteBoolean("dynamic", false);
        SearchEngineIndexSchema.WriteMeta(writer, plan, similarity);
        SearchEngineIndexSchema.WriteCommonProperties(writer, vector =>
        {
            vector.WriteString("type", "dense_vector");
            vector.WriteNumber("dims", plan.Dimensions);
            vector.WriteBoolean("index", true);
            vector.WriteString("similarity", similarity);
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

        if (!properties.TryGetProperty(SearchEngineConstants.Wire.Vector, out var vector) ||
            vector.ValueKind != JsonValueKind.Object ||
            !SearchEngineIndexSchema.HasText(vector, "type", "dense_vector"))
        {
            details[EngineValidKey] = "false";
            return new NativeShape(0, null, "absent", details);
        }

        var dimensions = vector.TryGetProperty("dims", out var dimsProp) && dimsProp.TryGetInt32(out var d) ? d : 0;
        var rawMetric = vector.TryGetProperty("similarity", out var simProp) ? simProp.GetString() : null;
        VectorMetric? metric = rawMetric?.ToLowerInvariant() switch
        {
            "cosine" => VectorMetric.Cosine,
            "l2_norm" => VectorMetric.Euclidean,
            "max_inner_product" => VectorMetric.DotProduct,
            _ => null
        };
        var indexed = vector.TryGetProperty("index", out var indexProp) && indexProp.ValueKind == JsonValueKind.True;
        details[EngineValidKey] = indexed ? "true" : "false";
        return new NativeShape(dimensions, metric, rawMetric, details);
    }

    public void ValidateEngineMapping(VectorSpacePlan plan, NativeShape found, IList<ShapeMismatch> mismatches)
    {
        if (found.Details is not null &&
            found.Details.TryGetValue(EngineValidKey, out var valid) &&
            !string.Equals(valid, "true", StringComparison.Ordinal))
        {
            mismatches.Add(new ShapeMismatch("VectorMapping", "indexed dense_vector", "invalid or unindexed"));
        }
    }

    public void WriteKnnSearchBody(
        Utf8JsonWriter writer,
        NearestRequest request,
        VectorSpace space,
        JsonObject? combinedFilter,
        int maxSearchCandidates)
    {
        var nativeCandidates = Math.Min(maxSearchCandidates, Math.Max(request.Candidates, checked(request.Candidates * 4)));
        writer.WriteStartObject();
        writer.WriteNumber("size", request.Candidates);
        writer.WriteBoolean("track_total_hits", false);
        writer.WritePropertyName("knn");
        writer.WriteStartObject();
        writer.WriteString("field", SearchEngineConstants.Wire.Vector);
        writer.WritePropertyName("query_vector");
        SearchEngineIndexSchema.WriteFloatArray(writer, request.Embedding.Span);
        writer.WriteNumber("k", request.Candidates);
        writer.WriteNumber("num_candidates", nativeCandidates);
        if (combinedFilter is not null)
        {
            writer.WritePropertyName("filter");
            combinedFilter.WriteTo(writer);
        }
        writer.WriteEndObject();
        SearchEngineIndexSchema.WriteKnnSourceFields(writer);
        writer.WriteEndObject();
    }
}
