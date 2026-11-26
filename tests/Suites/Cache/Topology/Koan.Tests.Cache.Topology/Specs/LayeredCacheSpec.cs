using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Topology;
using Koan.Cache.Options;
using Koan.Tests.Cache.Topology.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.Tests.Cache.Topology.Specs;

public sealed class LayeredCacheSpec
{
    private static readonly CacheKey Key = new("Todo:_:abc-123");
    private static readonly CacheValue Value = CacheValue.FromJson("\"hello\"", typeof(string));
    private static readonly CacheReadOptions ReadOpts = CacheReadOptions.Default;
    private static readonly CacheWriteOptions WriteOpts = CacheWriteOptions.Default with
    {
        AbsoluteTtl = TimeSpan.FromMinutes(5)
    };

    private static LayeredCache BuildLayered(FakeCacheStore? local, FakeCacheStore? remote)
    {
        var stores = new ICacheStore?[] { local, remote };
        var topology = new global::Koan.Cache.Topology.CacheTopology(
            stores.OfType<ICacheStore>(),
            Options.Create(new CacheOptions()),
            NullLogger<global::Koan.Cache.Topology.CacheTopology>.Instance);
        return new LayeredCache(topology, NullLogger<LayeredCache>.Instance);
    }

    [Fact]
    public async Task Read_L1Hit_returns_without_querying_L2()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        await l1.Set(Key, Value, WriteOpts, CancellationToken.None);

