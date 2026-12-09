using System.Text.Json;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Connector.Chroma;
using Koan.Data.Vector.Tools;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.Chroma.Tests;

/// <summary>Fast non-Docker unit tests for Chroma store score mapping, filter splitting, failures, and probe.</summary>
public sealed class ChromaUnitSpec
{
    [Fact]
    public void Store_ToCanonical_recovers_euclidean_squared_distance_and_cosine_ip()
    {
        var store = new ChromaStore<string>(() => throw new NotSupportedException(), "default_tenant", "default_database");

        Assert.Equal(1d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 0d)), 6);
        Assert.Equal(0.5d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 1d)), 6);
        Assert.Equal(0d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 2d)), 6);

        // Chroma returns squared L2 distance (3^2 + 4^2 = 25); ToCanonical takes sqrt -> 5 -> 1 / (1 + 5) = 1/6.
        Assert.Equal(1d / 6d, VectorSimilarity.FromCanonical(VectorMetric.Euclidean, store.ToCanonical(VectorMetric.Euclidean, 25d)), 6);

        // Chroma ip returns 1 - dot -> ToCanonical recovers dot -> Sigmoid(dot).
        Assert.Equal(0.5d, VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 1d)), 6);
        Assert.True(
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, -1d)) >
            VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 1d)));
    }

    [Fact]
    public void FilterSpelling_pushes_supported_scalars_and_leaves_null_negation_and_non_numeric_range_residual()
    {
        var spelling = ChromaFilterSpelling.Instance;

        var composite = Filter.All(
            Filter.Eq("Category", "legal"),
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Gte, FilterValue.Of(3L)));
        var pushedOnly = FilterWalker.Walk(composite, spelling);
        Assert.NotNull(pushedOnly.Node);
        Assert.Null(pushedOnly.Residual);

        var unpushableCases = new Filter[]
        {
            Filter.On(FieldPath.Of("Category"), FilterOperator.Eq, FilterValue.Of(null)),
            Filter.On(FieldPath.Of("Category"), FilterOperator.Ne, FilterValue.Of(null)),
            Filter.On(FieldPath.Of("Category"), FilterOperator.In, FilterValue.Many(["legal", null])),
            Filter.On(FieldPath.Of("Priority"), FilterOperator.Gt, FilterValue.Of("abc")),
            Filter.On(FieldPath.Of("Detail.Count"), FilterOperator.Eq, FilterValue.Of(2)),
            Filter.Negate(Filter.Eq("Category", "legal")),
            Filter.On(FieldPath.Of("Category"), FilterOperator.StartsWith, FilterValue.Of("fin")),
            Filter.On(FieldPath.Of("Category"), FilterOperator.Exists, FilterValue.Of(true))
        };

        foreach (var filter in unpushableCases)
        {
            var walk = FilterWalker.Walk(filter, spelling);
            Assert.Null(walk.Node);
            Assert.NotNull(walk.Residual);
        }

        var clearAll = ChromaFilterSpelling.BuildClearWhere(null, string.Empty);
        using var doc = JsonDocument.Parse(clearAll.ToJsonString());
        Assert.Equal(string.Empty, doc.RootElement.GetProperty("__koan_id").GetProperty("$ne").GetString());
    }

    [Fact]
    public async Task SourceProbe_and_Failures_classify_auto_invalid_and_server_errors()
    {
        var codes = ChromaHttp.ReadErrorCodes("""{"error":"UniqueConstraintError","message":"exists"}""").ToArray();
        Assert.Equal(["UniqueConstraintError"], codes);
        Assert.Equal(AdapterFailureKind.Conflict, ChromaHttp.Failures.Classify("UniqueConstraintError").Kind);
        Assert.Equal(AdapterFailureKind.NotFound, ChromaHttp.Failures.Classify("NotFoundError").Kind);
        Assert.Equal(AdapterFailureKind.InvalidRequest, ChromaHttp.Failures.Classify("InvalidArgumentError").Kind);

        var probe = new HttpSourceProbe(
            ChromaVectorAdapterFactory.Source(new ChromaOptions { TimeoutSeconds = 1 }),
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
}
