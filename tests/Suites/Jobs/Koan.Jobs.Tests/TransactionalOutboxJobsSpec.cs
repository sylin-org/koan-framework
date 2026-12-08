#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Context;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Outbox;
using Koan.Jobs;
using Koan.Jobs.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Jobs.Tests;

public sealed class TransactionalOutboxJobsSpec
{
    public enum OrderStage
    {
        Draft,
        Confirmed
    }

    public sealed class OutboxTicket : Entity, IAmbientExempt
    {
        public string Title { get; set; } = "";
        public OrderStage Stage { get; set; }
    }

    public sealed record TicketConfirmedEvent(string TicketId, OrderStage From, OrderStage To);

    public sealed class OutboxFollowupJob : Entity, IKoanJob<OutboxFollowupJob>
    {
        public string TicketId { get; set; } = "";
        public static ConcurrentQueue<(string TicketId, string? Tenant, string? Identity)> Executions { get; } = new();

        public static void Reset() => Executions.Clear();

        public static Task Execute(OutboxFollowupJob job, JobContext ctx, CancellationToken ct)
        {
            Executions.Enqueue((job.TicketId, AmbientIdentityCarrier.CurrentTenant, AmbientIdentityCarrier.CurrentUser));
            return Task.CompletedTask;
        }
    }

    private sealed class OutboxFollowupJobContributor : IJobTypeContributor
    {
        public IEnumerable<Type> GetWorkTypes(IServiceProvider services)
        {
            yield return typeof(OutboxFollowupJob);
        }
    }

    private sealed class AmbientIdentityCarrier : IKoanContextCarrier
    {
        private static readonly AsyncLocal<(string? Tenant, string? User)> Current = new();

        public string AxisKey => "jobs-outbox-spec-identity";
        public ContextIngressTrust MinimumIngressTrust => ContextIngressTrust.HostTrusted;

        public static string? CurrentTenant => Current.Value.Tenant;
        public static string? CurrentUser => Current.Value.User;

        public string? Capture()
        {
            var (t, u) = Current.Value;
            return t is null && u is null ? null : $"{t ?? ""}|{u ?? ""}";
        }

        public IDisposable Restore(string captured)
        {
            var parts = captured.Split('|', 2);
            return Use(
                string.IsNullOrEmpty(parts[0]) ? null : parts[0],
                parts.Length > 1 && !string.IsNullOrEmpty(parts[1]) ? parts[1] : null);
        }

        public IDisposable Suppress() => Use(null, null);

        public static IDisposable Use(string? tenant, string? user)
        {
            var previous = Current.Value;
            Current.Value = (tenant, user);
            return new Reset(previous);
        }

        private sealed class Reset((string? Tenant, string? User) previous) : IDisposable
        {
            public void Dispose() => Current.Value = previous;
        }
    }

    private sealed class FaultSwitch
    {
        public volatile bool FailHandlers;
    }

    private sealed class FlakyOutboxHandlerWrapper(
        IKoanOutboxHandler inner,
        FaultSwitch faultSwitch) : IKoanOutboxHandler
    {
        public string Kind => inner.Kind;

        public Task Dispatch(KoanOutboxEntry entry, CancellationToken ct)
        {
            if (faultSwitch.FailHandlers)
                throw new InvalidOperationException($"simulated transient failure for {Kind}");
            return inner.Dispatch(entry, ct);
        }
    }