        var layered = BuildLayered(l1, l2);
        var result = await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
        l2.FetchCount.Should().Be(0);
    }

    [Fact]
    public async Task Read_L1Miss_L2Hit_backfills_L1()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        await l2.Set(Key, Value, WriteOpts, CancellationToken.None);
        l2.SetCount = 0;  // reset after seed

        var layered = BuildLayered(l1, l2);
        var result = await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
        l1.SetCount.Should().Be(1, "L1 should be backfilled from L2");
    }

    [Fact]
    public async Task Read_both_miss_returns_miss()
    {
        var layered = BuildLayered(
            new FakeCacheStore("memory", CacheStorePlacement.Local),
            new FakeCacheStore("remote", CacheStorePlacement.Remote));

        var result = await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeFalse();
    }

    [Fact]
    public async Task Write_writes_to_both_tiers()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        var layered = BuildLayered(l1, l2);

        await layered.Write(Key, Value, WriteOpts, CacheTier.Layered, CancellationToken.None);

        l1.Contains(Key.Value).Should().BeTrue();
        l2.Contains(Key.Value).Should().BeTrue();
    }

    [Fact]
    public async Task Evict_removes_from_both_tiers()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        var layered = BuildLayered(l1, l2);

        await layered.Write(Key, Value, WriteOpts, CacheTier.Layered, CancellationToken.None);
        await layered.Evict(Key, CancellationToken.None);

        l1.Contains(Key.Value).Should().BeFalse();
        l2.Contains(Key.Value).Should().BeFalse();
    }

    [Fact]
    public async Task EvictLocal_touches_L1_only_never_L2()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        var layered = BuildLayered(l1, l2);

        await layered.Write(Key, Value, WriteOpts, CacheTier.Layered, CancellationToken.None);

        await layered.EvictLocal(Key, CancellationToken.None);

        l1.Contains(Key.Value).Should().BeFalse("L1 must be evicted on receipt of a remote invalidation");
        l2.Contains(Key.Value).Should().BeTrue(
            "L2 is shared and was already evicted by the originating writer — receiver must NOT touch L2");
    }

    [Fact]
    public async Task EvictLocal_with_no_L1_is_noop()
    {
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        await l2.Set(Key, Value, WriteOpts, CancellationToken.None);

        var layered = BuildLayered(local: null, remote: l2);
        var act = async () => await layered.EvictLocal(Key, CancellationToken.None);

        await act.Should().NotThrowAsync();
        l2.Contains(Key.Value).Should().BeTrue();
    }

    [Fact]
    public async Task Read_LocalOnly_topology_works()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        await l1.Set(Key, Value, WriteOpts, CancellationToken.None);

        var layered = BuildLayered(local: l1, remote: null);
        var result = await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
    }

    [Fact]
    public async Task Read_RemoteOnly_topology_works_no_backfill()
    {
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        await l2.Set(Key, Value, WriteOpts, CancellationToken.None);

        var layered = BuildLayered(local: null, remote: l2);
        var result = await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
    }

    [Fact]
    public async Task Empty_topology_fails_with_a_correction()
    {
        var layered = BuildLayered(local: null, remote: null);
        var read = async () => await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        await read.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Reference a Cache store provider*");
    }

    [Fact]
    public async Task LocalOnly_write_skips_the_remote_store()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        var layered = BuildLayered(l1, l2);

        await layered.Write(Key, Value, WriteOpts, CacheTier.LocalOnly, CancellationToken.None);

        l1.Contains(Key.Value).Should().BeTrue();
        l2.Contains(Key.Value).Should().BeFalse();
    }

    [Fact]
    public async Task RemoteOnly_read_skips_a_populated_local_store()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        await l1.Set(Key, Value, WriteOpts, CancellationToken.None);
        var layered = BuildLayered(l1, l2);

        var result = await layered.Read(Key, ReadOpts, CacheTier.RemoteOnly, CancellationToken.None);

        result.Hit.Should().BeFalse();
        l1.FetchCount.Should().Be(0);
    }

    [Fact]
    public async Task Read_L1Miss_L2Hit_backfill_preserves_metadata_and_clamps_L1_ttl()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        var now = DateTimeOffset.UtcNow;
        var l2Opts = new CacheEntryOptions
        {
            AbsoluteTtl = TimeSpan.FromMinutes(5),
            L1AbsoluteTtl = TimeSpan.FromSeconds(60),
            SlidingTtl = TimeSpan.FromSeconds(15),
            AllowStaleFor = TimeSpan.FromSeconds(30),
            Tags = new HashSet<string>(["t1", "t2"], StringComparer.OrdinalIgnoreCase),
            Region = "eu-west",
            ScopeId = "tenant-a"
        };
        l2.SeedEntry(Key, Value, l2Opts, absoluteExpiration: now.AddSeconds(10), staleUntil: now.AddSeconds(40));

        var layered = BuildLayered(l1, l2);
        var result = await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
        l1.SetCount.Should().Be(1);
        l1.LastWriteOptions.Should().NotBeNull();
        l1.LastWriteOptions!.ForceCoherenceBroadcast.Should().BeFalse();
        l1.LastWriteOptions.AbsoluteTtl.Should().NotBeNull();
        l1.LastWriteOptions.AbsoluteTtl!.Value.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(10));
        l1.LastWriteOptions.L1AbsoluteTtl.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(10));
        l1.LastWriteOptions.Tags.Should().BeEquivalentTo(["t1", "t2"]);
        l1.LastWriteOptions.SlidingTtl.Should().Be(TimeSpan.FromSeconds(15));
        l1.LastWriteOptions.AllowStaleFor.Should().Be(TimeSpan.FromSeconds(30));
        l1.LastWriteOptions.Region.Should().Be("eu-west");
        l1.LastWriteOptions.ScopeId.Should().Be("tenant-a");
    }

    [Fact]
    public async Task Read_L1Miss_L2Hit_backfill_omits_tags_when_L1_lacks_tag_capability()
    {
        var l1 = new FakeCacheStore("memory-no-tags", CacheStorePlacement.Local, supportsTags: false);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        await l2.Set(Key, Value, WriteOpts with { Tags = new HashSet<string>(["t1"]) }, CancellationToken.None);

        var layered = BuildLayered(l1, l2);
        var result = await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
        l1.SetCount.Should().Be(1);
        l1.LastWriteOptions!.Tags.Should().BeEmpty();
    }

    [Fact]
    public async Task Read_L1Miss_L2Hit_skips_L1_backfill_when_absolute_expiration_elapsed()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        var now = DateTimeOffset.UtcNow;
        l2.SeedEntry(
            Key,
            Value,
            new CacheEntryOptions { AllowStaleFor = TimeSpan.FromMinutes(1) },
            absoluteExpiration: now.AddSeconds(-5),
            staleUntil: now.AddMinutes(1));

        var layered = BuildLayered(l1, l2);
        var result = await layered.Read(
            Key,
            ReadOpts with { AllowStaleFor = TimeSpan.FromMinutes(1) },
            CacheTier.Layered,
            CancellationToken.None);

        result.Hit.Should().BeTrue("L2 stale value is still returned");
        l1.SetCount.Should().Be(0, "elapsed L2 entry must not be backfilled into L1");
    }

}
