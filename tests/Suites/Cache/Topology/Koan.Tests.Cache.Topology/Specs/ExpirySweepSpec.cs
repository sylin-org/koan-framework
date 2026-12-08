using System.Collections.Concurrent;
using Koan.Cache.Abstractions;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Topology;
using Koan.Core;
using Koan.Core.Nodes;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Tests.Cache.Topology.Specs;

/// <summary>
/// The layer's expiry sweep (cache T5) through a real <c>AddKoan()</c> host: a store that keeps records past their
/// instant is swept on a worker over its node, on the host clock and at no other time, with the clock's instant; a stop
/// waits for the sweep in hand no longer than the drain, measured on the same clock.
/// </summary>
public sealed class ExpirySweepSpec
{
    private static readonly DateTimeOffset Epoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_store_is_swept_on_the_host_clock_with_its_instant_and_at_no_other_time()
    {
        var clock = new FakeTimeProvider(Epoch);
        var store = new SweptStore(clock);
        await using var host = await Start(store, clock);
        await host.Services.GetRequiredService<AdapterGraph>().Node(CacheNode.Id).Ready(Ct);

        await Task.Delay(200, Ct);
        store.Sweeps.Should().BeEmpty("no sweep runs before its interval passes on the host clock");

        await AdvanceUntil(clock, () => !store.Sweeps.IsEmpty);
        store.Sweeps.Should().OnlyContain(sweep => sweep.Now == sweep.Clock, "each sweep removes what expired by the host clock");
        store.Sweeps.First().Now.Should().BeOnOrAfter(Epoch + ExpirySweep.Every);
    }

    [Fact]
    public async Task A_stop_waits_for_the_sweep_in_hand_no_longer_than_the_drain()
    {
        var clock = new FakeTimeProvider(Epoch);
        var store = new SweptStore(clock) { Hang = true };
        await using var host = await Start(store, clock);
        await host.Services.GetRequiredService<AdapterGraph>().Node(CacheNode.Id).Ready(Ct);
        await AdvanceUntil(clock, () => store.Entered.Task.IsCompleted);

        var stop = host.Services.GetRequiredService<LayeredCache>().Stop(Ct);
        await Task.Delay(100, Ct);
        stop.IsCompleted.Should().BeFalse("the sweep in hand has not returned and the drain has not passed");

        clock.Advance(ExpirySweep.StopWithin);
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        store.Release();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<IntegrationHost> Start(SweptStore store, FakeTimeProvider clock)
        => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Application:Code", "sweep")
            .WithWorkers() // the expiry sweep is a periodic worker a test host holds unless asked
            .WithSetting(CacheConstants.Configuration.RemoteProvider, store.Name)
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<ICacheStore>(store);
                services.AddKoan();
            })
            .Start(Ct);

    // The worker reaches its wait on its own schedule; move the clock an interval at a time until it has swept.
    private static async Task AdvanceUntil(FakeTimeProvider clock, Func<bool> condition)
    {
        for (var waited = 0; waited < 200 && !condition(); waited++)
        {
            clock.Advance(ExpirySweep.Every);
            await Task.Delay(25, Ct);
        }

        condition().Should().BeTrue();
    }

    private sealed class SweptStore(TimeProvider clock) : ICacheStore, IExpirySweep
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Hang { get; init; }

        public ConcurrentQueue<(DateTimeOffset Now, DateTimeOffset Clock)> Sweeps { get; } = new();

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name => "swept";

        public CacheStorePlacement Placement => CacheStorePlacement.Remote;

        public NodeDeclaration Declare(string id) => new(id, "cache");

        public void Release() => _released.TrySetResult();

        public async ValueTask<int> RemoveExpired(DateTimeOffset now, CancellationToken ct)
        {
            Sweeps.Enqueue((now, clock.GetUtcNow()));
            Entered.TrySetResult();
            // A sweep that ignores its cancellation: only the drain bounds the stop.
            if (Hang) await _released.Task.ConfigureAwait(false);
            return 0;
        }

        public ValueTask<CacheRecord?> Read(CacheKeyName key, CancellationToken ct) => ValueTask.FromResult<CacheRecord?>(null);

        public ValueTask Write(CacheKeyName key, ReadOnlyMemory<byte> record, CacheDeadline? removeAt, CancellationToken ct)
            => ValueTask.CompletedTask;

        public ValueTask Expire(CacheKeyName key, CacheDeadline? removeAt, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<bool> Remove(CacheKeyName key, CancellationToken ct) => ValueTask.FromResult(false);
    }
}
