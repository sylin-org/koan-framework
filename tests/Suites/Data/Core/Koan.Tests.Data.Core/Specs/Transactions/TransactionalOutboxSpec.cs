using System.Collections.Concurrent;
using AwesomeAssertions;
using Koan.Core.Context;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Outbox;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Transactions;

public sealed class TransactionalOutboxSpec
{
    public sealed class OutboxOrder : Entity
    {
        public string Title { get; set; } = "";
    }

    private sealed class ManualTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class OutboxTenantCarrier : IKoanContextCarrier
    {
        private static readonly AsyncLocal<string?> CurrentTenant = new();

        public string AxisKey => "outbox-spec-tenant";
        public ContextIngressTrust MinimumIngressTrust => ContextIngressTrust.HostTrusted;
        public string? Capture() => CurrentTenant.Value;
        public IDisposable Restore(string captured) => Use(captured);
        public IDisposable Suppress() => Use(null);

        public static IDisposable Use(string? tenant)
        {
            var previous = CurrentTenant.Value;
            CurrentTenant.Value = tenant;
            return new Reset(previous);
        }

        public static string? Current => CurrentTenant.Value;

        private sealed class Reset(string? previous) : IDisposable
        {
            public void Dispose() => CurrentTenant.Value = previous;
        }
    }

    private sealed class RecordingOutboxHandler : IKoanOutboxHandler
    {
        public const string KindName = "spec.recording";
        private int _remainingFailures;

        public string Kind => KindName;
        public ConcurrentQueue<(string Payload, string? Tenant, string? Partition)> Dispatched { get; } = new();
        public bool AlwaysFail { get; set; }

        public void FailNext(int count) => Interlocked.Exchange(ref _remainingFailures, count);

        public Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
        {
            if (AlwaysFail || Interlocked.Decrement(ref _remainingFailures) >= 0)
                throw new InvalidOperationException("simulated broker outage");

            Dispatched.Enqueue((entry.PayloadJson, OutboxTenantCarrier.Current, EntityContext.Current?.Partition));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ShouldUseOutbox_honors_Auto_Enabled_and_Disabled_across_adapters()
    {
        // Auto mode: false on InMemory/Json, true on SQLite inside UncommittedScope
        await using (var autoRuntime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Memory:Adapter"] = "inmemory",
                ["Koan:Data:Sources:JsonStore:Adapter"] = "json",
            },
            configureServices: s => s.Configure<OutboxOptions>(o => o.EnableSweeper = false)))
        {
            var writer = autoRuntime.Services.GetRequiredService<KoanOutboxWriter>();
            writer.ShouldUseOutbox().Should().BeFalse("no UncommittedScope is active");

            using (EntityContext.Transaction("auto-sqlite"))
            {
                writer.ShouldUseOutbox().Should().BeTrue("SQLite is durable under Auto");
            }

            using (EntityContext.Source("Memory"))
            using (EntityContext.Transaction("auto-inmemory"))
            {
                writer.ShouldUseOutbox().Should().BeFalse("InMemory uses fast in-memory callbacks under Auto");
            }

            using (EntityContext.Source("JsonStore"))
            using (EntityContext.Transaction("auto-json"))
            {
                writer.ShouldUseOutbox().Should().BeFalse("Json uses fast in-memory callbacks under Auto");
            }
        }

        // Enabled mode: true even on InMemory
        await using (var enabledRuntime = await DataCoreRuntimeFixture.CreateAsync(
            extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                ["Koan:Data:Outbox:Mode"] = nameof(OutboxMode.Enabled),
            },
            configureServices: s => s.Configure<OutboxOptions>(o => o.EnableSweeper = false)))
        {
            var writer = enabledRuntime.Services.GetRequiredService<KoanOutboxWriter>();
            using (EntityContext.Transaction("enabled-inmemory"))
            {
                writer.ShouldUseOutbox().Should().BeTrue("OutboxMode.Enabled activates outbox on InMemory");
            }
        }

