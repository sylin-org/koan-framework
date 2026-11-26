using System.Buffers;
using System.Text.Json;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Connector.OpenSearch;
using Koan.Data.Vector.SearchEngine;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.OpenSearch.Tests;

/// <summary>Fast non-Docker unit tests for <see cref="OpenSearchDialect"/> and <see cref="SearchEngineFilter"/>.</summary>
public sealed class OpenSearchDialectAndFilterUnitSpec
{
    [Fact]
    public void Dialect_exposes_opensearch_identity_and_metric_tokens()
    {
        var dialect = OpenSearchDialect.Instance;

        Assert.Equal("OpenSearch", dialect.DisplayName);
        Assert.Equal("opensearch", dialect.ProviderName);
        Assert.Equal("opensearch", dialect.HttpClientName);
        Assert.Equal("/_cluster/health", dialect.HealthPath);
        Assert.Equal(6, dialect.MaxAttempts);
        Assert.Equal(100, dialect.RetryDelayMilliseconds);
        Assert.Equal("cosinesimil", dialect.MapMetricToken(VectorMetric.Cosine));
        Assert.Equal("l2", dialect.MapMetricToken(VectorMetric.Euclidean));
        Assert.Equal("innerproduct", dialect.MapMetricToken(VectorMetric.DotProduct));
    }

    [Fact]
    public void WriteIndexDefinition_produces_knn_vector_lucene_mapping_and_write_alias()
    {
        var plan = new VectorSpacePlan("Default", "articles", 384, VectorMetric.Cosine, VectorVisibility.Session, "bge-small");
        using var doc = Serialize(writer => OpenSearchDialect.Instance.WriteIndexDefinition(writer, plan, "koan-articles-abc"));
        var root = doc.RootElement;

        var indexSettings = root.GetProperty("settings").GetProperty("index");
        Assert.True(indexSettings.GetProperty("knn").GetBoolean());
        Assert.Equal(1, indexSettings.GetProperty("number_of_shards").GetInt32());
        Assert.Equal(0, indexSettings.GetProperty("number_of_replicas").GetInt32());

        var mappings = root.GetProperty("mappings");
        Assert.False(mappings.GetProperty("dynamic").GetBoolean());

        var meta = mappings.GetProperty("_meta");
        Assert.Equal(SearchEngineConstants.Wire.ContractVersion, meta.GetProperty(SearchEngineConstants.Wire.Contract).GetString());
        Assert.Equal("articles", meta.GetProperty(SearchEngineConstants.Wire.Space).GetString());
        Assert.Equal("cosinesimil", meta.GetProperty(SearchEngineConstants.Wire.Metric).GetString());
        Assert.Equal("lucene", meta.GetProperty(SearchEngineConstants.Wire.Engine).GetString());
        Assert.Equal("bge-small", meta.GetProperty(SearchEngineConstants.Wire.Model).GetString());

        var vector = mappings.GetProperty("properties").GetProperty(SearchEngineConstants.Wire.Vector);
        Assert.Equal("knn_vector", vector.GetProperty("type").GetString());
        Assert.Equal(384, vector.GetProperty("dimension").GetInt32());
        var method = vector.GetProperty("method");
        Assert.Equal("hnsw", method.GetProperty("name").GetString());
        Assert.Equal("lucene", method.GetProperty("engine").GetString());
        Assert.Equal("cosinesimil", method.GetProperty("space_type").GetString());

        Assert.True(root.GetProperty("aliases").GetProperty("koan-articles-abc").GetProperty("is_write_index").GetBoolean());
    }

    [Fact]
    public void ValidateEngineMapping_accepts_matching_shape_and_rejects_mismatch()
    {
        var plan = new VectorSpacePlan("Default", "articles", 384, VectorMetric.DotProduct, VectorVisibility.Session);
        using var validDoc = Serialize(writer => OpenSearchDialect.Instance.WriteIndexDefinition(writer, plan, "koan-articles-abc"));
        var mappings = validDoc.RootElement.GetProperty("mappings");
        OpenSearchDialect.Instance.ValidateEngineMapping(
            plan,
            mappings.GetProperty("_meta"),
            mappings.GetProperty("properties"),
            reason => new InvalidOperationException(reason));

        var wrongPlan = new VectorSpacePlan("Default", "articles", 768, VectorMetric.DotProduct, VectorVisibility.Session);
        var error = Assert.Throws<InvalidOperationException>(() =>
            OpenSearchDialect.Instance.ValidateEngineMapping(
                wrongPlan,
                mappings.GetProperty("_meta"),
                mappings.GetProperty("properties"),
                reason => new InvalidOperationException(reason)));
        Assert.Contains("knn_vector mapping", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteKnnSearchBody_writes_query_knn_vector_and_filter()
    {
        var request = new VectorSearchRequest(
            new float[] { 0.1f, 0.2f, 0.3f },
            Top: 5,
            Filter: Filter.Eq("Category", "docs"));
        var scope = VectorScope.Unscoped with { Identity = "tenant:a" };

        using var doc = Serialize(writer =>
            OpenSearchDialect.Instance.WriteKnnSearchBody(writer, request, scope, candidates: 6, maxSearchCandidates: 100));
        var root = doc.RootElement;

        Assert.Equal(6, root.GetProperty("size").GetInt32());
        Assert.False(root.GetProperty("track_total_hits").GetBoolean());
        Assert.False(root.TryGetProperty("knn", out _));

        var knnVector = root.GetProperty("query").GetProperty("knn").GetProperty(SearchEngineConstants.Wire.Vector);
        Assert.Equal(3, knnVector.GetProperty("vector").GetArrayLength());
        Assert.Equal(6, knnVector.GetProperty("k").GetInt32());

        var filterArray = knnVector.GetProperty("filter").GetProperty("bool").GetProperty("filter");
        Assert.Equal(2, filterArray.GetArrayLength());
        Assert.Equal("tenant:a", filterArray[0].GetProperty("term").GetProperty(SearchEngineConstants.Wire.Scope).GetString());
        Assert.Equal($"{SearchEngineConstants.Wire.Index}.{SearchEngineConstants.Wire.Values}", filterArray[1].GetProperty("nested").GetProperty("path").GetString());
    }

    [Fact]
    public void SearchEngineFilter_reports_opensearch_provider_on_unsupported_operator()
    {
        var unsupported = Filter.On(FieldPath.Of("Category"), FilterOperator.StartsWith, FilterValue.Of("le"));
        var ex = Assert.Throws<VectorFilterUnsupportedException>(() =>
            Serialize(writer => SearchEngineFilter.Write(writer, unsupported, OpenSearchDialect.Instance)));
        Assert.Equal("opensearch", ex.Provider);
        Assert.Equal(FilterOperator.StartsWith, ex.Operator);
    }

    private static JsonDocument Serialize(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        return JsonDocument.Parse(buffer.WrittenMemory);
    }
}
