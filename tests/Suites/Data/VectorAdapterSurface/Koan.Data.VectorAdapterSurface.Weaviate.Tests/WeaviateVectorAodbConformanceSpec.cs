using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Connector.Weaviate;
using Koan.Data.Vector.Naming;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Koan.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.Weaviate.Tests;

/// <summary>Live conformance suite for the Weaviate adapter.</summary>
public sealed class WeaviateVectorAodbConformanceSpec(WeaviateTestFactory fixture)
    : VectorAodbConformanceSpecsBase
{
    protected override bool? ExpectedBulkCapabilities => false;
    protected override bool SupportsBackendRestart => true;
    protected override Task RestartBackendAsync() => fixture.Restart();
    protected override int WarmPathIterations => 8;

    protected override async Task<(IntegrationHost? host, string? skip)> BootHostAsync()
    {
        if (!fixture.IsAvailable) return (null, fixture.UnavailableReason);
        await fixture.Reset().ConfigureAwait(false);
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
            ["Koan:Tenancy:Posture"] = "Closed",
            ["Koan:Data:Weaviate:Endpoint"] = fixture.Endpoint,
            ["Koan:Data:Weaviate:DisableAutoDetection"] = "true",
            ["Koan:Data:Sources:VectorConformance:Adapter"] = "weaviate",
            ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto",
            [$"Koan:Data:Sources:{SourceA}:Adapter"] = "weaviate",
            [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = "auto",
            [$"Koan:Data:Sources:{SourceB}:Adapter"] = "weaviate",
            [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "weaviate",
            ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
            ["Koan:Data:Sources:VectorExternal:Adapter"] = "weaviate",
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
                shared.Vector<WeaviateEuclideanDoc>(space => Space(space, "euclidean", VectorMetric.Euclidean));
                shared.Vector<WeaviateDotProductDoc>(space => Space(space, "dot", VectorMetric.DotProduct));
                koan.Data.Source("VectorReadOnly").Vector<WeaviateReadOnlyDoc>(space => Space(space, "readonly"));
                koan.Data.Source("VectorExternal").Vector<WeaviateExternalDoc>(space => Space(space, "external"));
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

        var factory = Host!.Services.GetRequiredService<WeaviateVectorAdapterFactory>();
        var logical = VectorAdapterNaming.GetOrCompute<WeaviateWrongShapeDoc>(Host.Services, factory, "Default");
        await fixture.PutCollection(WeaviateRepository<WeaviateWrongShapeDoc, string>.PhysicalName(logical), "wrong");
        var repository = factory.Create<WeaviateWrongShapeDoc, string>(Host.Services,
            new VectorSpacePlan("Default", "wrong", 8, VectorMetric.Cosine, VectorVisibility.Session));
        var shape = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.VectorEnsureCreated());
        Assert.Contains("contract marker differs", shape.Message, StringComparison.Ordinal);
    }

    protected override async Task ProveV06MetadataAsync()
    {
        await base.ProveV06MetadataAsync();
        await Vector<VectorConformancePartitionDoc>.Save("meta-suffix", Point(1), new Dictionary<string, object?>
        {
            ["user__koan"] = "preserved"
        });
        var metadata = Assert.IsType<DataObject>((await Vector<VectorConformancePartitionDoc>.Get("meta-suffix"))!.Metadata);
        Assert.Equal("preserved", Value(metadata, "user__koan"));
    }

    protected override async Task ProveV08SimilarityAsync()
    {
        await base.ProveV08SimilarityAsync();

        await Vector<WeaviateEuclideanDoc>.Save("same", Point(0));
        await Vector<WeaviateEuclideanDoc>.Save("five-away", Point(3, 4));
        var euclidean = await Vector<WeaviateEuclideanDoc>.Search(Point(0), query => query.Top(2));
        Assert.Equal(1d, euclidean.Items[0].Similarity, 10);
        Assert.Equal(1d / 6d, euclidean.Items[1].Similarity, 5);

        await Vector<WeaviateDotProductDoc>.Save("positive", Point(2));
        await Vector<WeaviateDotProductDoc>.Save("zero", Point(0, 1));
        await Vector<WeaviateDotProductDoc>.Save("negative", Point(-1));
        var dot = await Vector<WeaviateDotProductDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["positive", "zero", "negative"], dot.Items.Select(item => item.Id));
        Assert.True(dot.Items[0].Similarity > dot.Items[1].Similarity);
        Assert.True(dot.Items[1].Similarity > dot.Items[2].Similarity);
    }

    protected override async Task ProveV13FilterAsync()
    {
        var corpus = new (string Id, Dictionary<string, object?> Metadata)[]
        {
            ("a", new() { ["Category"] = "legal", ["Tags"] = new[] { "x", "y" } }),
            ("b", new() { ["Category"] = "legal", ["Tags"] = new[] { "y", "z" } }),
            ("c", new() { ["Category"] = "finance", ["Tags"] = new[] { "x" } }),
            ("d", new() { ["Category"] = "finance" }),
            ("e", new() { ["Tags"] = new[] { "z" } })
        };
        foreach (var item in corpus) await Vector<VectorConformancePartitionDoc>.Save(item.Id, Point(1), item.Metadata);
        static Filter Leaf(string field, FilterOperator operation, object? value) =>
            Filter.On(FieldPath.Of(field), operation, FilterValue.Of(value));
        static Filter Set(string field, FilterOperator operation, params object?[] values) =>
            Filter.On(FieldPath.Of(field), operation, FilterValue.Many(values));
        Filter[] cases =
        [
            Filter.Eq("Category", "legal"), Leaf("Category", FilterOperator.Ne, "legal"),
            Filter.In("Category", ["legal", "finance"]), Set("Category", FilterOperator.Nin, "legal"),
            Leaf("Tags", FilterOperator.Has, "x"), Set("Tags", FilterOperator.HasAny, "z", "x"),
            Set("Tags", FilterOperator.HasAll, "x", "y"), Set("Tags", FilterOperator.HasNone, "x"),
            Leaf("Tags", FilterOperator.Size, 2), Leaf("Category", FilterOperator.Exists, true),
            Leaf("Category", FilterOperator.Exists, false),
            Filter.All(Filter.Eq("Category", "legal"), Leaf("Tags", FilterOperator.Has, "z")),
            Filter.Any(Filter.Eq("Category", "finance"), Leaf("Tags", FilterOperator.Has, "z")),
            Filter.Negate(Filter.Eq("Category", "legal"))
        ];
        foreach (var filter in cases)
        {
            var expected = corpus.Where(item => DictionaryFilterEvaluator.Compile(filter)(item.Metadata))
                .Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var actual = (await Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(100).Where(filter))).Items.Select(item => item.Id);
            Assert.True(expected.SetEquals(actual), $"Filter {filter} did not converge with the neutral oracle.");
        }
        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.Gt, "a"))));
        Assert.True(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Filters));
    }

    protected override async Task ProveV20SourcePoliciesAsync()
    {
        await AssertReadOnlySourcePolicyAsync<WeaviateReadOnlyDoc>();
        await AssertExternalSourcePolicyAsync<WeaviateExternalDoc>();
    }
}

[HostScoped]
public sealed class WeaviateReadOnlyDoc : Koan.Data.Core.Model.Entity;
[HostScoped]
public sealed class WeaviateExternalDoc : Koan.Data.Core.Model.Entity;
public sealed class WeaviateWrongShapeDoc : Koan.Data.Core.Model.Entity;
[HostScoped]
public sealed class WeaviateEuclideanDoc : Koan.Data.Core.Model.Entity;
[HostScoped]
public sealed class WeaviateDotProductDoc : Koan.Data.Core.Model.Entity;
