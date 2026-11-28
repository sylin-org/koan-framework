#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Json;
using Koan.Core.Observability;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Jobs.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Jobs.Tests;

public sealed class DurableStepCheckpointingSpec
{
    public sealed record OrderSnapshot(string OrderNumber, List<string> Lines, decimal Total);

    [JobAction("", MaxAttempts = 3)]
    public sealed class ThreeStepCheckpointedJob : Entity, IKoanJob<ThreeStepCheckpointedJob>
    {
        public static int Step1Executions;
        public static int Step2Executions;
        public static int NonDurableExecutions;
        public static int Step3Executions;

        public string ReplayedOrderNumber { get; set; } = "";
        public int ReplayedLineCount { get; set; }
        public decimal ReplayedTotal { get; set; }
        public string FinalReceipt { get; set; } = "";
        public int NonDurableObservedCount { get; set; }

        public static void Reset()
        {
            Step1Executions = 0;
            Step2Executions = 0;
            NonDurableExecutions = 0;
            Step3Executions = 0;
        }

        public static async Task Execute(ThreeStepCheckpointedJob job, JobContext ctx, CancellationToken ct)
        {
            var snapshot = await ctx.Step("load-order", _ =>
            {
                Interlocked.Increment(ref Step1Executions);
                return Task.FromResult(new OrderSnapshot("ORD-404", ["sku-a", "sku-b"], 149.95m));
            }, ct);

            await ctx.Step("audit-log", _ =>
            {
                Interlocked.Increment(ref Step2Executions);
                return Task.CompletedTask;
            }, ct);

            var probe = await ctx.Step("ephemeral-probe", _ =>
            {
                var count = Interlocked.Increment(ref NonDurableExecutions);
                return Task.FromResult(count);
            }, durable: false, ct);

            var receipt = await ctx.Step("submit-downstream", _ =>
            {
                var call = Interlocked.Increment(ref Step3Executions);
                if (ctx.State.Attempt == 1)
                {
                    throw new InvalidOperationException("Transient downstream 503");
                }

                return Task.FromResult($"receipt-{snapshot.OrderNumber}-{call}");
            }, ct);

            job.ReplayedOrderNumber = snapshot.OrderNumber;
            job.ReplayedLineCount = snapshot.Lines.Count;
            job.ReplayedTotal = snapshot.Total;
            job.NonDurableObservedCount = probe;
            job.FinalReceipt = receipt;
        }
    }

    [JobAction("", MaxAttempts = 3)]
    public sealed class BridgedCheckpointJob : Entity, IKoanJob<BridgedCheckpointJob>
    {
        public static int BridgedStepExecutions;
        public static int GateStepExecutions;
        public static string? ProgressMessageAfterBridgeStep;

        public string BridgedSummary { get; set; } = "";

        public static void Reset()
        {
            BridgedStepExecutions = 0;
            GateStepExecutions = 0;
            ProgressMessageAfterBridgeStep = null;
        }

        public static async Task Execute(BridgedCheckpointJob job, JobContext ctx, CancellationToken ct)
        {
            var sink = AmbientStepBridge.CurrentWorkProgress as IDurableStepCheckpointSink
                ?? throw new InvalidOperationException("Expected JobContext work sink to implement IDurableStepCheckpointSink.");

            OrderSnapshot? snapshot;
            if (sink.TryGetCheckpoint("ai-extract", out var cachedJson, out var isVoid) && !isVoid && cachedJson is not null)
            {
                snapshot = JsonSerializer.Deserialize<OrderSnapshot>(cachedJson, KoanJson.WireOptions);
            }
            else
            {
                await AmbientStepBridge.CurrentWorkProgress!.OnStepStartedAsync("ai-extract", ct);
                Interlocked.Increment(ref BridgedStepExecutions);
                snapshot = new OrderSnapshot("AI-900", ["line-1"], 88.50m);
                var json = JsonSerializer.Serialize(snapshot, KoanJson.WireOptions);
                await sink.SaveCheckpointAsync("ai-extract", json, isVoid: false, TimeSpan.FromMilliseconds(12), ct);
                var ledger = ctx.Services.GetRequiredService<IJobLedger>();
                ProgressMessageAfterBridgeStep = (await ledger.Get(ctx.JobId, ct))?.ProgressMessage;
            }

            await ctx.Step("publish", _ =>
            {
                Interlocked.Increment(ref GateStepExecutions);
                if (ctx.State.Attempt == 1)
                {
                    throw new InvalidOperationException("Publish transient error");
                }

                return Task.CompletedTask;
            }, ct);

            job.BridgedSummary = $"{snapshot!.OrderNumber}:{snapshot.Total}";
        }
    }

    private sealed class DurableCheckpointContributor : IJobTypeContributor
    {
        public IEnumerable<Type> GetWorkTypes(IServiceProvider services)
        {
            yield return typeof(ThreeStepCheckpointedJob);
            yield return typeof(BridgedCheckpointJob);
        }
    }

    private sealed class RecordingAiSink : IAiStepTraceSink
    {
        public List<(string Phase, string Name, TimeSpan Elapsed)> Events { get; } = [];

        public void OnStepStarted(string name, string kind)
            => Events.Add(("started", name, TimeSpan.Zero));

        public void OnStepCompleted(string name, string kind, TimeSpan elapsed, string? note = null)
            => Events.Add(("completed", name, elapsed));
    }

