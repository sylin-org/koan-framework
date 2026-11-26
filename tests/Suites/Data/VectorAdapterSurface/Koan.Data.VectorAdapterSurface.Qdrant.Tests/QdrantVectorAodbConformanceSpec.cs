using Koan.Core;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Connector.Qdrant;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Koan.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.Qdrant.Tests;

/// <summary>Live conformance suite for the Qdrant network reference adapter.</summary>
public sealed class QdrantVectorAodbConformanceSpec(QdrantTestFactory fixture)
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
            ["Koan:Data:Qdrant:Endpoint"] = fixture.Endpoint,
            ["Koan:Data:Qdrant:DisableAutoDetection"] = "true",
            ["Koan:Data:Sources:VectorConformance:Adapter"] = "qdrant",
            ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto",
            [$"Koan:Data:Sources:{SourceA}:Adapter"] = "qdrant",
            [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = "auto",
            [$"Koan:Data:Sources:{SourceB}:Adapter"] = "qdrant",
            [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "qdrant",
            ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
            ["Koan:Data:Sources:VectorExternal:Adapter"] = "qdrant",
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
                shared.Vector<QdrantEuclideanDoc>(space => Space(space, "euclidean", VectorMetric.Euclidean));
                shared.Vector<QdrantDotProductDoc>(space => Space(space, "dot", VectorMetric.DotProduct));
                koan.Data.Source("VectorReadOnly").Vector<QdrantReadOnlyDoc>(space => Space(space, "readonly"));
                koan.Data.Source("VectorExternal").Vector<QdrantExternalDoc>(space => Space(space, "external"));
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

        await fixture.PutCollection("QdrantWrongShapeDoc", """
            {"vectors":{"wrong":{"size":4,"distance":"Cosine"}}}
            """);
        var factory = Host!.Services.GetRequiredService<QdrantVectorAdapterFactory>();
        var repository = factory.Create<QdrantWrongShapeDoc, string>(Host.Services,
            new VectorSpacePlan("Default", "wrong", 8, VectorMetric.Cosine, VectorVisibility.Session));
        var shape = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.VectorEnsureCreated());
        Assert.Contains("dimension is 4", shape.Message, StringComparison.Ordinal);
    }

    protected override async Task ProveV08SimilarityAsync()
    {
        await base.ProveV08SimilarityAsync();

        await Vector<QdrantEuclideanDoc>.Save("same", Point(0));
        await Vector<QdrantEuclideanDoc>.Save("five-away", Point(3, 4));
        var euclidean = await Vector<QdrantEuclideanDoc>.Search(Point(0), query => query.Top(2));
        Assert.Equal(["same", "five-away"], euclidean.Items.Select(item => item.Id));
        Assert.Equal(1d, euclidean.Items[0].Similarity, 10);
        Assert.Equal(1d / 6d, euclidean.Items[1].Similarity, 5);
        Assert.Equal(VectorMetric.Euclidean, euclidean.Execution.Metric);

        await Vector<QdrantDotProductDoc>.Save("positive", Point(2));
        await Vector<QdrantDotProductDoc>.Save("zero", Point(0, 1));
        await Vector<QdrantDotProductDoc>.Save("negative", Point(-1));
        var dot = await Vector<QdrantDotProductDoc>.Search(Point(1), query => query.Top(3));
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
            var result = await Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(100).Where(filter));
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
        await AssertReadOnlySourcePolicyAsync<QdrantReadOnlyDoc>();
        await AssertExternalSourcePolicyAsync<QdrantExternalDoc>();
    }
}

[HostScoped]
public sealed class QdrantReadOnlyDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class QdrantExternalDoc : Koan.Data.Core.Model.Entity;

public sealed class QdrantWrongShapeDoc : Koan.Data.Core.Model.Entity;
[HostScoped]
public sealed class QdrantEuclideanDoc : Koan.Data.Core.Model.Entity;
[HostScoped]
public sealed class QdrantDotProductDoc : Koan.Data.Core.Model.Entity;
