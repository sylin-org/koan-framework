using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Filtering;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Connector.Milvus;
using Koan.Data.Vector.Tools;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.Milvus.Tests;

/// <summary>Fast non-Docker unit tests for Milvus store score mapping, filter splitting, failures, naming, and probe.</summary>
public sealed class MilvusUnitSpec
{
    [Fact]
    public void Store_ToCanonical_recovers_euclidean_squared_distance_and_cosine_ip()
    {
        var store = new MilvusStore<string>(
            () => throw new NotSupportedException(),
            "default",
            new MilvusOptions(),
            TimeProvider.System);

        Assert.Equal(1d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 1d)), 6);
        Assert.Equal(0.5d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 0d)), 6);
        Assert.Equal(0d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, -1d)), 6);

        // Milvus L2 returns squared Euclidean distance (3^2 + 4^2 = 25); ToCanonical takes sqrt -> 5 -> 1 / (1 + 5) = 1/6.
        Assert.Equal(1d / 6d, VectorSimilarity.FromCanonical(VectorMetric.Euclidean, store.ToCanonical(VectorMetric.Euclidean, 25d)), 6);

        Assert.Equal(0.5d, VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 0d)), 6);
        Assert.True(
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 1d)) >
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, -1d)));
    }

    [Fact]
    public void FilterSpelling_pushes_scalars_sets_arrays_and_null_and_leaves_ranges_and_negation_residual()
    {
        var spelling = MilvusFilterSpelling.Instance;

        var composite = Filter.All(
            Filter.Eq("Category", "legal"),
            Filter.On(FieldPath.Of("Category"), FilterOperator.Ne, FilterValue.Of("spam")),
            Filter.On(FieldPath.Of("Tags"), FilterOperator.Has, FilterValue.Of("v1")),
            Filter.On(FieldPath.Of("Detail", "Count"), FilterOperator.Eq, FilterValue.Of(2)),
            Filter.On(FieldPath.Of("Category"), FilterOperator.Exists, FilterValue.Of(true)),
            Filter.On(FieldPath.Of("Category"), FilterOperator.Eq, FilterValue.Of(null)));
        var pushedOnly = FilterWalker.Walk(composite, spelling);
        Assert.NotNull(pushedOnly.Node);
        Assert.Null(pushedOnly.Residual);
        Assert.Contains("koan_metadata[\"Category\"] == \"legal\"", pushedOnly.Node, StringComparison.Ordinal);
        Assert.Contains("(koan_metadata[\"Category\"] is null or koan_metadata[\"Category\"] != \"spam\")", pushedOnly.Node, StringComparison.Ordinal);
        Assert.Contains("json_contains(koan_metadata[\"Tags\"], \"v1\")", pushedOnly.Node, StringComparison.Ordinal);
        Assert.Contains("koan_metadata[\"Detail\"][\"Count\"] == 2", pushedOnly.Node, StringComparison.Ordinal);

        var nin = FilterWalker.Walk(Filter.On(FieldPath.Of("Category"), FilterOperator.Nin, FilterValue.Many(["legal", "draft"])), spelling);
        Assert.NotNull(nin.Node);
        Assert.Null(nin.Residual);
        Assert.Contains("koan_metadata[\"Category\"] is null or koan_metadata[\"Category\"] not in", nin.Node, StringComparison.Ordinal);

        var hasNone = FilterWalker.Walk(Filter.On(FieldPath.Of("Tags"), FilterOperator.HasNone, FilterValue.Many(["a", "b"])), spelling);
        Assert.NotNull(hasNone.Node);
        Assert.Null(hasNone.Residual);
        Assert.Contains("koan_metadata[\"Tags\"] is null or not json_contains_any", hasNone.Node, StringComparison.Ordinal);

        var unpushableCases = new Filter[]
        {
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Gt, FilterValue.Of(3L)),
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Gte, FilterValue.Of(3L)),
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Lt, FilterValue.Of(3L)),
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Lte, FilterValue.Of(3L)),
            Filter.Negate(Filter.Eq("Category", "legal")),
            Filter.On(FieldPath.Of("Category"), FilterOperator.StartsWith, FilterValue.Of("fin"))
        };

        foreach (var filter in unpushableCases)
        {
            var walk = FilterWalker.Walk(filter, spelling);
            Assert.Null(walk.Node);
            Assert.NotNull(walk.Residual);
        }

        Assert.Equal("koan_id != \"\"", MilvusFilterSpelling.BuildClearFilter(null, string.Empty));
        Assert.Equal("koan_scope == \"tenant-a\"", MilvusFilterSpelling.CombineWithScope(null, "tenant-a"));
    }

    [Fact]
    public async Task SourceProbe_and_Failures_classify_auto_invalid_and_wire_codes()
    {
        var codes = MilvusHttp.ReadErrorCodes("""{"code":100,"message":"collection not found"}""").ToArray();
        Assert.Equal(["100"], codes);
        Assert.Empty(MilvusHttp.ReadErrorCodes("""{"code":0,"data":{}}"""));
        Assert.Empty(MilvusHttp.ReadErrorCodes("""{"code":200,"data":{}}"""));

        Assert.Equal(AdapterFailureKind.NotFound, MilvusHttp.Failures.Classify(100).Kind);
        Assert.Equal(AdapterFailureKind.NotFound, MilvusHttp.Failures.Classify(700).Kind);
        Assert.Equal(AdapterFailureKind.Conflict, MilvusHttp.Failures.Classify(1801).Kind);
        Assert.Equal(AdapterFailureKind.Transient, MilvusHttp.Failures.Classify(1804).Kind);
        Assert.Equal(AdapterFailureKind.InvalidRequest, MilvusHttp.Failures.Classify(1700).Kind);
        Assert.Equal(AdapterFailureKind.Unauthenticated, MilvusHttp.Failures.Classify(6).Kind);
        Assert.Equal(AdapterFailureKind.Unauthenticated, MilvusHttp.Failures.Classify(1000).Kind);
        Assert.Equal(AdapterFailureKind.RateLimited, MilvusHttp.Failures.Classify(8).Kind);
        Assert.Equal(AdapterFailureKind.Timeout, MilvusHttp.Failures.Classify(2001).Kind);
        Assert.Equal(AdapterFailureKind.Transient, MilvusHttp.Failures.Classify(2002).Kind);

        var probe = new MilvusSourceProbe(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            TimeProvider.System,
            new HttpProfile { Timeout = TimeSpan.FromSeconds(1) },
            database: "default",
            fallbackToken: null);

        var autoResult = await probe.Probe("auto", TestContext.Current.CancellationToken);
        Assert.False(autoResult.Reachable);
        Assert.Equal(AdapterReason.MissingDependency, autoResult.Reason);

        var badResult = await probe.Probe("not-a-uri", TestContext.Current.CancellationToken);
        Assert.False(badResult.Reachable);
        Assert.Equal(AdapterReason.Misconfigured, badResult.Reason);
    }

    [Fact]
    public void CollectionName_normalizes_invalid_characters_and_leading_digits()
    {
        Assert.Equal("valid_name_1", MilvusStore<string>.CollectionName("valid_name_1"));

        var normalized = MilvusStore<string>.CollectionName("123_space-name");
        Assert.StartsWith("koan_", normalized, StringComparison.Ordinal);
        Assert.Equal("koan_123_space_name", normalized);
    }
}
