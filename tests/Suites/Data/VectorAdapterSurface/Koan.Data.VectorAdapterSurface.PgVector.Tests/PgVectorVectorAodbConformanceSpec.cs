using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Connector.PgVector;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Koan.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.PgVector.Tests;

/// <summary>Live conformance suite for the PgVector network reference adapter.</summary>
public sealed class PgVectorVectorAodbConformanceSpec(PgVectorTestFactory fixture)
    : VectorAodbConformanceSpecsBase
{
    protected override bool? ExpectedBulkCapabilities => true;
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
            ["Koan:Data:PgVector:DisableAutoDetection"] = "true",
            ["Koan:Data:Postgres:ConnectionString"] = fixture.ConnectionString,
            ["Koan:Data:Sources:Default:Adapter"] = "postgres",
            ["Koan:Data:Sources:Default:ConnectionString"] = fixture.ConnectionString,
            ["Koan:Data:Sources:VectorConformance:Adapter"] = "pgvector",
            ["Koan:Data:Sources:VectorConformance:ConnectionString"] = "auto",
            [$"Koan:Data:Sources:{SourceA}:Adapter"] = "postgres",
            [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = fixture.ConnectionString,
            [$"Koan:Data:Sources:{SourceB}:Adapter"] = "postgres",
            [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = fixture.ConnectionString,
            ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "pgvector",
            ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = "auto",
            ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
            ["Koan:Data:Sources:VectorExternal:Adapter"] = "pgvector",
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
                shared.Vector<PgVectorEuclideanDoc>(space => Space(space, "euclidean", VectorMetric.Euclidean));
                shared.Vector<PgVectorDotProductDoc>(space => Space(space, "dot", VectorMetric.DotProduct));
                koan.Data.Source("Default").Vector<PgVectorCoexistDoc>(space => Space(space, "coexist"));
                koan.Data.Source("VectorReadOnly").Vector<PgVectorReadOnlyDoc>(space => Space(space, "readonly"));
                koan.Data.Source("VectorExternal").Vector<PgVectorExternalDoc>(space => Space(space, "external"));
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

        var factory = Host!.Services.GetRequiredService<PgVectorVectorAdapterFactory>();
        var plan = new VectorSpacePlan("Default", "wrong", 8, VectorMetric.Cosine, VectorVisibility.Session);
        var table = StorageNameGenerator.Generate(
            typeof(PgVectorWrongShapeDoc),
            partition: null,
            factory.GetNamingCapability(Host.Services));
        await fixture.CreateWrongShapeTable(table, dimensions: 4);
        var repository = factory.Create<PgVectorWrongShapeDoc, string>(Host.Services, plan);
        var shape = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.VectorEnsureCreated());
        Assert.Contains("dimension is 4", shape.Message, StringComparison.Ordinal);
    }

    protected override async Task ProveV03UpsertAsync()
    {
        await base.ProveV03UpsertAsync();

        await new PgVectorCoexistDoc { Id = "coexist", Title = "record payload" }.Save();
        await Vector<PgVectorCoexistDoc>.Save("coexist", Point(1), new { Title = "vector payload" });
        Assert.Equal("record payload", (await PgVectorCoexistDoc.Get("coexist"))?.Title);
        Assert.Equal(
            "vector payload",
            Value(Assert.IsType<DataObject>((await Vector<PgVectorCoexistDoc>.Get("coexist"))?.Metadata), "Title"));
    }

    protected override async Task ProveV08SimilarityAsync()
    {
        await base.ProveV08SimilarityAsync();

        await Vector<PgVectorEuclideanDoc>.Save("same", Point(0));
        await Vector<PgVectorEuclideanDoc>.Save("five-away", Point(3, 4));
        var euclidean = await Vector<PgVectorEuclideanDoc>.Search(Point(0), query => query.Top(2));
        Assert.Equal(["same", "five-away"], euclidean.Items.Select(item => item.Id));
        Assert.Equal(1d, euclidean.Items[0].Similarity, 10);
        Assert.Equal(1d / 6d, euclidean.Items[1].Similarity, 5);
        Assert.Equal(VectorMetric.Euclidean, euclidean.Execution.Metric);

        await Vector<PgVectorDotProductDoc>.Save("positive", Point(2));
        await Vector<PgVectorDotProductDoc>.Save("zero", Point(0, 1));
        await Vector<PgVectorDotProductDoc>.Save("negative", Point(-1));
        var dot = await Vector<PgVectorDotProductDoc>.Search(Point(1), query => query.Top(3));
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

    protected override async Task ProveV10ExecutionTruthAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("one", Point(1));
        var factory = Host!.Services.GetRequiredService<PgVectorVectorAdapterFactory>();
        var table = StorageNameGenerator.Resolve(
            factory.Provider,
            typeof(VectorConformancePartitionDoc),
            partition: null,
            source: "VectorConformance",
            () => factory.GetNamingCapability(Host.Services),
            Host.Services);
        await fixture.CreateCosineHnswIndex(table);
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(1));
        Assert.Equal(VectorSearchAccuracy.Exact, result.Execution.Accuracy);
        Assert.Equal(VectorMetric.Cosine, result.Execution.Metric);
        Assert.Null(result.Execution.CandidatesConsidered);
        Assert.Null(result.Continuation);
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
        var prefiltered = await Vector<VectorConformancePartitionDoc>.Search(
            Point(1), query => query.Top(1).Where(Filter.Eq("Gate", "included")));
        Assert.Equal("prefilter-far", Assert.Single(prefiltered.Items).Id);

        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.StartsWith, "fin"))));
        Assert.True(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Filters));
    }

    protected override async Task ProveV20LifecyclePolicyAsync()
    {
        await fixture.DropVectorExtension();
        Assert.False(await fixture.HasVectorExtension());
        await Task.WhenAll(
            Vector<VectorConformancePartitionDoc>.EnsureCreated(),
            Vector<PgVectorEuclideanDoc>.EnsureCreated());
        Assert.True(await fixture.HasVectorExtension());
        await base.ProveV20LifecyclePolicyAsync();
    }

    protected override async Task ProveV20SourcePoliciesAsync()
    {
        await AssertReadOnlySourcePolicyAsync<PgVectorReadOnlyDoc>();
        await AssertExternalSourcePolicyAsync<PgVectorExternalDoc>();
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
}

[HostScoped]
public sealed class PgVectorReadOnlyDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class PgVectorExternalDoc : Koan.Data.Core.Model.Entity;

public sealed class PgVectorWrongShapeDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class PgVectorCoexistDoc : Koan.Data.Core.Model.Entity
{
    public string Title { get; set; } = string.Empty;
}

[HostScoped]
public sealed class PgVectorEuclideanDoc : Koan.Data.Core.Model.Entity;
[HostScoped]
public sealed class PgVectorDotProductDoc : Koan.Data.Core.Model.Entity;
