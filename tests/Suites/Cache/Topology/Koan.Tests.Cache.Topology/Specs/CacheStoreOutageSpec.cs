using System.Buffers.Binary;
using System.Collections.Concurrent;
using Koan.Cache.Abstractions;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Topology;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Tests.Cache.Topology.Specs;

/// <summary>
/// The owner's decision (cache layer 12) through a real <c>AddKoan()</c> host: a store that goes away never fails a
/// cache call, the <c>cache</c> node shows it degraded with its reason while the host stays ready, a remove the store
/// missed is replayed before the store serves again, and past the bound the store's generation moves instead. The store
/// is the Remote tier, declares a node whose step reaches it, and maps its own failure.
/// </summary>
public sealed class CacheStoreOutageSpec
{
    private const string Application = "outage";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private static readonly DateTimeOffset Epoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_store_outage_fails_no_call_and_a_missed_remove_is_replayed_before_the_store_serves_again()
    {
        var clock = new FakeTimeProvider(Epoch);
        var store = new SwitchableStore();
        await using var host = await Start(store, clock);
        var client = host.Services.GetRequiredService<ICacheClient>();
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var cache = graph.Node(CacheNode.Id);
        var kept = Entry(client, "kept");
        var removed = Entry(client, "removed");
        await kept.Set("one", Ct);
        await removed.Set("two", Ct);

        store.Down = true;
        (await kept.Get(Ct)).Should().BeNull("a read on a store that is down is a miss");
        (await Entry(client, "written").GetOrAdd(_ => ValueTask.FromResult<string?>("three"), Ct))
            .Should().Be("three", "a fill returns the caller's value when the store drops the write");
        await Eventually(() => cache.Status.State == NodeState.Degraded);
        cache.Status.Reason.Should().Be(AdapterReason.Unreachable);
        cache.Status.Message.Should().Contain("switchable");
        graph.IsReady.Should().BeTrue("a degraded cache keeps the host ready");
        host.Services.GetRequiredService<IHealthAggregator>().GetSnapshot().Components
            .Single(sample => sample.Component == AdapterGraph.HealthComponentPrefix + CacheNode.Id)
            .Status.Should().Be(HealthStatus.Degraded);
        KoanFactJson.Serialize(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current)
            .Should().Contain("switchable");

        await removed.Remove(Ct);
        store.Holds("removed").Should().BeTrue("the store was down when the remove was asked for");

        store.Down = false;
        clock.Advance(Timeout);
        (await kept.Get(Ct)).Should().BeNull("the store is not read until its node has replayed what it missed");
        await Eventually(() => cache.Status.State == NodeState.Ready);
        store.Holds("removed").Should().BeFalse("the missed remove was replayed before the store served again");
        (await kept.Get(Ct)).Should().Be("one");
    }

    [Fact]
    public async Task Past_the_bound_the_store_generation_moves_and_every_earlier_record_reads_as_gone()
    {
        var clock = new FakeTimeProvider(Epoch);
        var store = new SwitchableStore();
        await using var host = await Start(store, clock);
        var client = host.Services.GetRequiredService<ICacheClient>();
        var cache = host.Services.GetRequiredService<AdapterGraph>().Node(CacheNode.Id);
        var moved = new List<(string Store, long Generation)>();
        host.Services.GetRequiredService<LayeredCache>().RemoteGenerationMoved += (name, generation) => moved.Add((name, generation));
        var old = Entry(client, "old");
        await old.Set("before", Ct);

        store.Down = true;
        for (var lost = 0; lost <= StoreTier.LossCapacity; lost++) await Entry(client, $"lost-{lost}").Remove(Ct);
        await Eventually(() => cache.Status.State == NodeState.Degraded);

        store.Down = false;
        clock.Advance(Timeout);
        (await old.Get(Ct)).Should().BeNull();
        await Eventually(() => cache.Status.State == NodeState.Ready);

        store.Generation.Should().Be(1);
        moved.Should().Equal([("switchable", 1L)], "the move is raised once, for coherence to broadcast to peers");
        (await old.Get(Ct)).Should().BeNull("a record written before the generation moved reads as gone");
        await old.Set("after", Ct);
        (await old.Get(Ct)).Should().Be("after");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ICacheEntryBuilder<string> Entry(ICacheClient client, string key)
        => client.CreateEntry<string>(new CacheKey(key)).WithTier(CacheTier.RemoteOnly).WithAbsoluteTtl(TimeSpan.FromMinutes(5));

    private static Task<IntegrationHost> Start(SwitchableStore store, FakeTimeProvider clock)
        => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Application:Code", Application)
            .WithSetting(CacheConstants.Configuration.RemoteProvider, store.Name)
            // Peer invalidation is not under test: with no node-broadcast provider it would leave the cache degraded.
            .WithSetting(CacheConstants.Configuration.CoherenceMode, "Disabled")
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<ICacheStore>(store);
                services.AddKoan();
            })
            .Start(Ct);

    // The node's state moves on a background run; wait for it on the wall clock, bounded.
    private static async Task Eventually(Func<bool> condition)
    {
        for (var waited = 0; waited < 200 && !condition(); waited++) await Task.Delay(25, Ct);
        condition().Should().BeTrue();
    }

    private sealed class StoreDownException() : Exception("The switchable store is down.");

    private sealed class SwitchableStore : ICacheStore
    {
        private readonly ConcurrentDictionary<string, CacheRecord> _records = new(StringComparer.Ordinal);

        public volatile bool Down;

        public string Name => "switchable";

        public CacheStorePlacement Placement => CacheStorePlacement.Remote;

        public FailureMap Failures { get; } = new FailureMap().For<StoreDownException>(AdapterFailureKind.Unreachable);

        public long Generation => _records.TryGetValue($"{Application}/g", out var record)
            ? BinaryPrimitives.ReadInt64LittleEndian(record.Bytes.Span)
            : 0;

        public NodeDeclaration Declare(string id) => new(id, "cache")
        {
            Profile = new AdapterProfile { Timeout = Timeout },
            Steps = [new Reach(this)]
        };

        public bool Holds(string key) => _records.Keys.Any(name => name.EndsWith("/k/" + key, StringComparison.Ordinal));

        public ValueTask<CacheRecord?> Read(CacheKeyName key, CancellationToken ct)
        {
            Check();
            return ValueTask.FromResult(_records.TryGetValue(key.Value, out var record) ? record : (CacheRecord?)null);
        }

        public ValueTask Write(CacheKeyName key, ReadOnlyMemory<byte> record, CacheDeadline? removeAt, CancellationToken ct)
        {
            Check();
            _records[key.Value] = new CacheRecord(record.ToArray(), removeAt?.At);
            return ValueTask.CompletedTask;
        }

        public ValueTask Expire(CacheKeyName key, CacheDeadline? removeAt, CancellationToken ct)
        {
            Check();
            if (_records.TryGetValue(key.Value, out var record)) _records[key.Value] = record with { RemoveAt = removeAt?.At };
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> Remove(CacheKeyName key, CancellationToken ct)
        {
            Check();
            return ValueTask.FromResult(_records.TryRemove(key.Value, out _));
        }

        private void Check()
        {
            if (Down) throw new StoreDownException();
        }
    }

    private sealed class Reach(SwitchableStore store) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;

        public int Order => 0;

        public string Id => "switchable.reach";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct) => ValueTask.FromResult(store.Down
            ? StepVerdict.CouldNot(AdapterReason.Unreachable, "The switchable store is down.", "Bring the switchable store back.")
            : StepVerdict.Fine);
    }
}
