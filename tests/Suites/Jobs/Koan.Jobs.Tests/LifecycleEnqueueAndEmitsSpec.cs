#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Jobs.Testing;
using Koan.Jobs.TestKit;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Jobs.Tests;

public sealed class LifecycleEnqueueAndEmitsSpec
{
    public enum WorkStage
    {
        Open,
        Resolved,
        Archived
    }

    public sealed class CaseTicket : Entity, Koan.Data.Abstractions.IAmbientExempt
    {
        public string Title { get; set; } = "";
        public WorkStage Stage { get; set; }
    }

    public sealed record CaseTransitioned(string TicketId, WorkStage From, WorkStage To);
    public sealed record CaseRemoved(string TicketId);

    [Fact]
    public async Task Transition_Emits_and_Enqueue_are_commit_safe_and_carry_Prior_and_Current()
    {
        GreetJob.Reset();
        var emitted = new List<CaseTransitioned>();
        var removedEvents = new List<CaseRemoved>();
        var transitionedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var clock = new FakeTimeProvider(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero));
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddKoan(() =>
                {
                    CaseTicket.EventGateway.On<CaseTransitioned>((_, occurrence, _) =>
                    {
                        lock (emitted) emitted.Add(occurrence.Details!);
                        transitionedSignal.TrySetResult();
                        return Task.CompletedTask;
                    });
                    CaseTicket.EventGateway.On<CaseRemoved>((_, occurrence, _) =>
                    {
                        lock (removedEvents) removedEvents.Add(occurrence.Details!);
                        removedSignal.TrySetResult();
                        return Task.CompletedTask;
                    });

                    CaseTicket.Lifecycle.States(t => t.Stage, sm => sm
                        .Initial(WorkStage.Open)
                        .On("resolve", WorkStage.Open, WorkStage.Resolved)
                            .Emits(ctx => new CaseTransitioned(ctx.Current.Id, ctx.Prior!.Stage, ctx.Current.Stage))
                            .Enqueue(ctx => new GreetJob { Name = $"resolve:{ctx.Prior!.Stage}->{ctx.Current.Stage}" })
                        .On("archive", WorkStage.Resolved, WorkStage.Archived));

                    CaseTicket.Lifecycle.EmitsOnRemove(ctx => new CaseRemoved(ctx.Current.Id));
                });
                services.Configure<JobsOptions>(o =>
                {
                    o.EnableWorker = false;
                    o.RescheduleJitter = TimeSpan.Zero;
                });
            })
            .Start();

        var driver = JobsTestDriver.From(host.Services);

        var ticket = await new CaseTicket { Id = "case-1", Title = "Outage", Stage = WorkStage.Open }.Save();

        // 1. Rollback inside an uncommitted transaction: neither event nor job must survive.
        using (EntityContext.Transaction("abort-transition"))
        {
            await CaseTicket.Transition(ticket.Id, "resolve");
            // Dispose without Commit => rollback
        }

        await driver.Drain();
        emitted.Should().BeEmpty();
        GreetJob.Executions.Should().Be(0);
        (await CaseTicket.Get(ticket.Id))!.Stage.Should().Be(WorkStage.Open);

        // 2. Commit inside a transaction: event emits with Prior + Current and job enqueues & runs.
        using (EntityContext.Transaction("commit-transition"))
        {
            await CaseTicket.Transition(ticket.Id, "resolve");
            await EntityContext.Commit();
        }

        await transitionedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        emitted.Should().ContainSingle().Which.Should().Be(new CaseTransitioned(ticket.Id, WorkStage.Open, WorkStage.Resolved));
        await driver.Drain();
        GreetJob.Executions.Should().Be(1);

        // 3. Remove inside uncommitted transaction rolls back event, committed removal emits it.
        using (EntityContext.Transaction("abort-remove"))
        {
            await CaseTicket.Remove(ticket.Id);
        }
        await Task.Delay(50, TestContext.Current.CancellationToken);
        removedEvents.Should().BeEmpty();

        using (EntityContext.Transaction("commit-remove"))
        {
            await CaseTicket.Remove(ticket.Id);
            await EntityContext.Commit();
        }
        await removedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        removedEvents.Should().ContainSingle().Which.Should().Be(new CaseRemoved(ticket.Id));
    }
}
