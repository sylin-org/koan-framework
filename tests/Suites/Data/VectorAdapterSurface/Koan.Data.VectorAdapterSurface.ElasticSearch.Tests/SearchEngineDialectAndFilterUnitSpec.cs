using System.Buffers;
using System.Text;
using System.Text.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Connector.ElasticSearch;
using Koan.Data.Vector.SearchEngine;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.ElasticSearch.Tests;

/// <summary>Fast non-Docker unit tests for <see cref="ElasticSearchDialect"/> and <see cref="SearchEngineFilter"/>.</summary>
public sealed class SearchEngineDialectAndFilterUnitSpec
{
    [Fact]
    public void Dialect_exposes_elasticsearch_identity_and_metric_tokens()
    {
        var dialect = ElasticSearchDialect.Instance;

        Assert.Equal("Elasticsearch", dialect.DisplayName);
        Assert.Equal("elasticsearch", dialect.ProviderName);
        Assert.Equal("elasticsearch", dialect.HttpClientName);
        Assert.Equal("/_cluster/health", dialect.HealthPath);
        Assert.Equal(3, dialect.MaxAttempts);
        Assert.Equal(50, dialect.RetryDelayMilliseconds);
        Assert.Equal("cosine", dialect.MapMetricToken(VectorMetric.Cosine));
        Assert.Equal("l2_norm", dialect.MapMetricToken(VectorMetric.Euclidean));
        Assert.Equal("max_inner_product", dialect.MapMetricToken(VectorMetric.DotProduct));
    }

    [Fact]
    public void WriteIndexDefinition_produces_dense_vector_mapping_and_write_alias()
    {
        var plan = new VectorSpacePlan("Default", "articles", 384, VectorMetric.Cosine, VectorVisibility.Session, "bge-small");
        using var doc = Serialize(writer => ElasticSearchDialect.Instance.WriteIndexDefinition(writer, plan, "koan-articles-abc"));
        var root = doc.RootElement;

        Assert.False(root.GetProperty("settings").GetProperty("index").GetProperty("mapping").GetProperty("exclude_source_vectors").GetBoolean());
        Assert.Equal(1, root.GetProperty("settings").GetProperty("index").GetProperty("number_of_shards").GetInt32());
        Assert.Equal(0, root.GetProperty("settings").GetProperty("index").GetProperty("number_of_replicas").GetInt32());

        var mappings = root.GetProperty("mappings");
        Assert.False(mappings.GetProperty("dynamic").GetBoolean());

        var meta = mappings.GetProperty("_meta");
        Assert.Equal(SearchEngineConstants.Wire.ContractVersion, meta.GetProperty(SearchEngineConstants.Wire.Contract).GetString());
        Assert.Equal("articles", meta.GetProperty(SearchEngineConstants.Wire.Space).GetString());
        Assert.Equal("cosine", meta.GetProperty(SearchEngineConstants.Wire.Metric).GetString());
        Assert.Equal("bge-small", meta.GetProperty(SearchEngineConstants.Wire.Model).GetString());
        Assert.False(meta.TryGetProperty(SearchEngineConstants.Wire.Engine, out _));

        var vector = mappings.GetProperty("properties").GetProperty(SearchEngineConstants.Wire.Vector);
        Assert.Equal("dense_vector", vector.GetProperty("type").GetString());
        Assert.Equal(384, vector.GetProperty("dims").GetInt32());
        Assert.True(vector.GetProperty("index").GetBoolean());
        Assert.Equal("cosine", vector.GetProperty("similarity").GetString());

        Assert.True(root.GetProperty("aliases").GetProperty("koan-articles-abc").GetProperty("is_write_index").GetBoolean());
    }

