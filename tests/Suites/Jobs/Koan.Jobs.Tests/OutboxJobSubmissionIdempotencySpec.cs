#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Json;
using Koan.Data.Core.Model;
using Koan.Data.Core.Outbox;
using Koan.Jobs;
using Koan.Jobs.Outbox;
using Koan.Jobs.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Jobs.Tests;

/// <summary>
/// DATA-0184 Decision C: the outbox delivers at-least-once (a crash between dispatch and settle, or a stale replica,
/// replays an entry), so <c>.Enqueue&lt;TJob&gt;</c> is effectively-once: a replayed <see cref="KoanOutboxEntry"/>
/// finds the job its first dispatch appended, in any job state, instead of appending a second one.
/// </summary>
public sealed class OutboxJobSubmissionIdempotencySpec
{
    public sealed class OutboxReplayJob : Entity, IKoanJob<OutboxReplayJob>
    {
        private static int _executions;

        public string Note { get; set; } = "";

        public static int Executions => Volatile.Read(ref _executions);

        public static void Reset() => Interlocked.Exchange(ref _executions, 0);

        public static Task Execute(OutboxReplayJob job, JobContext ctx, CancellationToken ct)
        {
            Interlocked.Increment(ref _executions);
            return Task.CompletedTask;
        }
    }

    private sealed class OutboxReplayJobContributor : IJobTypeContributor
    {
        public IEnumerable<Type> GetWorkTypes(IServiceProvider services)
        {
            yield return typeof(OutboxReplayJob);
        }
    }

    [Fact]
    public async Task Dispatching_one_outbox_entry_repeatedly_appends_one_JobRecord_across_job_states()
    {
        OutboxReplayJob.Reset();

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IJobTypeContributor, OutboxReplayJobContributor>();
                services.AddKoan();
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
            .StartAsync(CancellationToken.None);

        var driver = JobsTestDriver.From(host.Services);
        var coordinator = host.Services.GetRequiredService<IJobCoordinator>();
        var handler = host.Services.GetServices<IKoanOutboxHandler>().OfType<JobsOutboxHandler>().Single();

        var job = new OutboxReplayJob { Id = "outbox-replay-work", Note = "exactly once" };
        var payload = new JobsOutboxPayload(
            WorkType: typeof(OutboxReplayJob).FullName!,
            JobJson: JsonSerializer.Serialize(job, KoanJson.WireOptions),
            Action: "",
            AfterTicks: null,
            CorrelationId: null,
            CapturedCarriers: null,
            RouteSource: null,
            RouteAdapter: null,
            RoutePartition: null);
        var entry = new KoanOutboxEntry
        {
            Id = "outbox-replay-entry",
            Kind = JobsOutboxHandler.KindName,
            PayloadJson = JsonSerializer.Serialize(payload, KoanJson.WireOptions),
        };
        var query = new JobQuery(WorkType: typeof(OutboxReplayJob).FullName);

        // First dispatch, then a replay while the job is still queued (crash between dispatch and settle).
        await handler.DispatchAsync(entry, CancellationToken.None);
        await handler.DispatchAsync(entry, CancellationToken.None);

        (await coordinator.WhereAsync(query, CancellationToken.None)).Should().ContainSingle(
            "a replayed outbox entry must not append a second JobRecord").Which.Status.Should().Be(JobStatus.Queued);

        await driver.DrainAsync(CancellationToken.None);
        OutboxReplayJob.Executions.Should().Be(1);

        // A replay after the job settled still finds it: idempotent across every job state.
        await handler.DispatchAsync(entry, CancellationToken.None);
        await driver.DrainAsync(CancellationToken.None);

        (await coordinator.WhereAsync(query, CancellationToken.None)).Should().ContainSingle()
            .Which.Status.Should().Be(JobStatus.Completed);
        OutboxReplayJob.Executions.Should().Be(1, "the replayed entry runs the job effectively once");
    }
}