    private static void DecorateOutboxHandlers(IServiceCollection services, FaultSwitch faultSwitch)
    {
        var existing = services.Where(d => d.ServiceType == typeof(IKoanOutboxHandler)).ToList();
        foreach (var descriptor in existing)
        {
            services.Remove(descriptor);
            services.AddSingleton<IKoanOutboxHandler>(sp =>
            {
                var inner = descriptor.ImplementationInstance as IKoanOutboxHandler
                    ?? (descriptor.ImplementationFactory is not null
                        ? (IKoanOutboxHandler)descriptor.ImplementationFactory(sp)
                        : (IKoanOutboxHandler)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!));
                return new FlakyOutboxHandlerWrapper(inner, faultSwitch);
            });
        }
    }

    [Fact]
    public async Task Rollback_atomicity_with_Emits_and_Enqueue_leaves_zero_outbox_events_and_jobs()
    {
        OutboxFollowupJob.Reset();

        var emitted = new ConcurrentQueue<TicketConfirmedEvent>();

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IJobTypeContributor, OutboxFollowupJobContributor>();
                services.AddKoan(() =>
                {
                    OutboxTicket.EventGateway.On<TicketConfirmedEvent>((_, occurrence, _) =>
                    {
                        emitted.Enqueue(occurrence.Details!);
                        return Task.CompletedTask;
                    });

                    OutboxTicket.Lifecycle.States(t => t.Stage, sm => sm
                        .Initial(OrderStage.Draft)
                        .On("confirm", OrderStage.Draft, OrderStage.Confirmed)
                            .Emits(ctx => new TicketConfirmedEvent(ctx.Current.Id, ctx.Prior!.Stage, ctx.Current.Stage))
                            .Enqueue(ctx => new OutboxFollowupJob { TicketId = ctx.Current.Id }));
                });
                services.Configure<OutboxOptions>(o =>
                {
                    o.Mode = OutboxMode.Enabled;
                    o.EnableSweeper = false;
                });
                services.Configure<JobsOptions>(o =>
                {
                    o.EnableWorker = false;
                    o.RescheduleJitter = TimeSpan.Zero;
                });
            })
            .Start(CancellationToken.None);

        var driver = JobsTestDriver.From(host.Services);
        var coordinator = host.Services.GetRequiredService<IJobCoordinator>();

        var ticket = await new OutboxTicket { Id = "t-rollback", Title = "Will abort", Stage = OrderStage.Draft }
            .Save(CancellationToken.None);

        var failing = () => EntityContext.Atomic(async ct =>
        {
            await OutboxTicket.Transition(ticket.Id, "confirm", ct: ct);
            throw new InvalidOperationException("boom before commit");
        }, CancellationToken.None);

        await failing.Should().ThrowAsync<InvalidOperationException>();

        await driver.Drain(CancellationToken.None);
        (await Data<KoanOutboxEntry, string>.All(CancellationToken.None)).Should().BeEmpty();
        emitted.Should().BeEmpty();
        OutboxFollowupJob.Executions.Should().BeEmpty();
        (await coordinator.Where(new JobQuery(), CancellationToken.None)).Should().BeEmpty();
        (await OutboxTicket.Get(ticket.Id, CancellationToken.None))!.Stage.Should().Be(OrderStage.Draft);
    }

    [Fact]
    public async Task Transient_outbox_failure_recovers_events_and_jobs_with_original_ambient_context_restored()
    {
        OutboxFollowupJob.Reset();

        var faultSwitch = new FaultSwitch { FailHandlers = true };
        var emitted = new ConcurrentQueue<(TicketConfirmedEvent Event, string? Tenant, string? User)>();
        var eventSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IKoanContextCarrier, AmbientIdentityCarrier>();
                services.AddSingleton<IJobTypeContributor, OutboxFollowupJobContributor>();
                services.AddKoan(() =>
                {
                    OutboxTicket.EventGateway.On<TicketConfirmedEvent>((_, occurrence, _) =>
                    {
                        emitted.Enqueue((
                            occurrence.Details!,
                            AmbientIdentityCarrier.CurrentTenant,
                            AmbientIdentityCarrier.CurrentUser));
                        eventSignal.TrySetResult();
                        return Task.CompletedTask;
                    });

                    OutboxTicket.Lifecycle.States(t => t.Stage, sm => sm
                        .Initial(OrderStage.Draft)
                        .On("confirm", OrderStage.Draft, OrderStage.Confirmed)
                            .Emits(ctx => new TicketConfirmedEvent(ctx.Current.Id, ctx.Prior!.Stage, ctx.Current.Stage))
                            .Enqueue(ctx => new OutboxFollowupJob { TicketId = ctx.Current.Id }));
                });
                services.Configure<OutboxOptions>(o =>
                {
                    o.Mode = OutboxMode.Enabled;
                    o.EnableSweeper = false;
                });
                services.Configure<JobsOptions>(o =>
                {
                    o.EnableWorker = false;
                    o.RescheduleJitter = TimeSpan.Zero;
                });
                DecorateOutboxHandlers(services, faultSwitch);
            })
            .Start(CancellationToken.None);

        var driver = JobsTestDriver.From(host.Services);
        var processor = host.Services.GetRequiredService<IKoanOutboxProcessor>();

        var ticket = await new OutboxTicket { Id = "t-recover", Title = "Outage recovery", Stage = OrderStage.Draft }
            .Save(CancellationToken.None);

        using (AmbientIdentityCarrier.Use("tenant-alpha", "user-42"))
        {
            await EntityContext.Atomic(async ct =>
            {
                await OutboxTicket.Transition(ticket.Id, "confirm", ct: ct);
            }, CancellationToken.None);
        }

        // Entity committed, while both event & job outbox entries failed immediate flush and remain pending.
        (await OutboxTicket.Get(ticket.Id, CancellationToken.None))!.Stage.Should().Be(OrderStage.Confirmed);
        var pending = await Data<KoanOutboxEntry, string>.All(CancellationToken.None);
        pending.Should().HaveCount(2);
        pending.Select(p => p.Kind).Should().BeEquivalentTo("communication.event", "jobs.enqueue");
        pending.Should().OnlyContain(p => p.Status == OutboxStatus.Pending && p.Attempts == 1);
        emitted.Should().BeEmpty();
        OutboxFollowupJob.Executions.Should().BeEmpty();

        // Clear transient outage, advance FakeTimeProvider past exponential backoff, and recover under different ambient context.
        faultSwitch.FailHandlers = false;
        clock.Advance(TimeSpan.FromSeconds(5));

        using (AmbientIdentityCarrier.Use("tenant-wrong", "user-999"))
        {
            var flushed = await processor.FlushPending(CancellationToken.None);
            flushed.Should().Be(2);
        }

        await eventSignal.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        await driver.Drain(CancellationToken.None);

        emitted.Should().ContainSingle().Which.Should().Be(
            (new TicketConfirmedEvent(ticket.Id, OrderStage.Draft, OrderStage.Confirmed), "tenant-alpha", "user-42"));
        OutboxFollowupJob.Executions.Should().ContainSingle().Which.Should().Be(
            (ticket.Id, "tenant-alpha", "user-42"));
        (await Data<KoanOutboxEntry, string>.All(CancellationToken.None)).Should().BeEmpty();
    }
}
