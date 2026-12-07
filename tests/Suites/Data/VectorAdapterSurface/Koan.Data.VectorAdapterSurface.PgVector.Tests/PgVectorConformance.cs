using Koan.Core;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Relational.Npgsql;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Connector.PgVector;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Tenancy;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.PgVector.Tests;

/// <summary>Live conformance suite for the PgVector network reference adapter.</summary>
public sealed class PgVectorConformance(PgVectorTestFactory fixture, ITestOutputHelper output)
    : VectorConformance<PgVectorTestFactory>(fixture, output)
{
    protected override bool? ExpectedBulkCapabilities => true;
    protected override VectorSearchAccuracy ExpectedSearchAccuracy => VectorSearchAccuracy.Exact;
    protected override int? ExpectedCandidatesConsidered => 2;
    protected override bool SupportsBackendRestart => true;
    protected override Task RestartBackend() => Factory.Restart();
    protected override bool HasReadOnlySource => true;
    protected override bool HasExternalSource => true;

    protected override IReadOnlyDictionary<string, string?> SettingsForBoot() => new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Koan:Environment"] = "Test",
        ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
        ["Koan:Tenancy:Posture"] = "Closed",
        ["Koan:Data:PgVector:DisableAutoDetection"] = "true",
        ["Koan:Data:Postgres:ConnectionString"] = Factory.ConnectionString,
        ["Koan:Data:Sources:Default:Adapter"] = "postgres",
        ["Koan:Data:Sources:Default:ConnectionString"] = Factory.ConnectionString,
        ["Koan:Data:Sources:VectorConformance:Adapter"] = "pgvector",
        ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto",
        [$"Koan:Data:Sources:{SourceA}:Adapter"] = "postgres",
        [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = Factory.ConnectionString,
        [$"Koan:Data:Sources:{SourceB}:Adapter"] = "postgres",
        [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = Factory.ConnectionString,
        ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "pgvector",
        ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
        ["Koan:Data:Sources:VectorExternal:Adapter"] = "pgvector",
        ["Koan:Data:Sources:VectorExternal:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorExternal:StorageLifecycle"] = "External"
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"Host=127.0.0.1;Port={port};Database=koan;Username=postgres;Password={credential};Timeout=2";
        host.WithSettings(new Dictionary<string, string?>
        {
            ["Koan:Data:PgVector:DisableAutoDetection"] = "true",
            ["Koan:Data:PgVector:ConnectionString"] = cs,
            ["Koan:Data:Postgres:DisableAutoDetection"] = "true",
            ["Koan:Data:Postgres:ConnectionString"] = cs,
            ["Koan:Data:Sources:Default:Adapter"] = "postgres",
            ["Koan:Data:Sources:Default:ConnectionString"] = cs,
            ["Koan:Data:Sources:VectorConformance:Adapter"] = "pgvector",
            ["Koan:Data:Sources:VectorConformance:ConnectionString"] = cs,
            [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = cs,
            [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = cs
        });
    }

    protected override void ConfigureSpaces(KoanApplicationBuilder koan)
    {
        koan.Data.Source("Default").Vector<PgVectorCoexistDoc>(space => Space(space, "coexist"));
        koan.Data.Source("Default").Vector<PgVectorWrongShapeDoc>(v => v.Name("wrong").Dimensions(8));
    }

    protected override async Task ProveV01SpacePlan()
    {
        await base.ProveV01SpacePlan();

        var factory = Host!.Services.GetRequiredService<PgVectorVectorAdapterFactory>();
        var table = StorageNameGenerator.Compose(
            typeof(PgVectorWrongShapeDoc),
            partition: null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            source: "Default",
            services: Host.Services).Value;
        await Factory.CreateWrongShapeTable(table, dimensions: 4);
        var shape = await Assert.ThrowsAsync<NodeNotReadyException>(() => Vector<PgVectorWrongShapeDoc>.EnsureCreated());
        Assert.Contains("Dimensions", shape.Message, StringComparison.Ordinal);
        Assert.Contains("4", shape.Message, StringComparison.Ordinal);
    }

    protected override async Task ProveV03Upsert()
    {
        await base.ProveV03Upsert();

        await new PgVectorCoexistDoc { Id = "coexist", Title = "record payload" }.Save();
        await Vector<PgVectorCoexistDoc>.Save("coexist", Point(1), new { Title = "vector payload" });
        Assert.Equal("record payload", (await PgVectorCoexistDoc.Get("coexist"))?.Title);
        Assert.Equal(
            "vector payload",
            Value(Assert.IsType<DataObject>((await Vector<PgVectorCoexistDoc>.Get("coexist"))?.Metadata), "Title"));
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
        Assert.True(dot.Items[0].Similarity > dot.Items[1].Similarity);
        Assert.True(dot.Items[1].Similarity > dot.Items[2].Similarity);
        Assert.Equal(VectorMetric.DotProduct, dot.Execution.Metric);
        Assert.All(euclidean.Items.Concat(dot.Items), item =>
        {
            Assert.True(double.IsFinite(item.Similarity));
            Assert.InRange(item.Similarity, 0d, 1d);
        });
    }

    protected override async Task ProveV10ExecutionTruth()
    {
        await Vector<VectorConformancePartitionDoc>.Save("one", Point(1));
        var factory = Host!.Services.GetRequiredService<PgVectorVectorAdapterFactory>();
        var table = StorageNameGenerator.Compose(
            typeof(VectorConformancePartitionDoc),
            partition: null,
            factory.GetNamingCapability(Host.Services),
            factory.Names,
            source: "VectorConformance",
            services: Host.Services).Value;
        await Factory.CreateCosineHnswIndex(table);
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(1));
        Assert.Equal(VectorSearchAccuracy.Exact, result.Execution.Accuracy);
        Assert.Equal(VectorMetric.Cosine, result.Execution.Metric);
        Assert.Equal(1, result.Execution.CandidatesConsidered);
        Assert.Null(result.Continuation);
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
        await Vector<VectorConformancePartitionDoc>.Save("prefilter-near", Point(1), new { Gate = "excluded" });
        await Vector<VectorConformancePartitionDoc>.Save("prefilter-far", Point(0, 1), new { Gate = "included" });
        var prefiltered = await Vector<VectorConformancePartitionDoc>.Search(
            Point(1), query => query.Top(1).Where(Filter.Eq("Gate", "included")));
        Assert.Equal("prefilter-far", Assert.Single(prefiltered.Items).Id);

        var startsWith = await Vector<VectorConformancePartitionDoc>.Search(
            Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.StartsWith, "fin")));
        Assert.Equal(["c", "d"], startsWith.Items.Select(static item => item.Id).OrderBy(static id => id, StringComparer.Ordinal));
        Assert.Equal(VectorSearchAccuracy.Approximate, startsWith.Execution.Accuracy);
    }

    protected override async Task AssertDisposedRepositoryThrows()
    {
        var factory = Host!.Services.GetRequiredService<PgVectorVectorAdapterFactory>();
        var plan = new VectorSpacePlan("disposed", "disposed", 8, VectorMetric.Cosine, VectorVisibility.Session);
        await using var connector = new NpgsqlConnector();
        using var services = new ServiceCollection().AddSingleton(connector).BuildServiceProvider();
        var store = factory.CreateStore<VectorConformancePartitionDoc, string>(services, null!, plan);
        var container = StorageNameGenerator.Compose(
            typeof(VectorConformancePartitionDoc),
            null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            "disposed",
            Host.Services);
        var space = new VectorSpace(container, plan, string.Empty);
        await connector.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            store.Write(new VectorWriteBatch([new VectorWriteItem(new StorageId("x", "x"), Point(1), null)]), space, default));
    }

    protected override async Task ProveV20LifecyclePolicy()
    {
        await Factory.DropVectorExtension();
        Assert.False(await Factory.HasVectorExtension());
        await Task.WhenAll(
            Vector<VectorConformancePartitionDoc>.EnsureCreated(),
            Vector<VectorSimilarityEuclideanDoc>.EnsureCreated());
        Assert.True(await Factory.HasVectorExtension());
        await base.ProveV20LifecyclePolicy();
    }

    protected override async Task ProveV20SourcePolicies()
    {
        await AssertReadOnlySourcePolicy<VectorConformanceReadOnlyDoc>();
        await AssertExternalSourcePolicy<VectorConformanceExternalDoc>();
    }

    protected override async Task ProveV21Isolation()
    {
        await base.ProveV21Isolation();

        using (EntityContext.Partition("alpha"))
            await Vector<VectorConformancePartitionDoc>.Save("clear", Point(1));
        using (EntityContext.Partition("beta"))
            await Vector<VectorConformancePartitionDoc>.Save("clear", Point(0, 1));
        using (EntityContext.Partition("alpha"))
            await Vector<VectorConformancePartitionDoc>.Clear();
        using (EntityContext.Partition("beta"))
            Assert.NotNull(await Vector<VectorConformancePartitionDoc>.Get("clear"));

        using (EntityContext.Source(SourceA))
            await Vector<VectorConformanceShardedDoc>.Save("same", Point(1));
        using (EntityContext.Source(SourceB))
            await Vector<VectorConformanceShardedDoc>.Save("same", Point(0, 1));
        using (EntityContext.Source(SourceA))
        {
            Assert.Equal(Point(1), (await Vector<VectorConformanceShardedDoc>.Get("same"))!.Embedding.ToArray(),
                new FloatToleranceComparer(0.00001f));
            Assert.Equal("same", Assert.Single((await Vector<VectorConformanceShardedDoc>
                .Search(Point(1), query => query.Top(10))).Items).Id);
            Assert.True(await Vector<VectorConformanceShardedDoc>.Delete("same"));
        }
        using (EntityContext.Source(SourceB))
            Assert.NotNull(await Vector<VectorConformanceShardedDoc>.Get("same"));

        using (EntityContext.Source(SourceA))
            await Vector<VectorConformanceShardedDoc>.Save("clear", Point(1));
        using (EntityContext.Source(SourceB))
            await Vector<VectorConformanceShardedDoc>.Save("clear", Point(0, 1));
        using (EntityContext.Source(SourceA))
            await Vector<VectorConformanceShardedDoc>.Clear();
        using (EntityContext.Source(SourceB))
            Assert.NotNull(await Vector<VectorConformanceShardedDoc>.Get("clear"));
    }
}

public sealed class PgVectorWrongShapeDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class PgVectorCoexistDoc : Koan.Data.Core.Model.Entity
{
    public string Title { get; set; } = string.Empty;
}
