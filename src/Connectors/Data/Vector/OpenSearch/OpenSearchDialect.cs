using System.Text.Json;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.SearchEngine;

namespace Koan.Data.Vector.Connector.OpenSearch;

internal sealed class OpenSearchDialect : ISearchEngineVectorDialect
{
    internal static readonly OpenSearchDialect Instance = new();

    public string DisplayName => "OpenSearch";
    public string ProviderName => Infrastructure.Constants.Provider.Name;
    public string HttpClientName => Infrastructure.Constants.HttpClientName;
    public string HealthPath => Infrastructure.Constants.HealthPath;
    public int MaxAttempts => Infrastructure.Constants.Defaults.MaxAttempts;
    public int RetryDelayMilliseconds => Infrastructure.Constants.Defaults.RetryDelayMilliseconds;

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

    public void ValidateEngineMapping(
        VectorSpacePlan plan,
        JsonElement meta,
        JsonElement properties,
        Func<string, InvalidOperationException> wrongShape)
    {
        if (!SearchEngineIndexSchema.HasText(meta, SearchEngineConstants.Wire.Engine, "lucene"))
            throw wrongShape("the Koan space contract metadata is absent or incompatible");
        var spaceType = MapMetricToken(plan.Metric);
        if (!properties.TryGetProperty(SearchEngineConstants.Wire.Vector, out var vector) ||
            !SearchEngineIndexSchema.HasText(vector, "type", "knn_vector") ||
            !vector.TryGetProperty("dimension", out var dimensions) || dimensions.GetInt32() != plan.Dimensions ||
            !vector.TryGetProperty("method", out var method) ||
            !SearchEngineIndexSchema.HasText(method, "name", "hnsw") ||
            !SearchEngineIndexSchema.HasText(method, "engine", "lucene") ||
            !SearchEngineIndexSchema.HasText(method, "space_type", spaceType))
            throw wrongShape("the knn_vector mapping does not match the declared dimension, space, and Lucene HNSW engine");
    }

    public void WriteKnnSearchBody(
        Utf8JsonWriter writer,
        VectorSearchRequest request,
        VectorScope scope,
        int candidates,
        int maxSearchCandidates)
    {
        writer.WriteStartObject();
        writer.WriteNumber("size", candidates);
        writer.WriteBoolean("track_total_hits", false);
        writer.WritePropertyName("query");
        writer.WriteStartObject();
        writer.WritePropertyName("knn");
        writer.WriteStartObject();
        writer.WritePropertyName(SearchEngineConstants.Wire.Vector);
        writer.WriteStartObject();
        writer.WritePropertyName("vector");
        SearchEngineIndexSchema.WriteFloatArray(writer, request.Embedding.Span);
        writer.WriteNumber("k", candidates);
        if (request.Filter is not null || !string.IsNullOrEmpty(scope.Identity))
        {
            writer.WritePropertyName("filter");
            SearchEngineFilter.Write(writer, request.Filter, this, scope.Identity);
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
        SearchEngineIndexSchema.WriteKnnSourceFields(writer);
        writer.WriteEndObject();
    }
}
