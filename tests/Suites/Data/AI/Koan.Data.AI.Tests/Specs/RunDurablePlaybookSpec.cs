using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.AI;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Observability;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.AI.Tests.Specs;

[Collection(nameof(DataAiHostLifecycleCollection))]
public sealed class RunDurablePlaybookSpec : IAsyncLifetime
{
    private IntegrationHost? _host;
    private IServiceProvider? _prevHost;

    public sealed record StepOnePayload(string Category, List<string> Tags);
    public sealed record PlaybookFinalOutput(string Category, List<string> Tags, string Verdict);

    public async ValueTask InitializeAsync()
    {
        _prevHost = AppHost.Current;

        _host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting("Koan:Data:AI:EmbeddingWorker:Enabled", "false")
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddInMemoryAi(ai => ai.StubChat(_ => "ok"));
                services.AddSingleton<IJobTypeContributor, PlaybookJobStepContributor>();
                services.Configure<JobsOptions>(o =>
                {
                    o.PollInterval = TimeSpan.FromMilliseconds(20);
                    o.RetryBaseDelay = TimeSpan.FromMilliseconds(20);
                });
            })
            .StartAsync();

        AppHost.Current = _host.Services;
    }

    public async ValueTask DisposeAsync()
    {
        AppHost.Current = _prevHost;
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Fact]
    public async Task RunDurable_persists_PlaybookRunRecord_resumes_after_failure_and_returns_cached_output_when_completed()
    {
        var store = _host!.Services.GetService<IDurablePlaybookRunStore>();
        store.Should().BeOfType<EntityDurablePlaybookRunStore>();

        var runId = $"durable-run-{Guid.NewGuid():N}";
        var step1Runs = 0;
        var step2Runs = 0;
        var shouldFailStep2 = true;

        Task<PlaybookFinalOutput> ExecuteRun(CancellationToken ct) =>
            AiPlaybook.RunDurable(runId, async token =>
            {
                var step1 = await AiPlaybook.Step("classify", _ =>
                {
                    Interlocked.Increment(ref step1Runs);
                    return Task.FromResult(new StepOnePayload("Billing", ["eu-west", "timeout"]));
                }, token);

                var verdict = await AiPlaybook.Step("escalate", _ =>
                {
                    Interlocked.Increment(ref step2Runs);
                    if (shouldFailStep2)
                    {
                        throw new InvalidOperationException("Escalation webhook failed");
                    }

                    return Task.FromResult("escalated-tier-2");
                }, token);

                return new PlaybookFinalOutput(step1.Category, step1.Tags, verdict);
            }, ct);

        // Attempt 1: Step 1 checkpoints to PlaybookRunRecord; Step 2 fails.
        var firstAttempt = () => ExecuteRun(TestContext.Current.CancellationToken);
        await firstAttempt.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Escalation webhook failed*");

        step1Runs.Should().Be(1);
        step2Runs.Should().Be(1);

        var failedRecord = await PlaybookRunRecord.Get(runId, TestContext.Current.CancellationToken);
        failedRecord.Should().NotBeNull();
        failedRecord!.Status.Should().Be(PlaybookRunStatus.Failed);
        failedRecord.LastError.Should().Contain("Escalation webhook failed");
        failedRecord.OutputJson.Should().BeNull();
        failedRecord.ExpiresAt.Should().NotBeNull();
        failedRecord.StepCheckpoints.Should().NotBeNull();
        failedRecord.StepCheckpoints!.Should().ContainKey("classify");
        failedRecord.StepCheckpoints.Should().NotContainKey("escalate");

        // Attempt 2: Step 1 is skipped (replayed from PlaybookRunRecord), Step 2 executes and completes.
        shouldFailStep2 = false;
        var secondResult = await ExecuteRun(TestContext.Current.CancellationToken);
        secondResult.Should().BeEquivalentTo(new PlaybookFinalOutput("Billing", ["eu-west", "timeout"], "escalated-tier-2"));

        step1Runs.Should().Be(1);
        step2Runs.Should().Be(2);

        var completedRecord = await PlaybookRunRecord.Get(runId, TestContext.Current.CancellationToken);
        completedRecord.Should().NotBeNull();
        completedRecord!.Status.Should().Be(PlaybookRunStatus.Completed);
        completedRecord.LastError.Should().BeNull();
        completedRecord.OutputJson.Should().NotBeNullOrWhiteSpace();
        completedRecord.StepCheckpoints!.Should().ContainKeys("classify", "escalate");

        // Attempt 3: completed run returns cached output immediately with 0 step executions.
        var thirdResult = await ExecuteRun(TestContext.Current.CancellationToken);
        thirdResult.Should().BeEquivalentTo(secondResult);
        step1Runs.Should().Be(1);
        step2Runs.Should().Be(2);
    }

    [Fact]
    public async Task AiPlaybook_Step_inside_IKoanJob_checkpoints_to_JobRecord_without_double_progress_writes()
    {
        PlaybookBackedJob.Reset();

        var work = new PlaybookBackedJob();
        var handle = await work.Job.Submit("", TestContext.Current.CancellationToken);

        var outcome = await handle.Completion(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        outcome.Status.Should().Be(JobStatus.Completed, outcome.Error);

        PlaybookBackedJob.Step1Runs.Should().Be(1);
        PlaybookBackedJob.Step2Runs.Should().Be(2);

        var saved = await PlaybookBackedJob.Get(work.Id, TestContext.Current.CancellationToken);
        saved.Should().NotBeNull();
        saved!.OutputSummary.Should().Be("Billing:2:ok");
    }

    [Storage(Name = "PlaybookBackedJobs")]
    public sealed class PlaybookBackedJob : Entity, IKoanJob<PlaybookBackedJob>
    {
        public static int Step1Runs;
        public static int Step2Runs;

        public string OutputSummary { get; set; } = "";

        public static void Reset()
        {
            Step1Runs = 0;
            Step2Runs = 0;
        }

        public static async Task Execute(PlaybookBackedJob job, JobContext ctx, CancellationToken ct)
        {
            var payload = await AiPlaybook.Step("ai-classify", _ =>
            {
                Interlocked.Increment(ref Step1Runs);
                return Task.FromResult(new StepOnePayload("Billing", ["eu-west", "timeout"]));
            }, ct);

            var verdict = await AiPlaybook.Step("ai-finalize", _ =>
            {
                Interlocked.Increment(ref Step2Runs);
                if (ctx.State.Attempt == 1)
                {
                    throw new InvalidOperationException("Transient AI downstream error");
                }

                return Task.FromResult("ok");
            }, ct);

            job.OutputSummary = $"{payload.Category}:{payload.Tags.Count}:{verdict}";
        }
    }

    private sealed class PlaybookJobStepContributor : IJobTypeContributor
    {
        public IEnumerable<Type> GetWorkTypes(IServiceProvider services)
        {
            yield return typeof(PlaybookBackedJob);
        }
    }
}
