using Koan.Cache.Abstractions;
using Koan.Cache.Abstractions.Coherence;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Coherence;
using Koan.Cache.Records;
using Koan.Cache.Topology;
using Koan.Communication.Adapters;
using Koan.Core;
using Koan.Core.Context;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Testing.Integration;
using Koan.Tests.Cache.Topology.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Cache.Topology.Specs;

/// <summary>
/// Coherence as a dependency of the <c>cache</c> node (cache layer 7), through a real <c>AddKoan()</c> host with a
/// distributed tier: under <c>Required</c> the node needs the communication node that carries peer invalidations,
/// under <c>AutoDetect</c> it would like it, under <c>Disabled</c> it needs nothing. With only the in-process
/// broadcaster, <c>Required</c> leaves the node unavailable with the correction (the host still starts, and the first
/// cache call throws it) and <c>AutoDetect</c> leaves it degraded, each L1 bounded by its TTL.
/// </summary>
public sealed class CoherenceDependencySpec
{
    public enum Carrier
    {
        None,
        Up,
        Down
    }

    [Theory]
    [InlineData(CoherenceMode.Required, Carrier.None, NodeState.Unavailable)]
    [InlineData(CoherenceMode.Required, Carrier.Up, NodeState.Ready)]
    [InlineData(CoherenceMode.Required, Carrier.Down, NodeState.Unavailable)]
    [InlineData(CoherenceMode.AutoDetect, Carrier.None, NodeState.Degraded)]
    [InlineData(CoherenceMode.AutoDetect, Carrier.Up, NodeState.Ready)]
    [InlineData(CoherenceMode.AutoDetect, Carrier.Down, NodeState.Degraded)]
    [InlineData(CoherenceMode.Disabled, Carrier.None, NodeState.Ready)]
    [InlineData(CoherenceMode.Disabled, Carrier.Down, NodeState.Ready)]
    public async Task The_cache_node_stands_on_the_carrier_its_coherence_mode_asks_for(
        CoherenceMode mode, Carrier carrier, NodeState expected)
    {
        await using var host = await Start(mode, carrier);
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var cache = graph.Node(CacheNode.Id);

        // The graph is ready once every required node has opened, which on a loaded machine is later than the cache node.
        await Eventually(() => cache.Status.State == expected && Settled(graph, carrier)
            && (carrier != Carrier.None || graph.IsReady == (expected != NodeState.Unavailable)));

        cache.Status.State.Should().Be(expected);
        cache.Status.Serves.Should().Be(expected != NodeState.Unavailable, "a degraded cache node still serves");
        if (carrier == Carrier.None) graph.IsReady.Should().Be(expected != NodeState.Unavailable, "the cache node is required");
        if (expected == NodeState.Ready) return;
        cache.Status.Reason.Should().Be(AdapterReason.MissingDependency);
        if (carrier == Carrier.None)
        {
            cache.Status.Correction.Should().Contain("Koan.Communication.Connector.Redis");
            if (mode == CoherenceMode.AutoDetect) cache.Status.Message.Should().Contain("bounded by its TTL");
        }
        else
        {
            cache.Status.Message.Should().Contain("communication:mesh");
        }
    }

    [Fact]
    public async Task Required_coherence_with_nothing_to_carry_it_starts_the_host_and_the_first_cache_call_throws_the_correction()
    {
        await using var host = await Start(CoherenceMode.Required, Carrier.None);
        var cache = host.Services.GetRequiredService<AdapterGraph>().Node(CacheNode.Id);
        await Eventually(() => cache.Status.State == NodeState.Unavailable);

        var entry = host.Services.GetRequiredService<ICacheClient>().CreateEntry<string>(new CacheKey("coherence"));
        var call = async () => await entry.Get(Ct);
        (await call.Should().ThrowAsync<Exception>()).Which.Message.Should().Contain("Required");
    }

