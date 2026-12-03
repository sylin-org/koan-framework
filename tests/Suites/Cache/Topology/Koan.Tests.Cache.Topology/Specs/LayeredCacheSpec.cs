using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Adapters.Memory;
using Koan.Cache.Options;
using Koan.Cache.Topology;
using Koan.Tests.Cache.Topology.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Tests.Cache.Topology.Specs;

/// <summary>
/// The layer owns what a record means (cache layers 3 and 5): it builds every record and instant on the host clock,
/// judges each read, slides, backfills and drops an unreadable record. The stores here keep bytes and never read a
/// clock, so each spec moves one controlled clock.
/// </summary>
public sealed class LayeredCacheSpec
{
    private static readonly CacheKey Key = new("Todo:_:abc-123");
    private static readonly CacheValue Value = CacheValue.FromJson("\"hello\"", typeof(string));
    private static readonly CacheReadOptions ReadOpts = CacheReadOptions.Default;
    private static readonly CacheWriteOptions WriteOpts = CacheWriteOptions.Default with
    {
        AbsoluteTtl = TimeSpan.FromMinutes(5)
    };

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero));

    internal static LayeredCache Build(TimeProvider clock, ICacheStore? local, ICacheStore? remote)
    {
        var stores = new[] { local, remote }.OfType<ICacheStore>();
        var topology = new CacheTopology(
            stores,
            Options.Create(new CacheOptions()),
            Options.Create(new MemoryCacheAdapterOptions()),
            NullLogger<CacheTopology>.Instance);
        return new LayeredCache(topology, TestNames.Names, clock, NullLogger<LayeredCache>.Instance);
    }

    private LayeredCache BuildLayered(ICacheStore? local, ICacheStore? remote) => Build(_clock, local, remote);

    [Fact]
    public async Task Read_L1Hit_returns_without_querying_L2()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        l1.Seed(Key, Value, WriteOpts, _clock.GetUtcNow());

        var result = await BuildLayered(l1, l2).Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
        l2.ReadCount.Should().Be(0);
    }

    [Fact]
    public async Task Read_L1Miss_L2Hit_backfills_L1()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        l2.Seed(Key, Value, WriteOpts, _clock.GetUtcNow());

        var result = await BuildLayered(l1, l2).Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
        l1.WriteCount.Should().Be(1, "L1 should be backfilled from L2");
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
    public async Task Write_writes_to_both_tiers_with_an_instant_on_the_host_clock()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);

        await BuildLayered(l1, l2).Write(Key, Value, WriteOpts, CacheTier.Layered, CancellationToken.None);

        l1.Contains(Key.Value).Should().BeTrue();
        l2.Contains(Key.Value).Should().BeTrue();
        l2.LastDeadline!.Value.At.Should().Be(_clock.GetUtcNow() + TimeSpan.FromMinutes(5));
        l2.LastDeadline.Value.After.Should().Be(TimeSpan.FromMinutes(5));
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
        l2.Seed(Key, Value, WriteOpts, _clock.GetUtcNow());

        var act = async () => await BuildLayered(local: null, remote: l2).EvictLocal(Key, CancellationToken.None);

        await act.Should().NotThrowAsync();
        l2.Contains(Key.Value).Should().BeTrue();
    }

    [Fact]
    public async Task Read_LocalOnly_topology_works()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        l1.Seed(Key, Value, WriteOpts, _clock.GetUtcNow());

        var result = await BuildLayered(local: l1, remote: null).Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
    }

    [Fact]
    public async Task Read_RemoteOnly_topology_works_no_backfill()
    {
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        l2.Seed(Key, Value, WriteOpts, _clock.GetUtcNow());

        var result = await BuildLayered(local: null, remote: l2).Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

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

        await BuildLayered(l1, l2).Write(Key, Value, WriteOpts, CacheTier.LocalOnly, CancellationToken.None);

        l1.Contains(Key.Value).Should().BeTrue();
        l2.Contains(Key.Value).Should().BeFalse();
    }

    [Fact]
    public async Task RemoteOnly_read_skips_a_populated_local_store()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        l1.Seed(Key, Value, WriteOpts, _clock.GetUtcNow());

        var result = await BuildLayered(l1, l2).Read(Key, ReadOpts, CacheTier.RemoteOnly, CancellationToken.None);

        result.Hit.Should().BeFalse();
        l1.ReadCount.Should().Be(0);
    }

    [Fact]
    public async Task Read_L1Miss_L2Hit_backfill_keeps_the_header_and_clamps_L1_to_the_remaining_freshness()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        l2.Seed(Key, Value, CacheWriteOptions.Default with
        {
            AbsoluteTtl = TimeSpan.FromSeconds(10),
            L1AbsoluteTtl = TimeSpan.FromSeconds(60),
            AllowStaleFor = TimeSpan.FromSeconds(30),
            Tags = new HashSet<string>(["t1", "t2"], StringComparer.Ordinal)
        }, _clock.GetUtcNow());
        _clock.Advance(TimeSpan.FromSeconds(4));

        var result = await BuildLayered(l1, l2).Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue();
        l1.WriteCount.Should().Be(1);
        var (content, removeAt) = l1.Opened(Key.Value)!.Value;
        content.Tags.Should().BeEquivalentTo(["t1", "t2"]);
        content.Plan.StaleFor.Should().Be(TimeSpan.FromSeconds(30));
        content.Plan.LocalTtl.Should().Be(TimeSpan.FromSeconds(6), "L1 never outlives the L2 freshness that is left");
        content.Plan.FreshUntil(removeAt).Should().Be(_clock.GetUtcNow() + TimeSpan.FromSeconds(6));
    }

    [Fact]
    public async Task Read_L1Miss_L2_stale_hit_is_served_but_never_backfilled()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var l2 = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        l2.Seed(Key, Value, WriteOpts with { AbsoluteTtl = TimeSpan.FromSeconds(5), AllowStaleFor = TimeSpan.FromMinutes(1) }, _clock.GetUtcNow());
        _clock.Advance(TimeSpan.FromSeconds(10));

        var result = await BuildLayered(l1, l2).Read(
            Key, ReadOpts with { AllowStaleFor = TimeSpan.FromMinutes(1) }, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeTrue("L2 stale value is still returned");
        l1.WriteCount.Should().Be(0, "a stale L2 entry must not be backfilled into L1");
    }

    [Fact]
    public async Task A_stale_read_is_bounded_by_both_the_writer_and_the_reader()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var layered = BuildLayered(l1, null);
        await layered.Write(Key, Value, WriteOpts with { AbsoluteTtl = TimeSpan.FromSeconds(5), AllowStaleFor = TimeSpan.FromSeconds(30) },
            CacheTier.Layered, CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(10));

        (await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None)).Hit
            .Should().BeFalse("a reader that allows no staleness never sees a stale entry");
        (await layered.Read(Key, ReadOpts with { AllowStaleFor = TimeSpan.FromSeconds(2) }, CacheTier.Layered, CancellationToken.None)).Hit
            .Should().BeFalse("5 s past freshness exceeds the reader's 2 s");
        (await layered.Read(Key, ReadOpts with { AllowStaleFor = TimeSpan.FromMinutes(5) }, CacheTier.Layered, CancellationToken.None)).Hit
            .Should().BeTrue("within the writer's 30 s and the reader's 5 min");

        _clock.Advance(TimeSpan.FromSeconds(30));
        (await layered.Read(Key, ReadOpts with { AllowStaleFor = TimeSpan.FromMinutes(5) }, CacheTier.Layered, CancellationToken.None)).Hit
            .Should().BeFalse("past the writer's stale window no reader sees it");
        l1.Contains(Key.Value).Should().BeFalse("a record past its instant is removed on read");
    }

    [Fact]
    public async Task A_sliding_entry_moves_on_each_fresh_read_and_never_past_its_absolute_bound()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var layered = BuildLayered(l1, null);
        var start = _clock.GetUtcNow();
        await layered.Write(Key, Value, WriteOpts with { AbsoluteTtl = TimeSpan.FromSeconds(25), SlidingTtl = TimeSpan.FromSeconds(10) },
            CacheTier.Layered, CancellationToken.None);

        for (var i = 0; i < 2; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(8));
            (await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None)).Hit.Should().BeTrue();
        }

        l1.Opened(Key.Value)!.Value.RemoveAt.Should().Be(start + TimeSpan.FromSeconds(25), "sliding is capped by the absolute bound");
        _clock.Advance(TimeSpan.FromSeconds(9));
        (await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None)).Hit.Should().BeFalse();
    }

    [Fact]
    public async Task Touch_moves_the_absolute_expiry_and_null_removes_it()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var layered = BuildLayered(l1, null);
        await layered.Write(Key, Value, WriteOpts with { AbsoluteTtl = TimeSpan.FromSeconds(5) }, CacheTier.Layered, CancellationToken.None);

        await layered.Touch(Key, TimeSpan.FromMinutes(1), CacheTier.Layered, CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(30));
        (await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None)).Hit.Should().BeTrue();

        await layered.Touch(Key, null, CacheTier.Layered, CancellationToken.None);
        _clock.Advance(TimeSpan.FromDays(1));
        (await layered.Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None)).Hit.Should().BeTrue("a null touch keeps it until removed");
        l1.Opened(Key.Value)!.Value.RemoveAt.Should().BeNull();
    }

    [Fact]
    public async Task An_unreadable_record_is_removed_and_served_as_a_miss()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        l1.SeedRaw(Key, [0x7B, 0x22, 0x6B], removeAt: null);

        var result = await BuildLayered(l1, null).Read(Key, ReadOpts, CacheTier.Layered, CancellationToken.None);

        result.Hit.Should().BeFalse();
        l1.Contains(Key.Value).Should().BeFalse();
    }

    [Fact]
    public async Task Tagged_lists_keys_from_the_store_index_and_drops_those_whose_record_lost_the_tag()
    {
        var l2 = new IndexedCacheStore("remote", CacheStorePlacement.Remote);
        var layered = BuildLayered(null, l2);
        var other = new CacheKey("Todo:_:other");
        await layered.Write(Key, Value, WriteOpts with { Tags = new HashSet<string>(["t1"]) }, CacheTier.Layered, CancellationToken.None);
        await layered.Write(other, Value, WriteOpts with { Tags = new HashSet<string>(["t1"]) }, CacheTier.Layered, CancellationToken.None);
        await layered.Write(other, Value, WriteOpts, CacheTier.Layered, CancellationToken.None);

        var tagged = new List<CacheKey>();
        await foreach (var (key, fresh) in layered.Tagged("t1", flush: false, CancellationToken.None))
        {
            fresh.Should().BeTrue();
            tagged.Add(key);
        }

        tagged.Should().Equal(Key);
        l2.Lists("t1", other.Value).Should().BeFalse("the overwritten record no longer carries the tag");
    }

    [Fact]
    public async Task Tagged_uses_an_index_in_the_process_for_a_store_without_one()
    {
        var l1 = new FakeCacheStore("memory", CacheStorePlacement.Local);
        var layered = BuildLayered(l1, null);
        await layered.Write(Key, Value, WriteOpts with { Tags = new HashSet<string>(["t1"]) }, CacheTier.Layered, CancellationToken.None);

        var tagged = new List<CacheKey>();
        await foreach (var (key, _) in layered.Tagged("t1", flush: false, CancellationToken.None)) tagged.Add(key);

        tagged.Should().Equal(Key);
    }
}
