using System.Buffers;
using System.Text.Json;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Filtering;
using Koan.Data.Core.Naming;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Connector.ElasticSearch;
using Koan.Data.Vector.SearchEngine;
using Koan.Data.Vector.Tools;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.ElasticSearch.Tests;

/// <summary>Fast non-Docker unit tests for <see cref="ElasticSearchDialect"/>, <see cref="SearchEngineFilterSpelling"/>, and <see cref="SearchEngineHttp"/>.</summary>
public sealed class SearchEngineDialectAndFilterUnitSpec
{
    [Fact]
    public void Dialect_exposes_elasticsearch_identity_and_metric_tokens()
    {
        var dialect = ElasticSearchDialect.Instance;

        Assert.Equal("Elasticsearch", dialect.DisplayName);
        Assert.Equal("elasticsearch", dialect.ProviderName);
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
    public void Describe_and_ValidateEngineMapping_accepts_matching_shape_and_detects_mismatch()
    {
        var plan = new VectorSpacePlan("Default", "articles", 384, VectorMetric.Euclidean, VectorVisibility.Session);
        using var validDoc = Serialize(writer => ElasticSearchDialect.Instance.WriteIndexDefinition(writer, plan, "koan-articles-abc"));
        var mappings = validDoc.RootElement.GetProperty("mappings");
        var shape = ElasticSearchDialect.Instance.DescribeEngineMapping(plan, mappings.GetProperty("_meta"), mappings.GetProperty("properties"));
        Assert.Equal(384, shape.Dimensions);
        Assert.Equal(VectorMetric.Euclidean, shape.Metric);

        var mismatches = new List<ShapeMismatch>();
        ElasticSearchDialect.Instance.ValidateEngineMapping(plan, shape, mismatches);
        Assert.Empty(mismatches);

        var missingDoc = JsonDocument.Parse("""{"__koan_vector":{"type":"keyword"}}""");
        var badShape = ElasticSearchDialect.Instance.DescribeEngineMapping(plan, mappings.GetProperty("_meta"), missingDoc.RootElement);
        ElasticSearchDialect.Instance.ValidateEngineMapping(plan, badShape, mismatches);
        Assert.Single(mismatches);
        Assert.Equal("VectorMapping", mismatches[0].Property);
    }

    [Fact]
    public void WriteKnnSearchBody_writes_top_level_knn_and_filter()
    {
        var spelling = SearchEngineFilterSpelling.Instance;
        var compiled = FilterWalker.Walk(Filter.Eq("Category", "docs"), spelling);
        Assert.Null(compiled.Residual);

        var container = StorageNameGenerator.Compose(typeof(ElasticSearchWrongShapeDoc), null, new StorageNamingCapability(), NameGrammar.Unbounded);
        var space = new VectorSpace(
            container,
            new VectorSpacePlan("Default", "articles", 3, VectorMetric.Cosine, VectorVisibility.Session),
            "tenant:a");
        var combined = SearchEngineFilterSpelling.CombineWithScope(compiled.Node, space.ScopeIdentity);
        var request = new NearestRequest(new float[] { 0.1f, 0.2f, 0.3f }, Candidates: 6);

        using var doc = Serialize(writer =>
            ElasticSearchDialect.Instance.WriteKnnSearchBody(writer, request, space, combined, maxSearchCandidates: 100));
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
    public void SearchEngineFilterSpelling_serializes_projection_wildcard_and_splits_residual()
    {
        var metadata = new DataObject(
        [
            new DataProperty("Category", "legal"),
            new DataProperty("Tags", new DataArray(["alpha", "beta"])),
            new DataProperty("Nested", new DataObject([new DataProperty("Rank", 7)]))
        ]);

        using var projDoc = Serialize(writer => SearchEngineFilterSpelling.WriteProjection(writer, metadata));
        var proj = projDoc.RootElement;
        Assert.Equal(4, proj.GetProperty(SearchEngineConstants.Wire.Exists).GetArrayLength());
        Assert.Single(proj.GetProperty(SearchEngineConstants.Wire.Sizes).EnumerateArray());
        Assert.Equal(4, proj.GetProperty(SearchEngineConstants.Wire.Values).GetArrayLength());

        var composite = Filter.All(
            Filter.Any(
                Filter.Eq("Category", "legal"),
                Filter.On(FieldPath.Of("Tags"), FilterOperator.HasContains, FilterValue.Of("a*b?c\\d"))),
            Filter.Negate(Filter.On(FieldPath.Of("Nested", "Rank"), FilterOperator.Gt, FilterValue.Of(10))));

        var translated = FilterWalker.Walk(composite, SearchEngineFilterSpelling.Instance);
        Assert.NotNull(translated.Node);
        Assert.Null(translated.Residual);

        using var filterDoc = JsonDocument.Parse(translated.Node!.ToJsonString());
        var rootFilter = filterDoc.RootElement.GetProperty("bool").GetProperty("filter");
        Assert.Equal(2, rootFilter.GetArrayLength());
        var anyNode = rootFilter[0].GetProperty("bool");
        Assert.Equal(1, anyNode.GetProperty("minimum_should_match").GetInt32());
        var wildcardClause = anyNode.GetProperty("should")[1].GetProperty("nested").GetProperty("query").GetProperty("bool").GetProperty("filter")[1].GetProperty("wildcard");
        var wildcardValue = wildcardClause.GetProperty($"{SearchEngineConstants.Wire.Index}.{SearchEngineConstants.Wire.Values}.{SearchEngineConstants.Wire.Value}").GetProperty("value").GetString();
        Assert.Equal("s:*a\\*b\\?c\\\\d*", wildcardValue);

        var unsupported = Filter.On(FieldPath.Of("Category"), FilterOperator.StartsWith, FilterValue.Of("le"));
        var widened = FilterWalker.Walk(unsupported, SearchEngineFilterSpelling.Instance);
        Assert.Null(widened.Node);
        Assert.NotNull(widened.Residual);

        var ignoreCase = new FieldFilter(FieldPath.Of("Category"), FilterOperator.Eq, FilterValue.Of("legal"), IgnoreCase: true);
        var widenedIgnoreCase = FilterWalker.Walk(ignoreCase, SearchEngineFilterSpelling.Instance);
        Assert.Null(widenedIgnoreCase.Node);
        Assert.NotNull(widenedIgnoreCase.Residual);
    }

    [Fact]
    public void Store_ToCanonical_and_Failures_classify_search_engine_responses()
    {
        var store = new SearchEngineStore<string>(
            () => throw new NotSupportedException(),
            new SearchEngineVectorOptions(),
            ElasticSearchDialect.Instance);

        Assert.Equal(1d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 1d)), 6);
        Assert.Equal(0.5d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 0.5d)), 6);
        Assert.Equal(0d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 0d)), 6);
        Assert.Equal(1d / 6d, VectorSimilarity.FromCanonical(VectorMetric.Euclidean, store.ToCanonical(VectorMetric.Euclidean, 1d / 26d)), 6);
        Assert.True(
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 3d)) >
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 1d)));
        Assert.True(
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 1d)) >
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 0.5d)));

        var codes = SearchEngineHttp.ReadErrorCodes("""{"error":{"root_cause":[{"type":"resource_already_exists_exception"}],"type":"resource_already_exists_exception"},"status":400}""").ToArray();
        Assert.Contains("resource_already_exists_exception", codes);
        Assert.Equal(AdapterFailureKind.Conflict, SearchEngineHttp.Failures.Classify("resource_already_exists_exception").Kind);
        Assert.Equal(AdapterFailureKind.NotFound, SearchEngineHttp.Failures.Classify("index_not_found_exception").Kind);
    }

    [Fact]
    public void A_source_with_a_user_and_no_key_declares_a_Basic_node_and_a_key_declares_the_key_node()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        using var services = new ServiceCollection().BuildServiceProvider();
        var plan = new Koan.Data.Abstractions.Sources.DataSourcePlan(
            "Default", "elasticsearch", Koan.Data.Abstractions.Sources.StorageLifecycle.Managed, Koan.Data.Abstractions.Sources.DataSourceAccess.ReadWrite, "default", "default");

        var basic = Factory(new ElasticSearchOptions { Endpoint = "http://127.0.0.1:9200", Username = "elastic", Password = "pw" })
            .DeclareSource(services, plan);
        Assert.Equal("Basic", basic.Profile!.Http!.CredentialScheme);
        Assert.True(basic.Profile.Credential!.TryResolve(configuration, out var basicSecret, out _));
        Assert.Equal(Convert.ToBase64String("elastic:pw"u8), basicSecret!.Reveal());
        Assert.IsAssignableFrom<Koan.Core.Routes.IAdapterProbe>(basic.Owner);

        var keyed = Factory(new ElasticSearchOptions { Endpoint = "http://127.0.0.1:9200", ApiKey = "key", Username = "elastic" })
            .DeclareSource(services, plan);
        Assert.Equal("ApiKey", keyed.Profile!.Http!.CredentialScheme);
        Assert.True(keyed.Profile.Credential!.TryResolve(configuration, out var keySecret, out _));
        Assert.Equal("key", keySecret!.Reveal());

        static ElasticSearchVectorAdapterFactory Factory(ElasticSearchOptions options) => new(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            new Koan.Data.Core.DataSourceRegistry(),
            Microsoft.Extensions.Options.Options.Create(options));
    }

    private static JsonDocument Serialize(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);
        return JsonDocument.Parse(buffer.WrittenMemory);
    }
}
