using Koan.Core;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Capabilities;
using Koan.Data.Vector.Connector.Chroma;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Koan.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.Chroma.Tests;

/// <summary>Live conformance suite for the Chroma network adapter (chromadb/chroma:1.5.9, REST v2).
/// Declined cells follow the Qdrant precedent: Chroma has no lexical index Koan can claim portable
/// hybrid semantics over (V-14), no multi-vector-per-entity (V-15), no stable continuation snapshot
/// (V-16), no atomic multi-point batch (V-18, upsert is per-point atomic only), and no streaming
/// export (V-19); Eventual visibility is not simulated (V-12).</summary>
public sealed class ChromaVectorAodbConformanceSpec(ChromaTestFactory fixture)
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
            ["Koan:Data:Chroma:Endpoint"] = fixture.Endpoint,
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
        var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services => services.AddKoan(koan =>
            {
                var shared = koan.Data.Source("VectorConformance");
                shared.Vector<VectorConformanceTenantDoc>(space => Space(space, "tenant"));
                shared.Vector<VectorConformancePartitionDoc>(space => Space(space, "partition"));
                shared.Vector<ChromaEuclideanDoc>(space => Space(space, "euclidean", VectorMetric.Euclidean));
                shared.Vector<ChromaDotProductDoc>(space => Space(space, "dot", VectorMetric.DotProduct));
                koan.Data.Source("VectorReadOnly").Vector<ChromaReadOnlyDoc>(space => Space(space, "readonly"));
                koan.Data.Source("VectorExternal").Vector<ChromaExternalDoc>(space => Space(space, "external"));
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

        // Chroma pins a collection's dimension from its first write; a pre-provisioned 4-dimensional
        // collection must be refused, not silently reused, when the plan declares 8.
        await fixture.PutWrongShapeCollection("ChromaWrongShapeDoc", 4);
        var factory = Host!.Services.GetRequiredService<ChromaVectorAdapterFactory>();
        var repository = factory.Create<ChromaWrongShapeDoc, string>(Host.Services,
            new VectorSpacePlan("Default", "wrong", 8, VectorMetric.Cosine, VectorVisibility.Session));
        var shape = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.VectorEnsureCreated());
        Assert.Contains("dimension is 4", shape.Message, StringComparison.Ordinal);
    }

    protected override async Task ProveV08SimilarityAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("same", Point(1));
        await Vector<VectorConformancePartitionDoc>.Save("orthogonal", Point(0, 1));
        await Vector<VectorConformancePartitionDoc>.Save("opposite", Point(-1));
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["same", "orthogonal", "opposite"], result.Items.Select(item => item.Id));
        // Chroma cosine distance is 1 - similarity: 0 / 1 / 2 for these unit vectors.
        Assert.Equal(1d, result.Items[0].Similarity, 10);
        Assert.Equal(0.5d, result.Items[1].Similarity, 10);
        Assert.True(result.Items[1].Similarity > result.Items[2].Similarity);

        await Vector<ChromaEuclideanDoc>.Save("same", Point(0));
        await Vector<ChromaEuclideanDoc>.Save("five-away", Point(3, 4));
        var euclidean = await Vector<ChromaEuclideanDoc>.Search(Point(0), query => query.Top(2));
        Assert.Equal(["same", "five-away"], euclidean.Items.Select(item => item.Id));
        Assert.Equal(1d, euclidean.Items[0].Similarity, 10);
        // Chroma's l2 space returns SQUARED euclidean distance: 3-4-5 away is distance 25.
        Assert.Equal(1d / 26d, euclidean.Items[1].Similarity, 5);
        Assert.Equal(VectorMetric.Euclidean, euclidean.Execution.Metric);

        await Vector<ChromaDotProductDoc>.Save("positive", Point(2));
        await Vector<ChromaDotProductDoc>.Save("zero", Point(0, 1));
        await Vector<ChromaDotProductDoc>.Save("negative", Point(-1));
        var dot = await Vector<ChromaDotProductDoc>.Search(Point(1), query => query.Top(3));
        Assert.Equal(["positive", "zero", "negative"], dot.Items.Select(item => item.Id));
        // Chroma ip distance is 1 - inner product; the logistic normalization is monotonic in it.
        Assert.Equal(0.5d, dot.Items[1].Similarity, 10);
        Assert.True(dot.Items[0].Similarity > dot.Items[1].Similarity);
        Assert.True(dot.Items[1].Similarity > dot.Items[2].Similarity);
        Assert.Equal(VectorMetric.DotProduct, dot.Execution.Metric);
    }

    protected override async Task ProveV13FilterAsync()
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
            Filter.Any(Filter.Eq("Category", "finance"), Leaf("Priority", FilterOperator.Lte, 1L))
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

        // Everything Chroma's where-language cannot express rejects correctively before provider I/O.
        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.StartsWith, "fin"))));
        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Filter.Negate(Filter.Eq("Category", "legal")))));
        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.Exists, true))));
        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Leaf("Priority", FilterOperator.Gt, "a"))));
        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Leaf("Detail.Count", FilterOperator.Eq, 2))));
        await Assert.ThrowsAsync<VectorFilterUnsupportedException>(() =>
            Vector<VectorConformancePartitionDoc>.Search(
                Point(1), query => query.Top(10).Where(Leaf("Category", FilterOperator.Eq, null))));
        Assert.True(Vector<VectorConformancePartitionDoc>.GetCapabilities().Has(VectorCaps.Filters));
    }

    protected override async Task ProveV20SourcePoliciesAsync()
    {
        await AssertReadOnlySourcePolicyAsync<ChromaReadOnlyDoc>();
        await AssertExternalSourcePolicyAsync<ChromaExternalDoc>();
    }
}

[HostScoped]
public sealed class ChromaReadOnlyDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class ChromaExternalDoc : Koan.Data.Core.Model.Entity;

public sealed class ChromaWrongShapeDoc : Koan.Data.Core.Model.Entity;
[HostScoped]
public sealed class ChromaEuclideanDoc : Koan.Data.Core.Model.Entity;
[HostScoped]
public sealed class ChromaDotProductDoc : Koan.Data.Core.Model.Entity;
