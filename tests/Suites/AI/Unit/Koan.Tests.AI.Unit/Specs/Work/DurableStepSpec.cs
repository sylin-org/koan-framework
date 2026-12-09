using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.AI;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Work;

[Trait("Category", "Unit")]
public sealed class DurableStepSpec
{
    public sealed record ExtractedOrder(string OrderId, List<string> Items, decimal Amount);
    public sealed record DurableRunResult(string OrderId, string Status, int NonDurableRuns);

    [Storage(Name = "DurableJobWorkItems")]
    public sealed class DurablePlaybookJobItem : Entity, IKoanJob<DurablePlaybookJobItem>
    {
        public static int AiStepExecutions;
        public static int SecondStepExecutions;

        public string Summary { get; set; } = "";

        public static void Reset()
        {
            AiStepExecutions = 0;
            SecondStepExecutions = 0;
        }

        public static async Task Execute(DurablePlaybookJobItem item, JobContext ctx, CancellationToken ct)
        {
            var extracted = await AiPlaybook.Step("ai-extract", _ =>
            {
                Interlocked.Increment(ref AiStepExecutions);
                return Task.FromResult(new ExtractedOrder("ORD-77", ["widget", "bolt"], 55.25m));
            }, ct);

            await ctx.Step("finalize", _ =>
            {
                var attempt = Interlocked.Increment(ref SecondStepExecutions);
                if (ctx.State.Attempt == 1)
                {
                    throw new InvalidOperationException("Simulated crash on Attempt 1");
                }

                item.Summary = $"{extracted.OrderId}:{extracted.Items.Count}:attempt-{attempt}";
                return Task.CompletedTask;
            }, ct);
        }
    }

    private sealed class DurablePlaybookJobContributor : IJobTypeContributor
    {
        public IEnumerable<Type> GetWorkTypes(IServiceProvider services)
        {
            yield return typeof(DurablePlaybookJobItem);
        }
    }

    [Fact]
    public async Task RunDurable_resumes_from_completed_steps_after_failure_and_caches_final_output()
    {
        // A durable run keeps its checkpoints in the store its host composed.
        await using var host = await KoanTestHost.Start(ct: TestContext.Current.CancellationToken);
        var runId = $"unit-durable-{Guid.NewGuid():N}";
        var step1Executions = 0;
        var nonDurableExecutions = 0;
        var step2Executions = 0;
        var failStep2 = true;

        Task<DurableRunResult> InvokeRun(CancellationToken ct) =>
            AiPlaybook.RunDurable(runId, async token =>
            {
                var extracted = await AiPlaybook.Step("extract", _ =>
                {
                    Interlocked.Increment(ref step1Executions);
                    return Task.FromResult(new ExtractedOrder("ORD-1", ["a", "b"], 42.50m));
                }, token);

                var ephemeral = await AiPlaybook.Step("ephemeral-probe", _ =>
                {
                    var count = Interlocked.Increment(ref nonDurableExecutions);
                    return Task.FromResult(count);
                }, durable: false, token);

                var status = await AiPlaybook.Step("publish", _ =>
                {
                    Interlocked.Increment(ref step2Executions);
                    if (failStep2)
                    {
                        throw new InvalidOperationException("Simulated failure on Step 2");
                    }

                    return Task.FromResult($"published-{extracted.OrderId}");
                }, token);

                return new DurableRunResult(extracted.OrderId, status, ephemeral);
            }, ct);

        // Attempt 1: Step 1 completes, Step 2 throws.
        var act = () => InvokeRun(TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Step 2*");
        step1Executions.Should().Be(1);
        nonDurableExecutions.Should().Be(1);
        step2Executions.Should().Be(1);

        // Attempt 2: Step 1 is skipped (replayed from checkpoint), ephemeral re-runs, Step 2 succeeds.
        failStep2 = false;
        var attempt2Result = await InvokeRun(TestContext.Current.CancellationToken);
        attempt2Result.Should().Be(new DurableRunResult("ORD-1", "published-ORD-1", 2));
        step1Executions.Should().Be(1);
        nonDurableExecutions.Should().Be(2);
        step2Executions.Should().Be(2);

        // Attempt 3: completed run returns cached final output immediately with 0 step executions.
        var attempt3Result = await InvokeRun(TestContext.Current.CancellationToken);
        attempt3Result.Should().Be(attempt2Result);
        step1Executions.Should().Be(1);
        nonDurableExecutions.Should().Be(2);
        step2Executions.Should().Be(2);
    }

    [Fact]
    public async Task A_durable_run_belongs_to_its_host_and_a_second_host_runs_the_same_id_afresh()
    {
        var ct = TestContext.Current.CancellationToken;
        var runId = $"unit-durable-hosts-{Guid.NewGuid():N}";
        var executions = 0;
        Task<int> Run() => AiPlaybook.RunDurable(runId, _ => Task.FromResult(Interlocked.Increment(ref executions)), ct);

        await using var first = await KoanTestHost.Start(ct: ct);
        await using var second = await KoanTestHost.Start(ct: ct);

        using (AppHost.PushScope(first.Services))
        {
            (await Run()).Should().Be(1);
        }

        using (AppHost.PushScope(second.Services))
        {
            (await Run()).Should().Be(2, "the second host holds no record of the first host's run");
        }

        using (AppHost.PushScope(first.Services))
        {
            (await Run()).Should().Be(1, "the first host returns its completed run's output");
        }

        executions.Should().Be(2);
    }

    [Fact]
    public async Task A_durable_run_with_no_host_is_refused()
    {
        var act = () => AiPlaybook.RunDurable($"unit-durable-hostless-{Guid.NewGuid():N}", _ => Task.FromResult(1), TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<KoanHostContextException>())
            .Which.Failure.Should().Be(KoanHostContextException.FailureKind.MissingHost);
    }

    [Fact]
    public async Task AiPlaybook_Step_inside_JobContext_checkpoints_onto_JobRecord_and_replays_on_retry()
    {
        DurablePlaybookJobItem.Reset();

        var host = await KoanTestHost.Start(
            services =>
            {
                services.AddSingleton<IJobTypeContributor, DurablePlaybookJobContributor>();
                services.Configure<JobsOptions>(o =>
                {
                    o.PollInterval = TimeSpan.FromMilliseconds(20);
                    o.RetryBaseDelay = TimeSpan.FromMilliseconds(20);
                });
            },
            // The job's retry runs on the host's job worker.
            static host => host.WithWorkers(),
            ct: TestContext.Current.CancellationToken);

        try
        {
            var work = new DurablePlaybookJobItem();
            var handle = await work.Job.Submit("", TestContext.Current.CancellationToken);

            var outcome = await handle.Completion(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            outcome.Status.Should().Be(JobStatus.Completed, outcome.Error);

            DurablePlaybookJobItem.AiStepExecutions.Should().Be(1, "AiPlaybook.Step inside JobContext must replay from JobRecord.StepCheckpoints on retry");
            DurablePlaybookJobItem.SecondStepExecutions.Should().Be(2);

            var record = await host.Services.GetRequiredService<IJobLedger>().Get(handle.JobId, TestContext.Current.CancellationToken);
            record.Should().NotBeNull();
            record!.StepCheckpoints.Should().NotBeNull();
            record.StepCheckpoints!.Should().ContainKeys("ai-extract", "finalize");

            var saved = await DurablePlaybookJobItem.Get(work.Id, TestContext.Current.CancellationToken);
            saved.Should().NotBeNull();
            saved!.Summary.Should().Be("ORD-77:2:attempt-2");
        }
        finally
        {
            await host.DisposeAsync();
        }
    }
}