    [Fact]
    public async Task A_peer_moving_the_distributed_store_generation_makes_every_earlier_record_read_as_gone_here()
    {
        var store = new FakeCacheStore("remote", CacheStorePlacement.Remote);
        await using var host = await Start(CoherenceMode.AutoDetect, Carrier.Up, store);
        var cache = host.Services.GetRequiredService<AdapterGraph>().Node(CacheNode.Id);
        await Eventually(() => cache.Status.State == NodeState.Ready);
        var entry = host.Services.GetRequiredService<ICacheClient>().CreateEntry<string>(new CacheKey("generation"))
            .WithTier(CacheTier.RemoteOnly).WithAbsoluteTtl(TimeSpan.FromMinutes(5));
        await entry.Set("before", Ct);
        (await entry.Get(Ct)).Should().Be("before");

        // The peer moved the store: it wrote the generation record before it broadcast.
        await StoreGeneration(host, store, 1);
        await host.Services.GetRequiredService<CoherenceCoordinator>()
            .Handle(new CacheGenerationSignal("remote", 1, Guid.NewGuid()), Ct);

        (await entry.Get(Ct)).Should().BeNull("a record written below the peer's generation reads as gone");
        await entry.Set("after", Ct);
        (await entry.Get(Ct)).Should().Be("after");
    }

    [Fact]
    public async Task A_peer_signal_past_the_generation_the_store_holds_is_not_adopted()
    {
        await using var host = await Start(CoherenceMode.AutoDetect, Carrier.Up);
        var cache = host.Services.GetRequiredService<AdapterGraph>().Node(CacheNode.Id);
        await Eventually(() => cache.Status.State == NodeState.Ready);
        var entry = host.Services.GetRequiredService<ICacheClient>().CreateEntry<string>(new CacheKey("forged"))
            .WithTier(CacheTier.RemoteOnly).WithAbsoluteTtl(TimeSpan.FromMinutes(5));
        await entry.Set("kept", Ct);

        await host.Services.GetRequiredService<CoherenceCoordinator>()
            .Handle(new CacheGenerationSignal("remote", long.MaxValue, Guid.NewGuid()), Ct);

        (await entry.Get(Ct)).Should().Be("kept", "the store holds no such generation, so a broadcast cannot flush the cache");
    }

    private static ValueTask StoreGeneration(IntegrationHost host, FakeCacheStore store, long generation)
    {
        var bytes = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes, generation);
        return store.Write(host.Services.GetRequiredService<CacheNames>().Generation, bytes, null, Ct);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A carrier that goes down is unavailable once its own run has ended.
    private static bool Settled(AdapterGraph graph, Carrier carrier)
        => carrier != Carrier.Down || graph.Node("communication:mesh").Status.State == NodeState.Unavailable;

    private static Task<IntegrationHost> Start(CoherenceMode mode, Carrier carrier, FakeCacheStore? store = null)
        => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Application:Code", "coherence")
            .WithSetting(CacheConstants.Configuration.CoherenceMode, mode.ToString())
            .WithSetting(CacheConstants.Configuration.RemoteProvider, "remote")
            .ConfigureServices(services =>
            {
                services.AddSingleton<ICacheStore>(store ?? new FakeCacheStore("remote", CacheStorePlacement.Remote));
                if (carrier != Carrier.None) services.AddSingleton<ICommunicationAdapter>(new MeshAdapter(carrier == Carrier.Up));
                services.AddKoan();
            })
            .Start(Ct);

    private static async Task Eventually(Func<bool> condition)
    {
        for (var waited = 0; waited < 200 && !condition(); waited++) await Task.Delay(25, Ct);
    }

    // A node-broadcast provider whose node opens, or cannot reach its broker.
    private sealed class MeshAdapter(bool reachable) : ICommunicationAdapter
    {
        public CommunicationProfile Profile { get; } = new(
            "mesh",
            [CommunicationLane.FrameworkBroadcasts],
            CommunicationDeliveryAssurance.BestEffort,
            ContextIngressTrust.Unverified)
        {
            Election = CommunicationElection.Layered,
            Failures = new FailureMap().For<IOException>(AdapterFailureKind.Unreachable)
        };

        public Task Open(CommunicationNames names, AdapterNode node, CancellationToken ct)
            => reachable ? Task.CompletedTask : throw new IOException("The mesh broker is down.");

        public Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct) => Task.CompletedTask;

        public ValueTask<CommunicationAdapterAcceptance> Publish(CommunicationAdapterPublication publication, CancellationToken ct)
            => ValueTask.FromResult(new CommunicationAdapterAcceptance(null, SettlementObservable: false));

        public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct) => ValueTask.CompletedTask;

        public Task Close(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
