using System.ComponentModel;
using AwesomeAssertions;
using Koan.AI;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Observability;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Work;

[Trait("Category", "Unit")]
public sealed class StepPipelineSpec : IDisposable
{
    private readonly IServiceProvider? _initialHost = AppHost.Current;

    public StepPipelineSpec()
    {
        AppHost.Current = null;
    }

    public void Dispose()
    {
        AppHost.Current = _initialHost;
    }

    public sealed record SteppedBrief(
        [property: Description("Summary")] string Summary,
        [property: Description("Category")] string Category);

    [Storage(Name = "StepPipelineTickets")]
    public sealed class StepTicket : Entity
    {
        public string Body { get; set; } = "";
    }

    public sealed class SteppedTriagePlaybook : AiPlaybook<StepTicket, string>
    {
        public override async Task<string> ExecuteAsync(StepTicket input, CancellationToken ct = default)
        {
            var brief = await Step("extract", token => Ai.Understand<SteppedBrief>(input.Body, ct: token), ct);
            await Step("audit", _ => Task.CompletedTask, ct);
            return $"{brief.Category}:{brief.Summary}";
        }
    }

    private sealed class RecordingWorkSink : IWorkStepProgressSink
    {
        public List<(string Phase, string Name)> Events { get; } = [];

        public Task OnStepStartedAsync(string name, CancellationToken ct)
        {
            Events.Add(("started", name));
            return Task.CompletedTask;
        }

        public Task OnStepCompletedAsync(string name, TimeSpan elapsed, CancellationToken ct)
        {
            Events.Add(("completed", name));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Playbook_Step_emits_SSE_events_receipts_without_double_counting_tokens_and_reports_to_bridge()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddKoan();
        builder.Services.AddInMemoryAi(ai => ai
            .Stub<SteppedBrief>(_ => new SteppedBrief("Payment 504", "Infra")));

        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        AppHost.Current = host.Services;

        try
        {
            var workSink = new RecordingWorkSink();
            var events = new List<AiTraceEvent>();
            var ticket = new StepTicket { Id = "st-1", Body = "504 errors in eu-west" };

            using (AmbientStepBridge.BeginWorkProgressScope(workSink))
            {
                await foreach (var evt in Ai.StreamTrace(
                    ct => new SteppedTriagePlaybook().ExecuteAsync(ticket, ct),
                    TestContext.Current.CancellationToken))
                {
                    events.Add(evt);
                }
            }

            events.Select(static e => (e.Type, e.Step?.Name, e.Step?.Kind)).Should().Equal(
                ("step.started", "extract", "Step"),
                ("step.started", $"Understand<{nameof(SteppedBrief)}>", $"Understand<{nameof(SteppedBrief)}>"),
                ("step.completed", $"Understand<{nameof(SteppedBrief)}>", $"Understand<{nameof(SteppedBrief)}>"),
                ("step.completed", "extract", "Step"),
                ("step.started", "audit", "Step"),
                ("step.completed", "audit", "Step"),
                ("completed", null, null));

            var extractCompleted = events[3].Step!;
            extractCompleted.TokensIn.Should().BeNull();
            extractCompleted.TokensOut.Should().BeNull();

            var innerUnderstand = events[2].Step!;
            innerUnderstand.TokensIn.Should().BeGreaterThan(0);
            innerUnderstand.TokensOut.Should().BeGreaterThan(0);

            var receipt = events[^1].Receipt!;
            receipt.TokensIn.Should().Be(innerUnderstand.TokensIn);
            receipt.TokensOut.Should().Be(innerUnderstand.TokensOut);

            workSink.Events.Should().Equal(
                ("started", "extract"),
                ("completed", "extract"),
                ("started", "audit"),
                ("completed", "audit"));
        }
        finally
        {
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task PlaybookJob_running_stepped_playbook_executes_inline_and_suppresses_raw_prompt_noise()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddKoan();
        builder.Services.Configure<JobsOptions>(o => o.Mode = JobMode.Inline);
        builder.Services.AddInMemoryAi(ai => ai
            .Stub<SteppedBrief>(_ => new SteppedBrief("Payment 504", "Infra")));

        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        AppHost.Current = host.Services;

        try
        {
            var ticket = new StepTicket { Id = "st-job-1", Body = "504 errors in eu-west" };
            await ticket.Save(TestContext.Current.CancellationToken);

            var handle = await SteppedTriagePlaybook.Enqueue(ticket, TestContext.Current.CancellationToken);
            var outcome = await handle.Completion(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            outcome.Status.Should().Be(JobStatus.Completed, outcome.Error);

            var records = await PlaybookJob.Jobs.Query(new JobQuery(), TestContext.Current.CancellationToken);
            var record = records.Should().ContainSingle(r => r.Id == handle.JobId).Which;
            record.ProgressFraction.Should().Be(1.0);

            var job = await PlaybookJob.Get(record.WorkId, TestContext.Current.CancellationToken);
            job.Should().NotBeNull();
            job!.Status.Should().Be(PlaybookJobStatus.Completed);
            job.StepCount.Should().Be(3); // extract + Understand<SteppedBrief> + audit
            job.OutputJson.Should().Be("Infra:Payment 504");
        }
        finally
        {
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
    }
}
