#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Observability;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Jobs.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Jobs.Tests;

public sealed class JobContextStepSpec
{
    public sealed class SteppedWork : Entity, IKoanJob<SteppedWork>
    {
        public string Result { get; set; } = "";

        public static async Task Execute(SteppedWork job, JobContext ctx, CancellationToken ct)
        {
            JobContext.Current.Should().BeSameAs(ctx);
            var first = await ctx.Step("fetch", _ => Task.FromResult("ok"), ct);
            await ctx.Step("save", _ => Task.CompletedTask, ct);
            job.Result = first;
        }
    }

    private sealed class SteppedWorkContributor : IJobTypeContributor
    {
        public IEnumerable<Type> GetWorkTypes(IServiceProvider services)
        {
            yield return typeof(SteppedWork);
        }
    }

    private sealed class RecordingAiSink : IAiStepTraceSink
    {
        public List<(string Phase, string Name, string Kind)> Events { get; } = [];

        public void OnStepStarted(string name, string kind)
            => Events.Add(("started", name, kind));

        public void OnStepCompleted(string name, string kind, TimeSpan elapsed, string? note = null)
            => Events.Add(("completed", name, kind));
    }

    [Fact]
    public async Task JobContext_Step_updates_progress_and_bridges_to_AmbientStepBridge_AiTrace()
    {
        var sink = new RecordingAiSink();

        await using var host = await JobsHarness.StartInMemoryAsync(configureServices: services =>
        {
            services.AddSingleton<IJobTypeContributor, SteppedWorkContributor>();
        });

        var innerLedger = host.Ledger;
        using var aiScope = AmbientStepBridge.BeginAiTraceScope(sink);

        var work = new SteppedWork();
        var handle = await work.Job.Submit("", TestContext.Current.CancellationToken);

        // Drive execution and verify completion + bridging
        await host.Drain(TestContext.Current.CancellationToken);

        var record = await innerLedger.Get(handle.JobId, TestContext.Current.CancellationToken);
        record.Should().NotBeNull();
        record!.Status.Should().Be(JobStatus.Completed);
        record.ProgressFraction.Should().BeGreaterThan(0).And.BeLessThanOrEqualTo(0.95);
        record.ProgressMessage.Should().Contain("Completed step 2: save");

        sink.Events.Should().Equal(
            ("started", "fetch", "Step"),
            ("completed", "fetch", "Step"),
            ("started", "save", "Step"),
            ("completed", "save", "Step"));
    }
}
