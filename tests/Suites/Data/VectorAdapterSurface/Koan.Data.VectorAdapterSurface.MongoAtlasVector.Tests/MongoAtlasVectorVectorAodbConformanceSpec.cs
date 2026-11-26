using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Connector.MongoAtlasVector;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Koan.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.MongoAtlasVector.Tests;

/// <summary>Live conformance suite for native exact search on MongoDB Atlas.</summary>
public sealed class MongoAtlasVectorVectorAodbConformanceSpec(MongoAtlasVectorTestFactory fixture)
    : VectorAodbConformanceSpecsBase
{
    private const string SearchIndex = "koan_vector";
    private const string EmbeddingField = "__koan_embedding";

    protected override bool? ExpectedBulkCapabilities => true;
    protected override bool SupportsBackendRestart => true;
    protected override Task RestartBackendAsync() => fixture.Restart();
    protected override TimeSpan WarmPathBudget => TimeSpan.FromSeconds(25);

    protected override async Task<(IntegrationHost? host, string? skip)> BootHostAsync()
    {
        if (!fixture.IsAvailable) return (null, fixture.UnavailableReason);
        await fixture.Reset().ConfigureAwait(false);
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
            ["Koan:Tenancy:Posture"] = "Closed",
            ["Koan:Data:Mongo:DisableAutoDetection"] = "true",
            ["Koan:Data:Mongo:ConnectionString"] = fixture.ConnectionString,
            ["Koan:Data:Mongo:Database"] = fixture.RecordDatabase,
            ["Koan:Data:MongoAtlasVector:DisableAutoDetection"] = "true",
            ["Koan:Data:MongoAtlasVector:ConnectionString"] = fixture.ConnectionString,
            ["Koan:Data:MongoAtlasVector:Database"] = fixture.VectorDatabase,
            ["Koan:Data:Sources:Default:Adapter"] = "mongo",
            ["Koan:Data:Sources:Default:ConnectionString"] = fixture.ConnectionString,
            ["Koan:Data:Sources:VectorConformance:Adapter"] = "mongo-atlas-vector",
            ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto",
            [$"Koan:Data:Sources:{SourceA}:Adapter"] = "mongo-atlas-vector",
            [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = "auto",
            [$"Koan:Data:Sources:{SourceB}:Adapter"] = "mongo-atlas-vector",
            [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "mongo-atlas-vector",
            ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
            ["Koan:Data:Sources:VectorExternal:Adapter"] = "mongo-atlas-vector",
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
                shared.Vector<MongoAtlasVectorEuclideanDoc>(space =>
                    Space(space, "euclidean", VectorMetric.Euclidean));
                shared.Vector<MongoAtlasVectorDotProductDoc>(space =>
                    Space(space, "dot", VectorMetric.DotProduct));
                koan.Data.Source("Default").Vector<MongoAtlasVectorCoexistDoc>(space => Space(space, "coexist"));
                koan.Data.Source("VectorReadOnly").Vector<MongoAtlasVectorReadOnlyDoc>(space =>
                    Space(space, "readonly"));
                koan.Data.Source("VectorExternal").Vector<MongoAtlasVectorExternalDoc>(space =>
                    Space(space, "external"));
                koan.Data.Source(SourceA).Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));
                koan.Data.Source(SourceB).Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));
            }))
            .StartAsync()
            .ConfigureAwait(false);
        return (host, null);
    }

    private string Collection<TEntity>(string source = "VectorConformance", string? partition = null)
        where TEntity : class
    {
        var factory = Host!.Services.GetRequiredService<MongoAtlasVectorAdapterFactory>();
        return StorageNameGenerator.Resolve(
            factory.Provider,
            typeof(TEntity),
            partition,
            source,
            () => factory.GetNamingCapability(Host.Services),
            Host.Services);
    }

    protected override async Task ProveV01SpacePlanAsync()
    {
        await base.ProveV01SpacePlanAsync();

        var factory = Host!.Services.GetRequiredService<MongoAtlasVectorAdapterFactory>();
        var dimensionCollection = Collection<MongoAtlasVectorWrongDimensionDoc>("Default");
        await fixture.CreateWrongShapeIndex(dimensionCollection, SearchIndex, 4, "cosine");
        var dimensionRepository = factory.Create<MongoAtlasVectorWrongDimensionDoc, string>(
            Host.Services,
            new VectorSpacePlan("Default", "wrong-dimension", 8, VectorMetric.Cosine, VectorVisibility.Session));
        var dimension = await Assert.ThrowsAsync<InvalidOperationException>(
            () => dimensionRepository.VectorEnsureCreated());
        Assert.Contains("dimension", dimension.Message, StringComparison.OrdinalIgnoreCase);

        var metricCollection = Collection<MongoAtlasVectorWrongMetricDoc>("Default");
        await fixture.CreateWrongShapeIndex(metricCollection, SearchIndex, 8, "euclidean");
        var metricRepository = factory.Create<MongoAtlasVectorWrongMetricDoc, string>(
            Host.Services,
            new VectorSpacePlan("Default", "wrong-metric", 8, VectorMetric.Cosine, VectorVisibility.Session));
        var metric = await Assert.ThrowsAsync<InvalidOperationException>(
            () => metricRepository.VectorEnsureCreated());
        Assert.True(
            metric.Message.Contains("metric", StringComparison.OrdinalIgnoreCase) ||
            metric.Message.Contains("similarity", StringComparison.OrdinalIgnoreCase),
            $"Expected a native metric mismatch, but received: {metric.Message}");
    }

    protected override async Task ProveV02EmbeddingBoundariesAsync()
    {
        await base.ProveV02EmbeddingBoundariesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => Vector<VectorConformancePartitionDoc>.Save("short", [1f]));

        await Vector<MongoAtlasVectorEuclideanDoc>.Save("euclidean-zero", Point(0));
        var zero = await Vector<MongoAtlasVectorEuclideanDoc>.Search(Point(0), query => query.Top(1));
        Assert.Equal("euclidean-zero", Assert.Single(zero.Items).Id);
    }

    protected override async Task ProveV03UpsertAsync()
    {
        await base.ProveV03UpsertAsync();

        await new MongoAtlasVectorCoexistDoc { Id = "coexist", Title = "record payload" }.Save();
        await Vector<MongoAtlasVectorCoexistDoc>.Save("coexist", Point(1), new { Title = "vector payload" });
        Assert.Equal("record payload", (await MongoAtlasVectorCoexistDoc.Get("coexist"))?.Title);
        Assert.Equal(
            "vector payload",
            Value(Assert.IsType<DataObject>((await Vector<MongoAtlasVectorCoexistDoc>.Get("coexist"))?.Metadata),
                "Title"));

        var collection = Collection<MongoAtlasVectorCoexistDoc>("Default");
        var vector = await fixture.Database().GetCollection<BsonDocument>(collection)
            .Find(Builders<BsonDocument>.Filter.Eq("__koan_id", "coexist"))
            .SingleAsync();
        Assert.Equal("coexist", vector["__koan_id"].AsString);
        var recordCollections = await (await fixture.Database(fixture.RecordDatabase)
                .ListCollectionNamesAsync())
            .ToListAsync();
        Assert.NotEmpty(recordCollections);
    }

    protected override async Task ProveV08SimilarityAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(1));
        await Vector<VectorConformancePartitionDoc>.Save("orthogonal", Point(0, 1));
        await Vector<VectorConformancePartitionDoc>.Save("opposite", Point(-1));
        var cosine = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["same", "orthogonal", "opposite"], cosine.Items.Select(item => item.Id));
        Assert.True(cosine.Items[0].Similarity > cosine.Items[1].Similarity);
        Assert.True(cosine.Items[1].Similarity > cosine.Items[2].Similarity);
        Assert.Equal(VectorMetric.Cosine, cosine.Execution.Metric);
        Assert.Equal(VectorSearchAccuracy.Exact, cosine.Execution.Accuracy);

        await Vector<MongoAtlasVectorEuclideanDoc>.Save("same", Point(0));
        await Vector<MongoAtlasVectorEuclideanDoc>.Save("five-away", Point(3, 4));
        var euclidean = await Vector<MongoAtlasVectorEuclideanDoc>.Search(Point(0), query => query.Top(2));
        Assert.Equal(["same", "five-away"], euclidean.Items.Select(item => item.Id));
        Assert.Equal(1d, euclidean.Items[0].Similarity, 10);
        Assert.Equal(1d / 6d, euclidean.Items[1].Similarity, 5);
        Assert.Equal(VectorMetric.Euclidean, euclidean.Execution.Metric);
        Assert.Equal(VectorSearchAccuracy.Exact, euclidean.Execution.Accuracy);

        await Vector<MongoAtlasVectorDotProductDoc>.Save("positive", Point(2));
        await Vector<MongoAtlasVectorDotProductDoc>.Save("zero", Point(0, 1));
        await Vector<MongoAtlasVectorDotProductDoc>.Save("negative", Point(-1));
        var dot = await Vector<MongoAtlasVectorDotProductDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["positive", "zero", "negative"], dot.Items.Select(item => item.Id));
        Assert.True(dot.Items[0].Similarity > dot.Items[1].Similarity);
        Assert.True(dot.Items[1].Similarity > dot.Items[2].Similarity);
        Assert.Equal(VectorMetric.DotProduct, dot.Execution.Metric);
        Assert.Equal(VectorSearchAccuracy.Exact, dot.Execution.Accuracy);

        Assert.All(cosine.Items.Concat(euclidean.Items).Concat(dot.Items), item =>
        {
            Assert.True(double.IsFinite(item.Similarity));
            Assert.InRange(item.Similarity, 0d, 1d);
        });
    }

    protected override async Task ProveV10ExecutionTruthAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("one", Point(1));
        var collection = Collection<VectorConformancePartitionDoc>();
        var index = await fixture.WaitForSearchIndex(collection, SearchIndex);
        Assert.Equal("search", index["type"].AsString);
        var vector = index["latestDefinition"]["mappings"]["fields"][EmbeddingField].AsBsonDocument;
        Assert.Equal(8, vector["numDimensions"].AsInt32);
        Assert.Equal("cosine", vector["similarity"].AsString);

        await fixture.EnableProfiling(true);
        VectorSearchResult<string> result;
        try
        {
            result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(1));
        }
        finally
        {
            await fixture.EnableProfiling(false);
        }

        Assert.Equal(VectorSearchAccuracy.Exact, result.Execution.Accuracy);
        Assert.Equal(VectorMetric.Cosine, result.Execution.Metric);
        Assert.Null(result.Execution.CandidatesConsidered);
        Assert.Null(result.Continuation);
        var command = Assert.IsType<BsonDocument>(await fixture.LastVectorSearchCommand(collection));
        var native = NativeVectorSearch(command);
        Assert.True(native["exact"].AsBoolean);
        Assert.Equal(EmbeddingField, native["path"].AsString);
        Assert.False(native.Contains("numCandidates"));
    }

    protected override async Task ProveV11SessionVisibilityAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("visible", Point(1), new { Revision = 1 });
        await Vector<VectorConformancePartitionDoc>.Save("visible", Point(0, 1), new { Revision = 2 });

        var current = Assert.IsType<VectorPoint<string>>(await Vector<VectorConformancePartitionDoc>.Get("visible"));
        Assert.Equal(Point(0, 1), current.Embedding.ToArray(), new FloatToleranceComparer(0.00001f));
        Assert.Equal(2L, Convert.ToInt64(Value(Assert.IsType<DataObject>(current.Metadata), "Revision")));
        var search = await Vector<VectorConformancePartitionDoc>.Search(Point(0, 1), query => query.Top(10));
        var visible = Assert.Single(search.Items, item => item.Id == "visible");
        Assert.Equal(2L, Convert.ToInt64(Value(Assert.IsType<DataObject>(visible.Metadata), "Revision")));

        Assert.True(await Vector<VectorConformancePartitionDoc>.Delete("visible"));
        Assert.Null(await Vector<VectorConformancePartitionDoc>.Get("visible"));
        Assert.DoesNotContain(
            (await Vector<VectorConformancePartitionDoc>.Search(Point(0, 1), query => query.Top(10))).Items,
            item => item.Id == "visible");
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

        await Vector<VectorConformancePartitionDoc>.Save("prefilter-near", Point(1), new { Gate = "excluded" });
        await Vector<VectorConformancePartitionDoc>.Save("prefilter-far", Point(0, 1), new { Gate = "included" });
        var collection = Collection<VectorConformancePartitionDoc>();
        await fixture.EnableProfiling(true);
        VectorSearchResult<string> prefiltered;
        try
        {
            prefiltered = await Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(1).Where(Filter.Eq("Gate", "included")));
        }
        finally
        {
            await fixture.EnableProfiling(false);
        }
        Assert.Equal("prefilter-far", Assert.Single(prefiltered.Items).Id);
        Assert.True(NativeVectorSearch(Assert.IsType<BsonDocument>(
            await fixture.LastVectorSearchCommand(collection))).Contains("filter"));

        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.StartsWith, "fin"))));
        Assert.True(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Filters));
    }

    protected override async Task ProveV20SourcePoliciesAsync()
    {
        await AssertReadOnlySourcePolicyAsync<MongoAtlasVectorReadOnlyDoc>();
        await AssertExternalSourcePolicyAsync<MongoAtlasVectorExternalDoc>();
    }

    protected override async Task ProveV21IsolationAsync()
    {
        await base.ProveV21IsolationAsync();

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

    protected override async Task ProveV23FailureLifecycleAsync()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Vector<VectorConformancePartitionDoc>.Save("canceled", Point(1), ct: canceled.Token));

        await Vector<VectorConformancePartitionDoc>.Save("durable", Point(1));
        var collection = Collection<VectorConformancePartitionDoc>();
        await RestartBackendAsync();
        _ = await fixture.WaitForSearchIndex(collection, SearchIndex);
        Assert.NotNull(await Vector<VectorConformancePartitionDoc>.Get("durable"));

        // Readable by id immediately; searchable once the restarted index has caught up with what was already
        // stored. Both are asserted — the point must survive, and it must come back through search.
        await MongoAtlasVectorTestFactory.WaitUntil(
            async () => (await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(10)))
                .Items.Any(item => item.Id == "durable"),
            "the restarted search index to return the point that outlived the restart");

        await AssertDisposedRepositoryThrowsAsync();
    }

    private static BsonDocument NativeVectorSearch(BsonDocument profile) =>
        profile["command"].AsBsonDocument["pipeline"].AsBsonArray[0].AsBsonDocument["$search"]
            .AsBsonDocument["vectorSearch"].AsBsonDocument;
}

[HostScoped]
public sealed class MongoAtlasVectorReadOnlyDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class MongoAtlasVectorExternalDoc : Koan.Data.Core.Model.Entity;

public sealed class MongoAtlasVectorWrongDimensionDoc :
    Koan.Data.Core.Model.Entity;

public sealed class MongoAtlasVectorWrongMetricDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class MongoAtlasVectorCoexistDoc : Koan.Data.Core.Model.Entity
{
    public string Title { get; set; } = string.Empty;
}

[HostScoped]
public sealed class MongoAtlasVectorEuclideanDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class MongoAtlasVectorDotProductDoc : Koan.Data.Core.Model.Entity;
