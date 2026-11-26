using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Connector.InMemory;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Koan.Tenancy;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.InMemory.Tests;

/// <summary>
/// The Docker-free vector AODB conformance suite (ARCH-0103 §6) — InMemoryVector, the in-process vector
/// floor, is the canonical co-definition: a real <c>AddKoan()</c> host with tenancy + the discoverable
/// <see cref="VectorConformanceShardAxis"/> proves the decorator <b>declares</b> all three isolation tokens AND realizes
/// all three modes (Shared overlay, Container partition-fold, Database source-fold), with no container to start.
/// </summary>
public sealed class InMemoryVectorAodbConformanceSpec : VectorAodbConformanceSpecsBase
{
    protected override bool RejectsZeroVectorForCosine => false;
    protected override VectorSearchAccuracy ExpectedSearchAccuracy => VectorSearchAccuracy.Exact;
    protected override int? ExpectedCandidatesConsidered => 2;

    protected override async Task<(IntegrationHost? host, string? skip)> BootHostAsync()
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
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

        var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(s => s.AddKoan(koan =>
            {
                var shared = koan.Data.Source("VectorConformance");
                shared.Vector<VectorConformanceTenantDoc>(space => Space(space, "tenant"));
                shared.Vector<VectorConformancePartitionDoc>(space => Space(space, "partition"));
                koan.Data.Source("VectorReadOnly")
                    .Vector<InMemoryReadOnlyVectorDoc>(space => Space(space, "readonly"));
                koan.Data.Source(SourceA)
                    .Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));
                koan.Data.Source(SourceB)
                    .Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));
            }))
            .StartAsync()
            .ConfigureAwait(false);
        return (host, null);
    }

    protected override async Task ProveV06MetadataAsync()
    {
        await base.ProveV06MetadataAsync();
        var metadata = Assert.IsType<DataObject>((await Vector<VectorConformancePartitionDoc>.Get("meta"))!.Metadata);
        var returnedBytes = Assert.IsType<byte[]>(Value(metadata, "Blob"));
        returnedBytes[0] = 7;
        var reread = Assert.IsType<DataObject>((await Vector<VectorConformancePartitionDoc>.Get("meta"))!.Metadata);
        Assert.Equal(1, Assert.IsType<byte[]>(Value(reread, "Blob"))[0]);
    }

    protected override async Task ProveV13FilterAsync()
    {
        await Vector<VectorConformancePartitionDoc>.Save("near-excluded", Point(1), new { Group = "other" });
        await Vector<VectorConformancePartitionDoc>.Save("far-included", Point(0, 1), new { Group = "wanted" });
        var result = await Vector<VectorConformancePartitionDoc>.Search(Point(1), query => query
            .Top(1)
            .Where(Filter.Eq("Group", "wanted")));
        Assert.Equal("far-included", Assert.Single(result.Items).Id);
        Assert.Equal(1, result.Execution.CandidatesConsidered);
    }

    protected override Task ProveV20SourcePoliciesAsync()
        => AssertReadOnlySourcePolicyAsync<InMemoryReadOnlyVectorDoc>();

    protected override async Task AssertDisposedRepositoryThrowsAsync()
    {
        var factory = new InMemoryVectorAdapterFactory(Options.Create(new InMemoryVectorOptions()));
        var repository = factory.Create<VectorConformancePartitionDoc, string>(Host!.Services,
            new VectorSpacePlan("disposed", "disposed", 8, VectorMetric.Cosine, VectorVisibility.Session));
        factory.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            repository.Save(new VectorPoint<string>("x", Point(1), null), VectorScope.Unscoped));
    }

    protected override async Task ProveV24WarmPathAsync()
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

[HostScoped]
public sealed class InMemoryReadOnlyVectorDoc : Koan.Data.Core.Model.Entity { }