    [Fact]
    public void ValidateEngineMapping_accepts_matching_shape_and_rejects_mismatch()
    {
        var plan = new VectorSpacePlan("Default", "articles", 384, VectorMetric.Euclidean, VectorVisibility.Session);
        using var validDoc = Serialize(writer => ElasticSearchDialect.Instance.WriteIndexDefinition(writer, plan, "koan-articles-abc"));
        var mappings = validDoc.RootElement.GetProperty("mappings");
        ElasticSearchDialect.Instance.ValidateEngineMapping(
            plan,
            mappings.GetProperty("_meta"),
            mappings.GetProperty("properties"),
            reason => new InvalidOperationException(reason));

        var wrongPlan = new VectorSpacePlan("Default", "articles", 768, VectorMetric.Euclidean, VectorVisibility.Session);
        var error = Assert.Throws<InvalidOperationException>(() =>
            ElasticSearchDialect.Instance.ValidateEngineMapping(
                wrongPlan,
                mappings.GetProperty("_meta"),
                mappings.GetProperty("properties"),
                reason => new InvalidOperationException(reason)));
        Assert.Contains("dense vector mapping", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteKnnSearchBody_writes_top_level_knn_and_filter()
    {
        var request = new VectorSearchRequest(
            new float[] { 0.1f, 0.2f, 0.3f },
            Top: 5,
            Filter: Filter.Eq("Category", "docs"));
        var scope = VectorScope.Unscoped with { Identity = "tenant:a" };

        using var doc = Serialize(writer =>
            ElasticSearchDialect.Instance.WriteKnnSearchBody(writer, request, scope, candidates: 6, maxSearchCandidates: 100));
        var root = doc.RootElement;

        Assert.Equal(6, root.GetProperty("size").GetInt32());
        Assert.False(root.GetProperty("track_total_hits").GetBoolean());
        Assert.False(root.TryGetProperty("query", out _));

        var knn = root.GetProperty("knn");
        Assert.Equal(SearchEngineConstants.Wire.Vector, knn.GetProperty("field").GetString());
        Assert.Equal(6, knn.GetProperty("k").GetInt32());
        Assert.Equal(24, knn.GetProperty("num_candidates").GetInt32());
        Assert.Equal(3, knn.GetProperty("query_vector").GetArrayLength());

        var filterArray = knn.GetProperty("filter").GetProperty("bool").GetProperty("filter");
        Assert.Equal(2, filterArray.GetArrayLength());
        Assert.Equal("tenant:a", filterArray[0].GetProperty("term").GetProperty(SearchEngineConstants.Wire.Scope).GetString());
        Assert.Equal($"{SearchEngineConstants.Wire.Index}.{SearchEngineConstants.Wire.Values}", filterArray[1].GetProperty("nested").GetProperty("path").GetString());
    }

    [Fact]
    public void SearchEngineFilter_serializes_projection_boolean_tree_wildcard_and_rejects_unsupported()
    {
        var metadata = new DataObject(
        [
            new DataProperty("Category", "legal"),
            new DataProperty("Tags", new DataArray(["alpha", "beta"])),
            new DataProperty("Nested", new DataObject([new DataProperty("Rank", 7)]))
        ]);

        using var projDoc = Serialize(writer => SearchEngineFilter.WriteProjection(writer, metadata, ElasticSearchDialect.Instance));
        var proj = projDoc.RootElement;
        Assert.Equal(4, proj.GetProperty(SearchEngineConstants.Wire.Exists).GetArrayLength());
        Assert.Single(proj.GetProperty(SearchEngineConstants.Wire.Sizes).EnumerateArray());
        Assert.Equal(4, proj.GetProperty(SearchEngineConstants.Wire.Values).GetArrayLength());

        var composite = Filter.All(
            Filter.Any(
                Filter.Eq("Category", "legal"),
                Filter.On(FieldPath.Of("Tags"), FilterOperator.HasContains, FilterValue.Of("a*b?c\\d"))),
            Filter.Negate(Filter.On(FieldPath.Of("Nested", "Rank"), FilterOperator.Gt, FilterValue.Of(10))));

        using var filterDoc = Serialize(writer => SearchEngineFilter.Write(writer, composite, ElasticSearchDialect.Instance));
        var rootFilter = filterDoc.RootElement.GetProperty("bool").GetProperty("filter")[0].GetProperty("bool").GetProperty("filter");
        Assert.Equal(2, rootFilter.GetArrayLength());
        var anyNode = rootFilter[0].GetProperty("bool");
        Assert.Equal(1, anyNode.GetProperty("minimum_should_match").GetInt32());
        var wildcardClause = anyNode.GetProperty("should")[1].GetProperty("nested").GetProperty("query").GetProperty("bool").GetProperty("filter")[1].GetProperty("wildcard");
        var wildcardValue = wildcardClause.GetProperty($"{SearchEngineConstants.Wire.Index}.{SearchEngineConstants.Wire.Values}.{SearchEngineConstants.Wire.Value}").GetProperty("value").GetString();
        Assert.Equal("*s:a\\*b\\?c\\\\d*", wildcardValue);

        var unsupported = Filter.On(FieldPath.Of("Category"), FilterOperator.StartsWith, FilterValue.Of("le"));
        var ex = Assert.Throws<VectorFilterUnsupportedException>(() =>
            Serialize(writer => SearchEngineFilter.Write(writer, unsupported, ElasticSearchDialect.Instance)));
        Assert.Equal("elasticsearch", ex.Provider);
        Assert.Equal(FilterOperator.StartsWith, ex.Operator);

        var ignoreCase = new FieldFilter(FieldPath.Of("Category"), FilterOperator.Eq, FilterValue.Of("legal"), IgnoreCase: true);
        Assert.Throws<VectorFilterUnsupportedException>(() =>
            Serialize(writer => SearchEngineFilter.Write(writer, ignoreCase, ElasticSearchDialect.Instance)));
    }

    private static JsonDocument Serialize(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        return JsonDocument.Parse(buffer.WrittenMemory);
    }
}
