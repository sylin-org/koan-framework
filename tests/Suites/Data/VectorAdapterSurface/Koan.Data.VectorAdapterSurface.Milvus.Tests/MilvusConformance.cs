using Koan.Core;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Connector.Milvus;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.Milvus.Tests;

/// <summary>Live conformance suite for the Milvus adapter.</summary>
public sealed class MilvusConformance(MilvusTestFactory fixture, ITestOutputHelper output)
    : VectorConformance<MilvusTestFactory>(fixture, output)
{
    protected override bool? ExpectedBulkCapabilities => true;
    protected override bool SupportsBackendRestart => true;
    protected override Task RestartBackend() => Factory.Restart();
    protected override int WarmPathIterations => 8;
    protected override TimeSpan WarmPathBudget => TimeSpan.FromSeconds(30);
    protected override bool HasReadOnlySource => true;
    protected override bool HasExternalSource => true;
    protected override int? ExpectedCandidatesConsidered => 2;

    protected override IReadOnlyDictionary<string, string?> SettingsForBoot() => new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Koan:Environment"] = "Test",
        ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
        ["Koan:Tenancy:Posture"] = "Closed",
        ["Koan:Data:Milvus:Endpoint"] = Factory.Endpoint,
        ["Koan:Data:Milvus:DisableAutoDetection"] = "true",
        ["Koan:Data:Sources:VectorConformance:Adapter"] = "milvus",
        ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto",
        [$"Koan:Data:Sources:{SourceA}:Adapter"] = "milvus",
        [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = "auto",
        [$"Koan:Data:Sources:{SourceB}:Adapter"] = "milvus",
        [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "milvus",
        ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
        ["Koan:Data:Sources:VectorExternal:Adapter"] = "milvus",
        ["Koan:Data:Sources:VectorExternal:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorExternal:StorageLifecycle"] = "External"
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential) => host.WithSettings(new Dictionary<string, string?>
    {
        ["Koan:Data:Milvus:Endpoint"] = $"http://127.0.0.1:{port}",
        ["Koan:Data:Milvus:Token"] = credential,
        ["Koan:Data:Milvus:DisableAutoDetection"] = "true",
        ["Koan:Data:Sources:VectorConformance:Adapter"] = "milvus",
        ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto"
    });

    protected override void ConfigureSpaces(KoanApplicationBuilder koan)
        => koan.Data.Source("Default").Vector<MilvusWrongShapeDoc>(v => v.Name("wrong").Dimensions(8));

    protected override async Task ProveV01SpacePlan()
    {
        await base.ProveV01SpacePlan();

        var factory = Host!.Services.GetRequiredService<MilvusVectorAdapterFactory>();
        var container = StorageNameGenerator.Compose(
            typeof(MilvusWrongShapeDoc),
            null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            "Default",
            Host.Services);
        await Factory.PutCollection(MilvusStore<string>.CollectionName(container.Value));

        var shape = await Assert.ThrowsAsync<NodeNotReadyException>(() => Vector<MilvusWrongShapeDoc>.EnsureCreated());
        Assert.Contains("Schema", shape.Message, StringComparison.Ordinal);
        Assert.Contains("Model", shape.Message, StringComparison.Ordinal);
    }

    protected override async Task ProveV06Metadata()
    {
        await base.ProveV06Metadata();
        await Vector<VectorConformancePartitionDoc>.Save("meta-suffix", Point(1), new Dictionary<string, object?>
        {
            ["user__koan"] = "preserved"
        });
        var metadata = Assert.IsType<DataObject>((await Vector<VectorConformancePartitionDoc>.Get("meta-suffix"))!.Metadata);
        Assert.Equal("preserved", Value(metadata, "user__koan"));
    }

    protected override async Task ProveV08Similarity()
    {
        await base.ProveV08Similarity();

        await Vector<VectorSimilarityEuclideanDoc>.Save("same", Point(0));
        await Vector<VectorSimilarityEuclideanDoc>.Save("five-away", Point(3, 4));
        var euclidean = await Vector<VectorSimilarityEuclideanDoc>.Search(Point(0), query => query.Top(2));
        Assert.Equal(1d, euclidean.Items[0].Similarity, 10);
        Assert.Equal(1d / 6d, euclidean.Items[1].Similarity, 5);

        await Vector<VectorSimilarityDotProductDoc>.Save("positive", Point(2));
        await Vector<VectorSimilarityDotProductDoc>.Save("zero", Point(0, 1));
        await Vector<VectorSimilarityDotProductDoc>.Save("negative", Point(-1));
        var dot = await Vector<VectorSimilarityDotProductDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["positive", "zero", "negative"], dot.Items.Select(item => item.Id));
        Assert.True(dot.Items[0].Similarity > dot.Items[1].Similarity);
        Assert.True(dot.Items[1].Similarity > dot.Items[2].Similarity);
    }

    protected override async Task ProveV13Filter()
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
            Leaf("Category", FilterOperator.Exists, true),
            Leaf("Category", FilterOperator.Exists, false),
            Filter.All(Filter.Eq("Category", "legal"), Leaf("Tags", FilterOperator.Has, "z")),
            Filter.Any(Filter.Eq("Category", "finance"), Leaf("Tags", FilterOperator.Has, "z")),
            Filter.Negate(Filter.Eq("Category", "legal")),
            Leaf("Category", FilterOperator.Gt, "a"),
            Leaf("Category", FilterOperator.StartsWith, "fin")
        ];
        foreach (var filter in cases)
        {
            var expected = corpus.Where(item => DictionaryFilterEvaluator.Compile(filter)(item.Metadata))
                .Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var actual = (await Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(100).Where(filter))).Items.Select(item => item.Id);
            Assert.True(expected.SetEquals(actual), $"Filter {filter} did not converge with the neutral oracle.");
        }

        var startsWith = await Vector<VectorConformancePartitionDoc>.Search(
            Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.StartsWith, "fin")));
        Assert.Equal(["c", "d"], startsWith.Items.Select(static item => item.Id).OrderBy(static id => id, StringComparer.Ordinal));
        Assert.Equal(VectorSearchAccuracy.Approximate, startsWith.Execution.Accuracy);
        Assert.True(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Filters));
    }

    protected override async Task ProveV20SourcePolicies()
    {
        await AssertReadOnlySourcePolicy<VectorConformanceReadOnlyDoc>();
        await AssertExternalSourcePolicy<VectorConformanceExternalDoc>();
    }

    protected override async Task AssertDisposedRepositoryThrows()
    {
        var factory = Host!.Services.GetRequiredService<MilvusVectorAdapterFactory>();
        var plan = new VectorSpacePlan("disposed", "disposed", 8, VectorMetric.Cosine, VectorVisibility.Session);
        var store = factory.CreateStore<VectorConformancePartitionDoc, string>(Host.Services, null!, plan);
        var container = StorageNameGenerator.Compose(
            typeof(VectorConformancePartitionDoc),
            null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            "disposed",
            Host.Services);
        var space = new VectorSpace(container, plan, string.Empty);
        ((IDisposable)store).Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            store.Write(new VectorWriteBatch([new VectorWriteItem(new StorageId("x", "x"), Point(1), null)]), space, default));
    }
}

public sealed class MilvusWrongShapeDoc : Koan.Data.Core.Model.Entity;
