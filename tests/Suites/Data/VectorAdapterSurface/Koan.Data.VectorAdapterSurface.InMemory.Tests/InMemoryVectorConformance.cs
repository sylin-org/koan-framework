using System.Diagnostics;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Connector.InMemory;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.InMemory.Tests;

/// <summary>
/// The Docker-free vector conformance suite for InMemoryVector.
/// </summary>
public sealed class InMemoryVectorConformance(InMemoryVectorTestFactory factory, ITestOutputHelper output)
    : VectorConformance<InMemoryVectorTestFactory>(factory, output)
{
    protected override VectorSearchAccuracy ExpectedSearchAccuracy => VectorSearchAccuracy.Exact;
    protected override int? ExpectedCandidatesConsidered => 2;
    protected override bool HasReadOnlySource => true;

    protected override IReadOnlyDictionary<string, string?> SettingsForBoot() => new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Koan:Environment"] = "Test",
        ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
        ["Koan:Tenancy:Posture"] = "Closed",
        [$"Koan:Data:Sources:{SourceA}:Adapter"] = "inmemory",
        [$"Koan:Data:Sources:{SourceA}:ConnectionString"] = "auto",
        [$"Koan:Data:Sources:{SourceB}:Adapter"] = "inmemory",
        [$"Koan:Data:Sources:{SourceB}:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "inmemory",
        ["Koan:Data:Sources:VectorReadOnly:ConnectionString"] = "auto",
        ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
    };

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(SettingsForBoot());

    protected override async Task ProveV06Metadata()
    {
        await base.ProveV06Metadata();
        var metadata = Assert.IsType<DataObject>((await Vector<VectorConformancePartitionDoc>.Get("meta"))!.Metadata);
        var returnedBytes = Assert.IsType<byte[]>(Value(metadata, "Blob"));
        returnedBytes[0] = 7;
        var reread = Assert.IsType<DataObject>((await Vector<VectorConformancePartitionDoc>.Get("meta"))!.Metadata);
        Assert.Equal(1, Assert.IsType<byte[]>(Value(reread, "Blob"))[0]);
    }

    protected override async Task ProveV13Filter()
    {
        await Vector<VectorConformancePartitionDoc>.Save("near-excluded", Point(1), new { Group = "other" });
        await Vector<VectorConformancePartitionDoc>.Save("far-included", Point(0, 1), new { Group = "wanted" });
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query
            .Top(1)
            .Where(Filter.Eq("Group", "wanted")));
        Assert.Equal("far-included", Assert.Single(result.Items).Id);
        Assert.Equal(1, result.Execution.CandidatesConsidered);
    }

    protected override Task ProveV20SourcePolicies()
        => AssertReadOnlySourcePolicy<VectorConformanceReadOnlyDoc>();

    protected override async Task AssertDisposedRepositoryThrows()
    {
        var factory = new InMemoryVectorAdapterFactory(Options.Create(new InMemoryVectorOptions()));
        var plan = new VectorSpacePlan("disposed", "disposed", 8, VectorMetric.Cosine, VectorVisibility.Session);
        var store = factory.CreateStore<VectorConformancePartitionDoc, string>(Host!.Services, null!, plan);
        var container = StorageNameGenerator.Compose(
            typeof(VectorConformancePartitionDoc),
            null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            "disposed",
            Host.Services);
        var space = new VectorSpace(container, plan, string.Empty);
        factory.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            store.Write(new VectorWriteBatch([new VectorWriteItem(new StorageId("x", "x"), Point(1), null)]), space, default));
    }

    protected override async Task ProveV24WarmPath()
    {
        await Vector<VectorConformancePartitionDoc>.Save("warm", Point(1), new { Group = "warm" });
        _ = await Vector<VectorConformancePartitionDoc>.Get("warm");
        _ = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query.Top(1));

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        for (var index = 0; index < 64; index++)
        {
            await Vector<VectorConformancePartitionDoc>.Save($"warm-{index}", Point(1), new { Group = "warm" });
            _ = await Vector<VectorConformancePartitionDoc>.Get("warm");
            _ = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query
                .Top(4)
                .Where(Filter.Eq("Group", "warm")));
        }
        timer.Stop();
        var delta = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.True(delta < 64 * 1024 * 1024, $"64 warm save/get/filter-search cycles allocated {delta:N0} bytes.");
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(5), $"64 warm cycles took {timer.Elapsed}.");
    }
}