        // Disabled mode: false even on SQLite
        await using (var disabledRuntime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Outbox:Mode"] = nameof(OutboxMode.Disabled),
            },
            configureServices: s => s.Configure<OutboxOptions>(o => o.EnableSweeper = false)))
        {
            var writer = disabledRuntime.Services.GetRequiredService<KoanOutboxWriter>();
            using (EntityContext.Transaction("disabled-sqlite"))
            {
                writer.ShouldUseOutbox().Should().BeFalse("OutboxMode.Disabled suppresses outbox even on SQLite");
            }
        }
    }

    [Fact]
    public async Task Rollback_on_Sqlite_leaves_zero_entities_zero_outbox_entries_and_zero_dispatches()
    {
        var handler = new RecordingOutboxHandler();
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            },
            configureServices: s =>
            {
                s.AddSingleton<IKoanOutboxHandler>(handler);
                s.Configure<OutboxOptions>(o => o.EnableSweeper = false);
            });
        using var partition = runtime.UsePartition();
        var writer = runtime.Services.GetRequiredService<KoanOutboxWriter>();

        var failing = () => EntityContext.Atomic(async ct =>
        {
            await new OutboxOrder { Title = "rolled-back-order" }.Save(ct);
            (await writer.TryEnqueueAsync(RecordingOutboxHandler.KindName, "{\"id\":1}", ct)).Should().BeTrue();
            throw new InvalidOperationException("abort before commit");
        });

        await failing.Should().ThrowAsync<InvalidOperationException>();

        (await OutboxOrder.Query(o => o.Title == "rolled-back-order")).Should().BeEmpty();
        using (EntityContext.With(partition: ""))
        {
            (await Data<KoanOutboxEntry, string>.All()).Should().BeEmpty();
        }
        handler.Dispatched.Should().BeEmpty();
    }

    [Fact]
    public async Task Transient_dispatch_failure_preserves_durable_entry_and_FlushPendingAsync_recovers_with_restored_context()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var handler = new RecordingOutboxHandler();
        handler.FailNext(1);

        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            },
            configureServices: s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.AddSingleton<IKoanContextCarrier, OutboxTenantCarrier>();
                s.AddSingleton<IKoanOutboxHandler>(handler);
                s.Configure<OutboxOptions>(o =>
                {
                    o.EnableSweeper = false;
                    o.MaxAttempts = 4;
                });
            });

        using var partition = runtime.UsePartition("orders-p1");
        var writer = runtime.Services.GetRequiredService<KoanOutboxWriter>();
        var processor = runtime.Services.GetRequiredService<IKoanOutboxProcessor>();

        string orderId;
        using (OutboxTenantCarrier.Use("tenant-acme"))
        {
            orderId = await EntityContext.Atomic(async ct =>
            {
                var order = await new OutboxOrder { Title = "recovered-order" }.Save(ct);
                (await writer.TryEnqueueAsync(RecordingOutboxHandler.KindName, $"{{\"orderId\":\"{order.Id}\"}}", ct)).Should().BeTrue();
                return order.Id;
            });
        }

        // Entity and outbox row are both durably committed; immediate post-commit failure did not fail Commit().
        (await OutboxOrder.Get(orderId))!.Title.Should().Be("recovered-order");
        handler.Dispatched.Should().BeEmpty();

        using (EntityContext.With(partition: ""))
        {
            var pending = await Data<KoanOutboxEntry, string>.All();
            pending.Should().ContainSingle();
            pending[0].Status.Should().Be(OutboxStatus.Pending);
            pending[0].Attempts.Should().Be(1);
            pending[0].LastError.Should().Contain("simulated broker outage");
            pending[0].VisibleAt.Should().BeAfter(clock.GetUtcNow());
            pending[0].LeaseUntil.Should().BeNull();
        }

        // Before backoff elapses, FlushPendingAsync does nothing.
        (await processor.FlushPendingAsync()).Should().Be(0);
        handler.Dispatched.Should().BeEmpty();

        // Advance past backoff and flush again under a completely different ambient context.
        clock.Advance(TimeSpan.FromSeconds(5));
        using (OutboxTenantCarrier.Use("unrelated-tenant"))
        using (EntityContext.Partition("unrelated-partition"))
        {
            (await processor.FlushPendingAsync()).Should().Be(1);
        }

        handler.Dispatched.Should().ContainSingle().Which.Should().Be(
            ($"{{\"orderId\":\"{orderId}\"}}", "tenant-acme", "orders-p1"));

        using (EntityContext.With(partition: ""))
        {
            (await Data<KoanOutboxEntry, string>.All()).Should().BeEmpty("successful dispatch deletes the outbox row");
        }
    }

    [Fact]
    public async Task Exceeding_MaxAttempts_moves_entry_to_Dead_and_expired_lease_is_reclaimed()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var handler = new RecordingOutboxHandler { AlwaysFail = true };

        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            },
            configureServices: s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.AddSingleton<IKoanOutboxHandler>(handler);
                s.Configure<OutboxOptions>(o =>
                {
                    o.EnableSweeper = false;
                    o.MaxAttempts = 2;
                    o.LeaseDuration = TimeSpan.FromSeconds(30);
                });
            });

        var writer = runtime.Services.GetRequiredService<KoanOutboxWriter>();
        var processor = runtime.Services.GetRequiredService<IKoanOutboxProcessor>();

        await EntityContext.Atomic(async ct =>
        {
            await new OutboxOrder { Title = "dead-letter-order" }.Save(ct);
            await writer.TryEnqueueAsync(RecordingOutboxHandler.KindName, "{\"dead\":true}", ct);
        });

        // Attempt 1 failed during immediate flush; advance past backoff for attempt 2 -> Dead.
        clock.Advance(TimeSpan.FromSeconds(5));
        (await processor.FlushPendingAsync()).Should().Be(0);

        var rows = await Data<KoanOutboxEntry, string>.All();
        rows.Should().ContainSingle();
        rows[0].Status.Should().Be(OutboxStatus.Dead);
        rows[0].Attempts.Should().Be(2);

        // Even when handler recovers, Dead rows are not re-dispatched.
        handler.AlwaysFail = false;
        clock.Advance(TimeSpan.FromMinutes(10));
        (await processor.FlushPendingAsync()).Should().Be(0);
        handler.Dispatched.Should().BeEmpty();

        // Simulate a crashed worker leaving a Pending row with an active lease; once lease expires, FlushPendingAsync reclaims it.
        var crashed = new KoanOutboxEntry
        {
            Kind = RecordingOutboxHandler.KindName,
            PayloadJson = "{\"leased\":true}",
            Status = OutboxStatus.Pending,
            VisibleAt = clock.GetUtcNow(),
            CreatedAt = clock.GetUtcNow(),
            Owner = "crashed-worker",
            LeaseUntil = clock.GetUtcNow().AddSeconds(30),
            Revision = Guid.NewGuid()
        };
        await Data<KoanOutboxEntry, string>.Upsert(crashed);

        (await processor.FlushPendingAsync()).Should().Be(0, "active lease must not be stolen");
        clock.Advance(TimeSpan.FromSeconds(31));
        (await processor.FlushPendingAsync()).Should().Be(1, "expired lease must be reclaimed");
        handler.Dispatched.Should().ContainSingle(x => x.Payload == "{\"leased\":true}");
        (await Data<KoanOutboxEntry, string>.Get(crashed.Id)).Should().BeNull();
    }
}
