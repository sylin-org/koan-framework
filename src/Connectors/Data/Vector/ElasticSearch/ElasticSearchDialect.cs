using System.Text.Json;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.SearchEngine;

namespace Koan.Data.Vector.Connector.ElasticSearch;

internal sealed class ElasticSearchDialect : ISearchEngineVectorDialect
{
    internal static readonly ElasticSearchDialect Instance = new();

    public string DisplayName => "Elasticsearch";
    public string ProviderName => Infrastructure.Constants.Provider.Name;
    public string HttpClientName => Infrastructure.Constants.HttpClientName;
    public string HealthPath => Infrastructure.Constants.HealthPath;
    public int MaxAttempts => Infrastructure.Constants.Defaults.MaxAttempts;
    public int RetryDelayMilliseconds => Infrastructure.Constants.Defaults.RetryDelayMilliseconds;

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

    public void ValidateEngineMapping(
        VectorSpacePlan plan,
        JsonElement meta,
        JsonElement properties,
        Func<string, InvalidOperationException> wrongShape)
    {
        var similarity = MapMetricToken(plan.Metric);
        if (!properties.TryGetProperty(SearchEngineConstants.Wire.Vector, out var vector) ||
            !SearchEngineIndexSchema.HasText(vector, "type", "dense_vector") ||
            !vector.TryGetProperty("dims", out var dimensions) || dimensions.GetInt32() != plan.Dimensions ||
            !SearchEngineIndexSchema.HasText(vector, "similarity", similarity))
            throw wrongShape($"the dense vector mapping does not match {plan.Dimensions} dimensions and {similarity}");
    }

    public void WriteKnnSearchBody(
        Utf8JsonWriter writer,
        VectorSearchRequest request,
        VectorScope scope,
        int candidates,
        int maxSearchCandidates)
    {
        var nativeCandidates = Math.Min(maxSearchCandidates, Math.Max(candidates, checked(candidates * 4)));
        writer.WriteStartObject();
        writer.WriteNumber("size", candidates);
        writer.WriteBoolean("track_total_hits", false);
        writer.WritePropertyName("knn");
        writer.WriteStartObject();
        writer.WriteString("field", SearchEngineConstants.Wire.Vector);
        writer.WritePropertyName("query_vector");
        SearchEngineIndexSchema.WriteFloatArray(writer, request.Embedding.Span);
        writer.WriteNumber("k", candidates);
        writer.WriteNumber("num_candidates", nativeCandidates);
        if (request.Filter is not null || !string.IsNullOrEmpty(scope.Identity))
        {
            writer.WritePropertyName("filter");
            SearchEngineFilter.Write(writer, request.Filter, this, scope.Identity);
        }
        writer.WriteEndObject();
        SearchEngineIndexSchema.WriteKnnSourceFields(writer);
        writer.WriteEndObject();
    }
}
