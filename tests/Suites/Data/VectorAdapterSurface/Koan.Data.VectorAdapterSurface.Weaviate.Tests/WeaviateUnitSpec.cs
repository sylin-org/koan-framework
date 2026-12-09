using Koan.Core.Failures;
using Koan.Core.Routes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Connector.Weaviate;
using Koan.Data.Vector.Tools;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.Weaviate.Tests;

/// <summary>Fast non-Docker unit tests for Weaviate store score mapping, filter splitting, failures, naming, and probe.</summary>
public sealed class WeaviateUnitSpec
{
    [Fact]
    public void Store_ToCanonical_recovers_euclidean_squared_distance_and_cosine_dot()
    {
        var store = new WeaviateStore<string>(
            () => throw new NotSupportedException(),
            new WeaviateOptions(),
            TimeProvider.System);

        Assert.Equal(1d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 0d)), 6);
        Assert.Equal(0.5d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 1d)), 6);
        Assert.Equal(0d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 2d)), 6);

        // Weaviate l2-squared returns squared L2 distance (3^2 + 4^2 = 25); ToCanonical takes sqrt -> 5 -> 1 / (1 + 5) = 1/6.
        Assert.Equal(1d / 6d, VectorSimilarity.FromCanonical(VectorMetric.Euclidean, store.ToCanonical(VectorMetric.Euclidean, 25d)), 6);

        Assert.Equal(0.5d, VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 0d)), 6);
        Assert.True(
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, -1d)) >
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 1d)));
    }

    [Fact]
    public void FilterSpelling_pushes_scalars_sets_arrays_size_null_and_leaves_ranges_and_negation_residual()
    {
        var spelling = WeaviateFilterSpelling.Instance;

        var metadata = new DataObject(
        [
            new DataProperty("Category", "legal"),
            new DataProperty("Tags", new DataArray(["x", "y"])),
            new DataProperty("Detail", new DataObject([new DataProperty("Count", 2L)]))
        ]);
        var terms = WeaviateFilterSpelling.Project(metadata, "tenant-a");
        Assert.NotEmpty(terms);

        var composite = Filter.All(
            Filter.Eq("Category", "legal"),
            Filter.On(FieldPath.Of("Category"), FilterOperator.Ne, FilterValue.Of("spam")),
            Filter.On(FieldPath.Of("Tags"), FilterOperator.Has, FilterValue.Of("x")),
            Filter.On(FieldPath.Of("Tags"), FilterOperator.Size, FilterValue.Of(2)),
            Filter.On(FieldPath.Of("Detail", "Count"), FilterOperator.Eq, FilterValue.Of(2)),
            Filter.On(FieldPath.Of("Category"), FilterOperator.Exists, FilterValue.Of(true)),
            Filter.On(FieldPath.Of("Category"), FilterOperator.Eq, FilterValue.Of(null)));
        var pushedOnly = FilterWalker.Walk(composite, spelling);
        Assert.NotNull(pushedOnly.Node);
        Assert.Null(pushedOnly.Residual);
        Assert.Contains("operator:And", pushedOnly.Node, StringComparison.Ordinal);
        Assert.Contains("koanTerms", pushedOnly.Node, StringComparison.Ordinal);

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

        var scoped = WeaviateFilterSpelling.CombineWithScope(null, "tenant-a");
        Assert.NotNull(scoped);
        var scopeTerm = terms.Single(static term => term.StartsWith("s.", StringComparison.Ordinal));
        Assert.Contains(scopeTerm, scoped, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SourceProbe_and_Failures_classify_auto_invalid_and_http_errors()
    {
        Assert.Equal(["422"], WeaviateHttp.ReadErrorCodes("""{"code":422,"message":"invalid"}""").ToArray());
        Assert.Equal(AdapterFailureKind.InvalidRequest, WeaviateHttp.Failures.Classify("422").Kind);
        Assert.Equal(AdapterFailureKind.Conflict, WeaviateHttp.Failures.Classify("409").Kind);
        Assert.Equal(AdapterFailureKind.NotFound, WeaviateHttp.Failures.Classify("404").Kind);
        Assert.Equal(AdapterFailureKind.Unauthenticated, WeaviateHttp.Failures.Classify("401").Kind);

        var probe = new HttpSourceProbe(
            WeaviateVectorAdapterFactory.Source(new WeaviateOptions { TimeoutSeconds = 1 }),
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            TimeProvider.System,
            apiKey: null);

        var autoResult = await probe.Probe("auto", TestContext.Current.CancellationToken);
        Assert.False(autoResult.Reachable);
        Assert.Equal(AdapterReason.MissingDependency, autoResult.Reason);

        var badResult = await probe.Probe("not-a-uri", TestContext.Current.CancellationToken);
        Assert.False(badResult.Reachable);
        Assert.Equal(AdapterReason.Misconfigured, badResult.Reason);
    }

    [Fact]
    public void ClassName_normalizes_leading_characters_to_valid_weaviate_class_name()
    {
        Assert.Equal("Doc_space_1", WeaviateStore<string>.ClassName("doc_space_1"));
        Assert.Equal("K_123_space_name", WeaviateStore<string>.ClassName("123_space-name"));
        Assert.Equal("K_leading_underscore", WeaviateStore<string>.ClassName("_leading_underscore"));
    }
}
