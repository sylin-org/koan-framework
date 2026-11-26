using Koan.Core;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Connector.ElasticSearch;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Koan.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.ElasticSearch.Tests;

/// <summary>Live conformance suite for the Elasticsearch adapter.</summary>
public sealed class ElasticSearchVectorAodbConformanceSpec(ElasticSearchTestFactory fixture)
    : VectorAodbConformanceSpecsBase
{
    protected override bool SupportsBackendRestart => true;
    protected override Task RestartBackendAsync() => fixture.Restart();

    protected override async Task<(IntegrationHost? host, string? skip)> BootHostAsync()
    {
        if (!fixture.IsAvailable) return (null, fixture.UnavailableReason);
        await fixture.Reset().ConfigureAwait(false);
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
            ["Koan:Tenancy:Posture"] = "Closed",
            ["Koan:Data:ElasticSearch:Endpoint"] = fixture.Endpoint,
            ["Koan:Data:ElasticSearch:DisableAutoDetection"] = "true",
            ["Koan:Data:Sources:VectorConformance:Adapter"] = "elasticsearch",
            ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto",
            [$"Koan:Data:Sources:{SourceA}:Adapter"] = "elasticsearch",
            [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = "auto",
            [$"Koan:Data:Sources:{SourceB}:Adapter"] = "elasticsearch",
            [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "elasticsearch",
            ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
            ["Koan:Data:Sources:VectorExternal:Adapter"] = "elasticsearch",
            ["Koan:Data:Sources:VectorExternal:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorExternal:StorageLifecycle"] = "External"
        };
        var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services => services.AddKoan(koan =>
            {
                var shared = koan.Data.Source("VectorConformance");
                shared.Vector<VectorConformanceTenantDoc>(space => Space(space, "tenant"));
                shared.Vector<VectorConformancePartitionDoc>(space => Space(space, "partition"));
                shared.Vector<ElasticSearchEuclideanDoc>(space => Space(space, "euclidean", VectorMetric.Euclidean));
                shared.Vector<ElasticSearchDotProductDoc>(space => Space(space, "dot", VectorMetric.DotProduct));
                koan.Data.Source("VectorReadOnly").Vector<ElasticSearchReadOnlyDoc>(space => Space(space, "readonly"));
                koan.Data.Source("VectorExternal").Vector<ElasticSearchExternalDoc>(space => Space(space, "external"));
                koan.Data.Source(SourceA).Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));
                koan.Data.Source(SourceB).Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));
            }))
            .StartAsync()
            .ConfigureAwait(false);
        return (host, null);
    }

    protected override async Task ProveV01SpacePlanAsync()
    {
        await base.ProveV01SpacePlanAsync();

        var factory = Host!.Services.GetRequiredService<ElasticSearchVectorAdapterFactory>();
        var small = factory.Create<ElasticSearchWrongShapeDoc, string>(Host.Services,
            new VectorSpacePlan("Default", "wrong", 4, VectorMetric.Cosine, VectorVisibility.Session));
        await small.VectorEnsureCreated();
        await ((IAsyncDisposable)small).DisposeAsync();
        var wrong = factory.Create<ElasticSearchWrongShapeDoc, string>(Host.Services,
            new VectorSpacePlan("Default", "wrong", 8, VectorMetric.Cosine, VectorVisibility.Session));
        var shape = await Assert.ThrowsAsync<InvalidOperationException>(() => wrong.VectorEnsureCreated());
        Assert.Contains("dense vector mapping", shape.Message, StringComparison.OrdinalIgnoreCase);
        await ((IAsyncDisposable)wrong).DisposeAsync();
    }

    protected override async Task ProveV08SimilarityAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(1));
        await Vector<VectorConformancePartitionDoc>.Save("orthogonal", Point(0, 1));
        await Vector<VectorConformancePartitionDoc>.Save("opposite", Point(-1));
        var cosine = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["same", "orthogonal", "opposite"], cosine.Items.Select(item => item.Id));
        Assert.Equal(1d, cosine.Items[0].Similarity, 3);
        Assert.Equal(.5d, cosine.Items[1].Similarity, 2);
        Assert.Equal(0d, cosine.Items[2].Similarity, 2);

        await Vector<ElasticSearchEuclideanDoc>.Save("same", Point(0));
        await Vector<ElasticSearchEuclideanDoc>.Save("five-away", Point(3, 4));
        var euclidean = await Vector<ElasticSearchEuclideanDoc>.Search(Point(0), query => query.Top(2));
        Assert.Equal(["same", "five-away"], euclidean.Items.Select(item => item.Id));
        Assert.Equal(1d, euclidean.Items[0].Similarity, 5);
        Assert.InRange(euclidean.Items[1].Similarity, .14d, .19d);
        Assert.Equal(VectorMetric.Euclidean, euclidean.Execution.Metric);

        await Vector<ElasticSearchDotProductDoc>.Save("positive", Point(2));
        await Vector<ElasticSearchDotProductDoc>.Save("zero", Point(0, 1));
        await Vector<ElasticSearchDotProductDoc>.Save("negative", Point(-1));
        var dot = await Vector<ElasticSearchDotProductDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["positive", "zero", "negative"], dot.Items.Select(item => item.Id));
        Assert.True(dot.Items[0].Similarity > dot.Items[1].Similarity);
        Assert.True(dot.Items[1].Similarity > dot.Items[2].Similarity);
        Assert.Equal(VectorMetric.DotProduct, dot.Execution.Metric);
    }

    protected override async Task ProveV13FilterAsync()
    {
        var corpus = new (string Id, Dictionary<string, object?> Metadata)[]
        {
            ("a", new() { ["Category"] = "legal", ["Priority"] = 1L, ["Tags"] = new[] { "x", "y" } }),
            ("b", new() { ["Category"] = "legal", ["Priority"] = 3L, ["Tags"] = new[] { "y", "z" } }),
            ("c", new() { ["Category"] = "finance", ["Priority"] = 2L, ["Tags"] = new[] { "x" } }),
            ("d", new() { ["Category"] = "finance", ["Priority"] = 5L }),
            ("e", new() { ["Priority"] = 4L, ["Tags"] = new[] { "z" } })
        };
        foreach (var item in corpus)
            await Vector<VectorConformancePartitionDoc>.Save(item.Id, Point(1), item.Metadata);

        static Filter Leaf(string field, FilterOperator operation, object? value) =>
            Filter.On(FieldPath.Of(field), operation, FilterValue.Of(value));
        static Filter Set(string field, FilterOperator operation, params object?[] values) =>
            Filter.On(FieldPath.Of(field), operation, FilterValue.Many(values));
        var cases = new Filter[]
        {
            Filter.Eq("Category", "legal"),
            Leaf("Category", FilterOperator.Ne, "legal"),
            Leaf("Priority", FilterOperator.Gt, 3L),
            Leaf("Priority", FilterOperator.Gte, 3L),
            Leaf("Priority", FilterOperator.Lt, 3L),
            Leaf("Priority", FilterOperator.Lte, 3L),
            Filter.In("Category", new object[] { "legal", "finance" }),
            Set("Category", FilterOperator.Nin, "legal"),
            Leaf("Tags", FilterOperator.Has, "x"),
            Set("Tags", FilterOperator.HasAny, "z", "x"),
            Set("Tags", FilterOperator.HasAll, "x", "y"),
            Set("Tags", FilterOperator.HasNone, "x"),
            Leaf("Tags", FilterOperator.Size, 2),
            Leaf("Category", FilterOperator.Exists, true),
            Leaf("Category", FilterOperator.Exists, false),
            Filter.All(Filter.Eq("Category", "legal"), Leaf("Priority", FilterOperator.Gte, 3L)),
            Filter.Any(Filter.Eq("Category", "finance"), Leaf("Priority", FilterOperator.Lte, 1L)),
            Filter.Negate(Filter.Eq("Category", "legal"))
        };
        foreach (var filter in cases)
        {
            var expected = corpus
                .Where(item => DictionaryFilterEvaluator.Compile(filter)(item.Metadata))
                .Select(item => item.Id)
                .ToHashSet(StringComparer.Ordinal);
            VectorSearchResult<string> result;
            try
            {
                result = await Vector<VectorConformancePartitionDoc>.Search(
                    Point(1), query => query.Top(100).Where(filter));
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Native filter failed for {filter}.", error);
            }
            var actual = result.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            Assert.True(expected.SetEquals(actual),
                $"Filter {filter} expected [{string.Join(',', expected)}] but returned [{string.Join(',', actual)}].");
        }
        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.StartsWith, "fin"))));
        Assert.True(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Filters));
    }

    protected override async Task ProveV20SourcePoliciesAsync()
    {
        await AssertReadOnlySourcePolicyAsync<ElasticSearchReadOnlyDoc>();
        await AssertExternalSourcePolicyAsync<ElasticSearchExternalDoc>();
    }
}

[HostScoped]
public sealed class ElasticSearchReadOnlyDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class ElasticSearchExternalDoc : Koan.Data.Core.Model.Entity;

public sealed class ElasticSearchWrongShapeDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class ElasticSearchEuclideanDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class ElasticSearchDotProductDoc : Koan.Data.Core.Model.Entity;
