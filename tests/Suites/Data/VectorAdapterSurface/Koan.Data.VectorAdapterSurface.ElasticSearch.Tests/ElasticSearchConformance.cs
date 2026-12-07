using System.Buffers;
using System.Text;
using System.Text.Json;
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
using Koan.Data.Vector.Connector.ElasticSearch;
using Koan.Data.Vector.SearchEngine;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.ElasticSearch.Tests;

/// <summary>Live conformance suite for the Elasticsearch adapter.</summary>
public sealed class ElasticSearchConformance(ElasticSearchTestFactory fixture, ITestOutputHelper output)
    : VectorConformance<ElasticSearchTestFactory>(fixture, output)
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
        ["Koan:Data:ElasticSearch:Endpoint"] = Factory.Endpoint,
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

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential) => host.WithSettings(new Dictionary<string, string?>
    {
        ["Koan:Data:ElasticSearch:Endpoint"] = $"http://127.0.0.1:{port}",
        ["Koan:Data:ElasticSearch:ApiKey"] = credential,
        ["Koan:Data:ElasticSearch:DisableAutoDetection"] = "true",
        ["Koan:Data:Sources:VectorConformance:Adapter"] = "elasticsearch",
        ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto"
    });

    protected override void ConfigureSpaces(KoanApplicationBuilder koan)
        => koan.Data.Source("Default").Vector<ElasticSearchWrongShapeDoc>(v => v.Name("wrong").Dimensions(8));

    protected override async Task ProveV01SpacePlan()
    {
        await base.ProveV01SpacePlan();

        var factory = Host!.Services.GetRequiredService<ElasticSearchVectorAdapterFactory>();
        var container = StorageNameGenerator.Compose(
            typeof(ElasticSearchWrongShapeDoc),
            null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            "Default",
            Host.Services);
        var space = new VectorSpace(container, new VectorSpacePlan("Default", "wrong", 8, VectorMetric.Cosine, VectorVisibility.Session), string.Empty);
        var alias = SearchEngineStore<string>.IndexAlias(space);
        var smallPlan = new VectorSpacePlan("Default", "wrong", 4, VectorMetric.Cosine, VectorVisibility.Session);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            ElasticSearchDialect.Instance.WriteIndexDefinition(writer, smallPlan, alias);
        await Factory.PutIndex($"{alias}-000001", Encoding.UTF8.GetString(buffer.WrittenSpan));

        var shape = await Assert.ThrowsAsync<NodeNotReadyException>(() => Vector<ElasticSearchWrongShapeDoc>.EnsureCreated());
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
        Assert.Equal(1d, euclidean.Items[0].Similarity, 5);
        Assert.Equal(1d / 6d, euclidean.Items[1].Similarity, 3);
        Assert.Equal(VectorMetric.Euclidean, euclidean.Execution.Metric);

        await Vector<VectorSimilarityDotProductDoc>.Save("positive", Point(2));
        await Vector<VectorSimilarityDotProductDoc>.Save("zero", Point(0, 1));
        await Vector<VectorSimilarityDotProductDoc>.Save("negative", Point(-1));
        var dot = await Vector<VectorSimilarityDotProductDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["positive", "zero", "negative"], dot.Items.Select(item => item.Id));
        Assert.True(dot.Items[0].Similarity > dot.Items[1].Similarity);
        Assert.True(dot.Items[1].Similarity > dot.Items[2].Similarity);
        Assert.Equal(VectorMetric.DotProduct, dot.Execution.Metric);
    }

    protected override async Task ProveV13Filter()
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
        var factory = Host!.Services.GetRequiredService<ElasticSearchVectorAdapterFactory>();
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

public sealed class ElasticSearchWrongShapeDoc : Koan.Data.Core.Model.Entity;