    [Fact]
    public async Task JobContext_Step_replays_persisted_DTO_checkpoints_across_retry_and_reruns_nondurable_steps()
    {
        ThreeStepCheckpointedJob.Reset();
        var aiSink = new RecordingAiSink();

        await using var host = await JobsHarness.StartInMemoryAsync(
            o => o.RetryBaseDelay = TimeSpan.FromSeconds(5),
            services => services.AddSingleton<IJobTypeContributor, DurableCheckpointContributor>());

        using var traceScope = AmbientStepBridge.BeginAiTraceScope(aiSink);

        var work = new ThreeStepCheckpointedJob();
        var handle = await work.Job.Submit("", CancellationToken.None);

        // Attempt 1: Steps 1 & 2 + ephemeral probe succeed; Step 3 throws -> queued for retry.
        await host.Drain(CancellationToken.None);

        var afterAttempt1 = await host.Ledger.Get(handle.JobId, CancellationToken.None);
        afterAttempt1.Should().NotBeNull();
        afterAttempt1!.Status.Should().Be(JobStatus.Queued);
        afterAttempt1.Attempt.Should().Be(1);
        afterAttempt1.StepCheckpoints.Should().NotBeNull();
        afterAttempt1.StepCheckpoints!.Should().ContainKey("load-order");
        afterAttempt1.StepCheckpoints.Should().ContainKey("audit-log");
        afterAttempt1.StepCheckpoints["audit-log"].IsVoid.Should().BeTrue();
        afterAttempt1.StepCheckpoints.Should().NotContainKey("ephemeral-probe");
        afterAttempt1.StepCheckpoints.Should().NotContainKey("submit-downstream");

        ThreeStepCheckpointedJob.Step1Executions.Should().Be(1);
        ThreeStepCheckpointedJob.Step2Executions.Should().Be(1);
        ThreeStepCheckpointedJob.NonDurableExecutions.Should().Be(1);
        ThreeStepCheckpointedJob.Step3Executions.Should().Be(1);

        aiSink.Events.Clear();

        // Attempt 2: advance past RetryBaseDelay and drain -> Steps 1 & 2 replay (0 executions), ephemeral re-runs, Step 3 succeeds.
        host.Advance(TimeSpan.FromSeconds(10));
        await host.Drain(CancellationToken.None);

        var afterAttempt2 = await host.Ledger.Get(handle.JobId, CancellationToken.None);
        afterAttempt2.Should().NotBeNull();
        afterAttempt2!.Status.Should().Be(JobStatus.Completed);
        afterAttempt2.Attempt.Should().Be(2);
        afterAttempt2.StepCheckpoints!.Should().ContainKeys("load-order", "audit-log", "submit-downstream");
        afterAttempt2.StepCheckpoints.Should().NotContainKey("ephemeral-probe");

        ThreeStepCheckpointedJob.Step1Executions.Should().Be(1, "Step 1 must replay from checkpoint without re-executing");
        ThreeStepCheckpointedJob.Step2Executions.Should().Be(1, "Step 2 void checkpoint must replay without re-executing");
        ThreeStepCheckpointedJob.NonDurableExecutions.Should().Be(2, "durable: false step must re-run on every attempt");
        ThreeStepCheckpointedJob.Step3Executions.Should().Be(2, "Step 3 threw on Attempt 1 so it must re-run on Attempt 2");

        var saved = await ThreeStepCheckpointedJob.Get(work.Id, CancellationToken.None);
        saved.Should().NotBeNull();
        saved!.ReplayedOrderNumber.Should().Be("ORD-404");
        saved.ReplayedLineCount.Should().Be(2);
        saved.ReplayedTotal.Should().Be(149.95m);
        saved.NonDurableObservedCount.Should().Be(2);
        saved.FinalReceipt.Should().Be("receipt-ORD-404-2");

        aiSink.Events.Should().Contain(e => e.Phase == "completed" && e.Name == "load-order" && e.Elapsed == TimeSpan.Zero);
        aiSink.Events.Should().Contain(e => e.Phase == "completed" && e.Name == "audit-log" && e.Elapsed == TimeSpan.Zero);
    }

    [Fact]
    public async Task AmbientStepBridge_checkpoint_sink_inside_JobContext_persists_onto_JobRecord_and_replays_on_retry()
    {
        BridgedCheckpointJob.Reset();

        await using var host = await JobsHarness.StartInMemoryAsync(
            o => o.RetryBaseDelay = TimeSpan.FromSeconds(5),
            services => services.AddSingleton<IJobTypeContributor, DurableCheckpointContributor>());

        var work = new BridgedCheckpointJob();
        var handle = await work.Job.Submit("", CancellationToken.None);

        await host.Drain(CancellationToken.None);

        var afterAttempt1 = await host.Ledger.Get(handle.JobId, CancellationToken.None);
        afterAttempt1.Should().NotBeNull();
        afterAttempt1!.Status.Should().Be(JobStatus.Queued);
        afterAttempt1.StepCheckpoints.Should().ContainKey("ai-extract");
        BridgedCheckpointJob.ProgressMessageAfterBridgeStep.Should().Contain("Completed step 1: ai-extract");
        afterAttempt1.ProgressMessage.Should().Contain("Running step 2: publish");
        BridgedCheckpointJob.BridgedStepExecutions.Should().Be(1);
        BridgedCheckpointJob.GateStepExecutions.Should().Be(1);

        host.Advance(TimeSpan.FromSeconds(10));
        await host.Drain(CancellationToken.None);

        var afterAttempt2 = await host.Ledger.Get(handle.JobId, CancellationToken.None);
        afterAttempt2!.Status.Should().Be(JobStatus.Completed);
        afterAttempt2.ProgressMessage.Should().Contain("Completed step 2: publish");
        BridgedCheckpointJob.BridgedStepExecutions.Should().Be(1);
        BridgedCheckpointJob.GateStepExecutions.Should().Be(2);

        var saved = await BridgedCheckpointJob.Get(work.Id, CancellationToken.None);
        saved!.BridgedSummary.Should().Be("AI-900:88.50");
    }
}
