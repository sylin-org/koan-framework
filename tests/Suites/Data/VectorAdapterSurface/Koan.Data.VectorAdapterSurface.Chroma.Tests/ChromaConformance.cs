using Koan.Core;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Connector.Chroma;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.Chroma.Tests;

/// <summary>Live conformance suite for the Chroma network adapter (chromadb/chroma:1.5.9, REST v2).</summary>
public sealed class ChromaConformance(ChromaTestFactory fixture, ITestOutputHelper output)
    : VectorConformance<ChromaTestFactory>(fixture, output)
{
    protected override bool SupportsBackendRestart => true;
    protected override Task RestartBackend() => Factory.Restart();
    protected override bool HasReadOnlySource => true;
    protected override bool HasExternalSource => true;
    protected override int? ExpectedCandidatesConsidered => 2;

    protected override IReadOnlyDictionary<string, string?> SettingsForBoot() => new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Koan:Environment"] = "Test",
        ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
        ["Koan:Tenancy:Posture"] = "Closed",
        ["Koan:Data:Chroma:Endpoint"] = Factory.Endpoint,
        ["Koan:Data:Chroma:DisableAutoDetection"] = "true",
        ["Koan:Data:Sources:VectorConformance:Adapter"] = "chroma",
        ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto",
        [$"Koan:Data:Sources:{SourceA}:Adapter"] = "chroma",
        [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = "auto",
        [$"Koan:Data:Sources:{SourceB}:Adapter"] = "chroma",
        [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "chroma",
        ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
        ["Koan:Data:Sources:VectorExternal:Adapter"] = "chroma",
        ["Koan:Data:Sources:VectorExternal:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorExternal:StorageLifecycle"] = "External"
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential) => host.WithSettings(new Dictionary<string, string?>
    {
        ["Koan:Data:Chroma:Endpoint"] = $"http://127.0.0.1:{port}",
        ["Koan:Data:Chroma:ApiKey"] = credential,
        ["Koan:Data:Chroma:DisableAutoDetection"] = "true",
        ["Koan:Data:Sources:VectorConformance:Adapter"] = "chroma",
        ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto"
    });

    protected override void ConfigureSpaces(KoanApplicationBuilder koan)
        => koan.Data.Source("Default").Vector<ChromaWrongShapeDoc>(v => v.Name("wrong").Dimensions(8));

    protected override async Task ProveV01SpacePlan()
    {
        await base.ProveV01SpacePlan();

        // Chroma pins a collection's dimension from its first write; a pre-provisioned 4-dimensional
        // collection must be refused via NodeNotReadyException, not silently reused, when the plan declares 8.
        var factory = Host!.Services.GetRequiredService<ChromaVectorAdapterFactory>();
        var collection = StorageNameGenerator.Compose(
            typeof(ChromaWrongShapeDoc),
            null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            "Default",
            Host.Services).Value;
        await Factory.PutWrongShapeCollection(collection, 4);

        var shape = await Assert.ThrowsAsync<NodeNotReadyException>(() => Vector<ChromaWrongShapeDoc>.EnsureCreated());
        Assert.Contains("Dimensions", shape.Message, StringComparison.Ordinal);
        Assert.Contains("4", shape.Message, StringComparison.Ordinal);
    }

    protected override async Task ProveV08Similarity()
    {
        await base.ProveV08Similarity();

        await Vector<VectorSimilarityEuclideanDoc>.Save("same", Point(0));
        await Vector<VectorSimilarityEuclideanDoc>.Save("five-away", Point(3, 4));
        var euclidean = await Vector<VectorSimilarityEuclideanDoc>.Search(Point(0), query => query.Top(2));
        Assert.Equal(["same", "five-away"], euclidean.Items.Select(item => item.Id));
        Assert.Equal(1d, euclidean.Items[0].Similarity, 10);
        Assert.Equal(1d / 6d, euclidean.Items[1].Similarity, 5);
        Assert.Equal(VectorMetric.Euclidean, euclidean.Execution.Metric);

        await Vector<VectorSimilarityDotProductDoc>.Save("positive", Point(2));
        await Vector<VectorSimilarityDotProductDoc>.Save("zero", Point(0, 1));
        await Vector<VectorSimilarityDotProductDoc>.Save("negative", Point(-1));
        var dot = await Vector<VectorSimilarityDotProductDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["positive", "zero", "negative"], dot.Items.Select(item => item.Id));
        Assert.Equal(0.5d, dot.Items[1].Similarity, 10);
        Assert.True(dot.Items[0].Similarity > dot.Items[1].Similarity);
        Assert.True(dot.Items[1].Similarity > dot.Items[2].Similarity);
        Assert.Equal(VectorMetric.DotProduct, dot.Execution.Metric);
    }

    protected override async Task ProveV13Filter()
    {
        var corpus = new (string Id, Dictionary<string, object?> Metadata)[]
        {
            ("a", new() { ["Category"] = "legal", ["Priority"] = 1L }),
            ("b", new() { ["Category"] = "legal", ["Priority"] = 3L }),
            ("c", new() { ["Category"] = "finance", ["Priority"] = 2L }),
            ("d", new() { ["Category"] = "finance", ["Priority"] = 5L }),
            ("e", new() { ["Priority"] = 4L })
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
            Filter.All(Filter.Eq("Category", "legal"), Leaf("Priority", FilterOperator.Gte, 3L)),
            Filter.Any(Filter.Eq("Category", "finance"), Leaf("Priority", FilterOperator.Lte, 1L)),
            // Unpushable filters widen cleanly via FilterWalker residual evaluation without throwing.
            Leaf("Category", FilterOperator.StartsWith, "fin"),
            Filter.Negate(Filter.Eq("Category", "legal")),
            Leaf("Category", FilterOperator.Exists, true),
            Leaf("Category", FilterOperator.Gt, "j"),
            Leaf("Detail.Count", FilterOperator.Eq, 2),
            Leaf("Category", FilterOperator.Eq, null)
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

        var startsWith = await Vector<VectorConformancePartitionDoc>.Search(
            Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.StartsWith, "fin")));
        Assert.Equal(["c", "d"], startsWith.Items.Select(static item => item.Id).OrderBy(static id => id, StringComparer.Ordinal));
        Assert.Equal(VectorSearchAccuracy.Approximate, startsWith.Execution.Accuracy);
    }

    protected override async Task ProveV20SourcePolicies()
    {
        await AssertReadOnlySourcePolicy<VectorConformanceReadOnlyDoc>();
        await AssertExternalSourcePolicy<VectorConformanceExternalDoc>();
    }

    protected override async Task AssertDisposedRepositoryThrows()
    {
        var factory = Host!.Services.GetRequiredService<ChromaVectorAdapterFactory>();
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

public sealed class ChromaWrongShapeDoc : Koan.Data.Core.Model.Entity;
