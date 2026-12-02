using System.Collections.Concurrent;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Outbox;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Outbox;

/// <summary>
/// DATA-0184 Decision C: outbox settlement runs outside the dispatch failure path, under
/// <see cref="CancellationToken.None"/>, and both the settle and the retry/dead-letter write are fenced on the claiming
/// replica's (Owner, Revision). Two independent <see cref="KoanOutboxProcessor"/> replicas share one store here.
/// </summary>
public sealed class FencedOutboxSettleSpec
{
    private const string KindName = "spec.fenced-settle";
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private sealed class ManualTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    /// <summary>A replica that stalls inside dispatch until released, then fails.</summary>
    private sealed class StallingHandler : IKoanOutboxHandler
    {
        public string Kind => KindName;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
        {
            Entered.TrySetResult();
            await Release.Task.ConfigureAwait(false);
            throw new InvalidOperationException("stalled replica failed after its lease expired");
        }
    }

    private sealed class RecordingHandler : IKoanOutboxHandler
    {
        public string Kind => KindName;
        public Action? OnDispatch { get; init; }
        public ConcurrentQueue<string> Dispatched { get; } = new();

        public Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
        {
            Dispatched.Enqueue(entry.Id);
            OnDispatch?.Invoke();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Stalled_replica_failing_after_lease_expiry_does_not_resurrect_an_entry_another_replica_settled()
    {
        var clock = new ManualTimeProvider(Start);
        await using var runtime = await CreateRuntime(clock);
        var entry = await SeedPending(clock);

        var stalled = new StallingHandler();
        var healthy = new RecordingHandler();
        var replicaA = Replica(runtime, clock, stalled);
        var replicaB = Replica(runtime, clock, healthy);

        // Replica A claims the entry and stalls inside dispatch.
        var stalledFlush = Task.Run(() => replicaA.FlushPendingAsync());
        await stalled.Entered.Task.WaitAsync(Patience);

        // A's lease expires; replica B reclaims, dispatches, and settles the entry.
        clock.Advance(Lease + TimeSpan.FromSeconds(1));
        (await replicaB.FlushPendingAsync()).Should().Be(1, "replica B reclaims the entry once A's lease expired");
        healthy.Dispatched.Should().ContainSingle().Which.Should().Be(entry.Id);
        (await Data<KoanOutboxEntry, string>.Get(entry.Id)).Should().BeNull("replica B settled the dispatched entry");

        // Replica A now fails. Its retry write is fenced on its own (Owner, Revision) claim, which no longer exists.
        stalled.Release.TrySetResult();
        (await stalledFlush.WaitAsync(Patience)).Should().Be(0);

        (await Data<KoanOutboxEntry, string>.Get(entry.Id)).Should().BeNull(
            "a stale replica's dispatch failure must not resurrect an entry another replica already settled");

        clock.Advance(TimeSpan.FromMinutes(10));
        (await replicaB.FlushPendingAsync()).Should().Be(0);
        healthy.Dispatched.Should().ContainSingle("the settled entry is never dispatched again");
    }

    [Fact]
    public async Task Cancelling_the_stopping_token_right_before_settle_still_deletes_the_dispatched_entry()
    {
        var clock = new ManualTimeProvider(Start);
        await using var runtime = await CreateRuntime(clock);
        var entry = await SeedPending(clock);

        using var stopping = new CancellationTokenSource();
        // Host shutdown lands after the handler delivered the entry and before the processor settles it.
        var handler = new RecordingHandler { OnDispatch = () => stopping.Cancel() };
        var replica = Replica(runtime, clock, handler);

        try
        {
            await replica.FlushPendingAsync(stopping.Token);
        }
        catch (OperationCanceledException)
        {
            // The sweep itself may stop at its next cancellation check; settlement must already have happened.
        }

        stopping.IsCancellationRequested.Should().BeTrue();
        handler.Dispatched.Should().ContainSingle().Which.Should().Be(entry.Id);
        (await Data<KoanOutboxEntry, string>.Get(entry.Id)).Should().BeNull(
            "an already-dispatched entry settles under CancellationToken.None, not the stopping token");
    }

    private static Task<DataCoreRuntimeFixture> CreateRuntime(ManualTimeProvider clock)
        => DataCoreRuntimeFixture.CreateAsync(
            extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                ["Koan:Data:Outbox:Mode"] = nameof(OutboxMode.Enabled),
            },
            configureServices: s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.Configure<OutboxOptions>(o => o.EnableSweeper = false);
            });

    private static KoanOutboxProcessor Replica(DataCoreRuntimeFixture runtime, ManualTimeProvider clock, IKoanOutboxHandler handler)
        => new(
            runtime.Services,
            [handler],
            Microsoft.Extensions.Options.Options.Create(new OutboxOptions
            {
                Mode = OutboxMode.Enabled,
                EnableSweeper = false,
                LeaseDuration = Lease,
                MaxAttempts = 4,
            }),
            contextCarriers: null,
            clock: clock);

    private static async Task<KoanOutboxEntry> SeedPending(ManualTimeProvider clock)
    {
        var entry = new KoanOutboxEntry
        {
            Kind = KindName,
            PayloadJson = "{\"fenced\":true}",
            Status = OutboxStatus.Pending,
            VisibleAt = clock.GetUtcNow(),
            CreatedAt = clock.GetUtcNow(),
            Revision = Guid.NewGuid(),
        };
        await Data<KoanOutboxEntry, string>.Upsert(entry);
        return entry;
    }
}
