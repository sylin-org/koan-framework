using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Connector.RedisVector;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Redis;
using Koan.Tenancy;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.RedisVector.Tests;

/// <summary>Live conformance suite for Redis Search on the shared Redis backend.</summary>
public sealed class RedisVectorConformance(RedisVectorTestFactory fixture, ITestOutputHelper output)
    : VectorConformance<RedisVectorTestFactory>(fixture, output)
{
    protected override bool? ExpectedBulkCapabilities => true;
    protected override bool SupportsBackendRestart => true;
    protected override Task RestartBackend()
        => Factory.Restart(Host!.Services.GetRequiredService<IConnectionMultiplexer>());
    protected override bool HasReadOnlySource => true;
    protected override bool HasExternalSource => true;
    protected override int? ExpectedCandidatesConsidered => 2;
    protected override VectorSearchAccuracy ExpectedSearchAccuracy => VectorSearchAccuracy.Exact;

    protected override IReadOnlyDictionary<string, string?> SettingsForBoot() => new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Koan:Environment"] = "Test",
        ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
        ["Koan:Tenancy:Posture"] = "Closed",
        ["ConnectionStrings:Redis"] = Factory.ConnectionString,
        ["Koan:Data:Sources:Default:Adapter"] = "redis",
        ["Koan:Data:Sources:Default:ConnectionString"] = Factory.ConnectionString,
        ["Koan:Data:Sources:Default:Database"] = "1",
        ["Koan:Data:Sources:VectorConformance:Adapter"] = "redis-vector",
        ["Koan:Data:Sources:VectorConformance:ConnectionString"] = Factory.ConnectionString,
        [$"Koan:Data:Sources:{SourceA}:Adapter"] = "redis",
        [$"Koan:Data:Sources:{SourceA}:redis:ConnectionString"] = Factory.ConnectionString,
        [$"Koan:Data:Sources:{SourceB}:Adapter"] = "redis-vector",
        [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = Factory.ConnectionString,
        ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "redis-vector",
        ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = Factory.ConnectionString,
        ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
        ["Koan:Data:Sources:VectorExternal:Adapter"] = "redis-vector",
        ["Koan:Data:Sources:VectorExternal:ConnectionString"] = Factory.ConnectionString,
        ["Koan:Data:Sources:VectorExternal:StorageLifecycle"] = "External"
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"127.0.0.1:{port},password={credential},connectTimeout=2000,syncTimeout=2000,abortConnect=false";
        host.WithSettings(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Redis"] = cs,
            ["Koan:Data:Redis:DisableAutoDetection"] = "true",
            ["Koan:Data:Redis:ConnectionString"] = cs,
            ["Koan:Data:RedisVector:DisableAutoDetection"] = "true",
            ["Koan:Data:Sources:Default:Adapter"] = "redis",
            ["Koan:Data:Sources:Default:ConnectionString"] = cs,
            ["Koan:Data:Sources:Default:Database"] = "1",
            ["Koan:Data:Sources:VectorConformance:Adapter"] = "redis-vector",
            ["Koan:Data:Sources:VectorConformance:ConnectionString"] = cs,
            [$"Koan:Data:Sources:{SourceA}:redis:ConnectionString"] = cs,
            [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = cs,
            ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = cs,
            ["Koan:Data:Sources:VectorExternal:ConnectionString"] = cs
        });
    }

    protected override void ConfigureSpaces(KoanApplicationBuilder koan)
    {
        koan.Data.Source("Default").Vector<RedisVectorCoexistDoc>(space => Space(space, "coexist"));
        koan.Data.Source("Default").Vector<RedisVectorWrongShapeDoc>(space => Space(space, "wrong"));
    }

    protected override async Task ProveV01SpacePlan()
    {
        await base.ProveV01SpacePlan();

        var factory = Host!.Services.GetRequiredService<RedisVectorVectorAdapterFactory>();
        var physical = StorageNameGenerator.Compose(
            typeof(RedisVectorWrongShapeDoc),
            partition: null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            source: "Default",
            services: Host.Services).Value;
        await Factory.CreateWrongShapeIndex($"koan_vector_{physical}", dimensions: 4, "__koan_embedding");
        var shape = await Assert.ThrowsAsync<Koan.Core.Failures.AdapterFailureException>(
            () => Vector<RedisVectorWrongShapeDoc>.EnsureCreated());
        Assert.Contains("Dimensions", shape.ToString(), StringComparison.Ordinal);

        var good = StorageNameGenerator.Compose(
            typeof(VectorConformancePartitionDoc),
            partition: null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            source: "VectorConformance",
            services: Host.Services).Value;
        await Factory.AssertFlatIndex($"koan_vector_{good}", dimensions: 8, metric: "COSINE");
    }

    protected override async Task ProveV03Upsert()
    {
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(2), new { Version = 1, Stale = "remove" });
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(0, 3), new { Version = 2 });
        var point = Assert.IsType<VectorPoint<string>>(await Vector<VectorConformancePartitionDoc>.Get("same"));
        Assert.Equal(Point(0, 3), point.Embedding.ToArray(), new FloatToleranceComparer(0.00001f));
        var metadata = Assert.IsType<DataObject>(point.Metadata);
        Assert.Equal(2L, Convert.ToInt64(Value(metadata, "Version")));
        Assert.DoesNotContain(metadata.Properties, property => property.Name == "Stale");
        Assert.Empty((await Vector<VectorConformancePartitionDoc>.Search(
            Point(0, 3), query => query.Top(10).Where(Filter.Eq("Stale", "remove")))).Items);
        Assert.Single((await Vector<VectorConformancePartitionDoc>.Search(Point(0, 1), query => query.Top(10))).Items);

        await new RedisVectorCoexistDoc { Id = "coexist", Title = "record payload" }.Save();
        await Vector<RedisVectorCoexistDoc>.Save("coexist", Point(1), new { Title = "vector payload" });
        Assert.Equal("record payload", (await RedisVectorCoexistDoc.Get("coexist"))?.Title);
        Assert.Equal(
            "vector payload",
            Value(Assert.IsType<DataObject>((await Vector<RedisVectorCoexistDoc>.Get("coexist"))?.Metadata), "Title"));

        var provider = Host!.Services.GetRequiredService<IRedisConnectionProvider>();
        var standard = Host.Services.GetRequiredService<IConnectionMultiplexer>();
        Assert.Same(provider.GetDefault(), standard);
    }

    protected override async Task ProveV06Metadata()
    {
        await base.ProveV06Metadata();
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("reserved"));

        await Vector<VectorConformancePartitionDoc>.Save("wide-number", Point(1),
            new Dictionary<string, object?> { ["Wide"] = double.MaxValue });
        var wide = Assert.IsType<DataObject>((await Vector<VectorConformancePartitionDoc>.Get("wide-number"))!.Metadata);
        Assert.Equal(double.MaxValue, Assert.IsType<double>(Value(wide, "Wide")));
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

        var starts = await Vector<VectorConformancePartitionDoc>.Search(
            Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.StartsWith, "fin")));
        Assert.Equal(["c", "d"], starts.Items.Select(static item => item.Id).OrderBy(static id => id, StringComparer.Ordinal));
        Assert.Equal(VectorSearchAccuracy.Approximate, starts.Execution.Accuracy);
        await Vector<VectorConformancePartitionDoc>.Save("wide-number", Point(1),
            new Dictionary<string, object?> { ["Wide"] = 1e28d });
        var wide = await Vector<VectorConformancePartitionDoc>.Search(
            Point(1), query => query.Top(10).Where(Leaf("Wide", FilterOperator.Gt, 0d)));
        Assert.Contains(wide.Items, item => item.Id == "wide-number");
        Assert.True(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Filters));
    }

    protected override async Task ProveV17Bulk()
    {
        var capabilities = Vector<VectorConformancePartitionDoc>.GetCapabilities();
        Assert.True(capabilities.Has(VectorCaps.BulkUpsert));
        Assert.True(capabilities.Has(VectorCaps.BulkDelete));
        await Vector<VectorConformancePartitionDoc>.Save("a", Point(1));
        var saved = await Vector<VectorConformancePartitionDoc>.Save([
            ("a", Point(0, 1), (object?)null),
            ("b", Point(1), (object?)null)
        ]);
        Assert.Equal(2, saved);
        Assert.Equal(Point(0, 1), (await Vector<VectorConformancePartitionDoc>.Get("a"))!.Embedding.ToArray(),
            new FloatToleranceComparer(0.00001f));
        Assert.NotNull(await Vector<VectorConformancePartitionDoc>.Get("b"));
        Assert.Equal(2, await Vector<VectorConformancePartitionDoc>.Delete(["b", "missing", "a"]));
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("a"));
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("b"));
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("missing"));
    }

    protected override async Task ProveV20LifecyclePolicy()
    {
        Assert.Equal(RedisVectorTestFactory.ExpectedSearchModuleVersion, Factory.SearchModuleVersion);
        await Task.WhenAll(
            Vector<VectorConformancePartitionDoc>.EnsureCreated(),
            Vector<VectorSimilarityEuclideanDoc>.EnsureCreated());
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
            Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("same"));

        using (EntityContext.Partition("alpha"))
            await Vector<VectorConformancePartitionDoc>.Save("clear", Point(1));
        using (EntityContext.Partition("beta"))
            await Vector<VectorConformancePartitionDoc>.Save("clear", Point(0, 1));
        using (EntityContext.Partition("alpha"))
            await Vector<VectorConformancePartitionDoc>.Clear();
        using (EntityContext.Partition("alpha"))
            Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("clear"));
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
            Assert.Null(await Vector<VectorConformanceShardedDoc>.Get("same"));
        }
        using (EntityContext.Source(SourceB))
            Assert.NotNull(await Vector<VectorConformanceShardedDoc>.Get("same"));

        using (EntityContext.Source(SourceA))
            await Vector<VectorConformanceShardedDoc>.Save("clear", Point(1));
        using (EntityContext.Source(SourceB))
            await Vector<VectorConformanceShardedDoc>.Save("clear", Point(0, 1));
        using (EntityContext.Source(SourceA))
            await Vector<VectorConformanceShardedDoc>.Clear();
        using (EntityContext.Source(SourceA))
            Assert.Null(await Vector<VectorConformanceShardedDoc>.Get("clear"));
        using (EntityContext.Source(SourceB))
            Assert.NotNull(await Vector<VectorConformanceShardedDoc>.Get("clear"));
    }

    protected override async Task ProveV23FailureLifecycle()
    {
        await base.ProveV23FailureLifecycle();
        Assert.Equal("durable", Assert.Single((await Vector<VectorConformancePartitionDoc>
            .Search(Point(1), query => query.Top(1))).Items).Id);
    }

    protected override async Task AssertDisposedRepositoryThrows()
    {
        var factory = Host!.Services.GetRequiredService<RedisVectorVectorAdapterFactory>();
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

public sealed class RedisVectorWrongShapeDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class RedisVectorCoexistDoc : Koan.Data.Core.Model.Entity
{
    public string Title { get; set; } = string.Empty;
}
