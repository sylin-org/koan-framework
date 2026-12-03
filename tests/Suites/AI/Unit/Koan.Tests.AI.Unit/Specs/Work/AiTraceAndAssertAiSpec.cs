using System.ComponentModel;
using AwesomeAssertions;
using Koan.AI;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using Xunit.Sdk;

namespace Koan.Tests.AI.Unit.Specs.Work;

[Trait("Category", "Unit")]
public sealed class AiTraceAndAssertAiSpec : IDisposable
{
    private readonly IServiceProvider? _initialHost = AppHost.Current;

    public AiTraceAndAssertAiSpec()
    {
        AppHost.Current = null;
    }

    public void Dispose()
    {
        AppHost.Current = _initialHost;
    }

    public sealed record IncidentBrief(
        [property: Description("One-line incident summary")] string Summary,
        [property: Description("Severity level")] string Severity);

    [Fact]
    public async Task StreamTrace_emits_live_step_started_step_completed_and_completed_events()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddKoan();
        builder.Services.AddInMemoryAi(ai => ai
            .Stub<IncidentBrief>(_ => new IncidentBrief("EU payment gateway timeout", "High"))
            .StubJudge(0.94, "Grounded in incident report."));

        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        AppHost.Current = host.Services;

        try
        {
            var events = new List<AiTraceEvent>();
            await foreach (var evt in Ai.StreamTrace(async ct =>
            {
                var brief = await Ai.Understand<IncidentBrief>("EU payment gateway returned 504s.", ct: ct);
                var verdict = await brief.Summary.Verify("EU payment gateway returned 504s.", ct: ct);
                return new { brief, verdict };
            }, TestContext.Current.CancellationToken))
            {
                events.Add(evt);
            }

            events.Should().HaveCount(5);
            events.Select(static e => e.Type).Should().Equal(
                "step.started",
                "step.completed",
                "step.started",
                "step.completed",
                "completed");

            events[0].Step.Should().NotBeNull();
            events[0].Step!.Name.Should().Be($"Understand<{nameof(IncidentBrief)}>");
            events[0].Step!.Kind.Should().Be("Chat");
            events[1].Step.Should().NotBeNull();
            events[1].Step!.Name.Should().Be($"Understand<{nameof(IncidentBrief)}>");
            events[1].Step!.Kind.Should().Be("Chat");

            events[2].Step!.Kind.Should().Be("Evaluate");
            events[3].Step!.Kind.Should().Be("Evaluate");

            var completed = events[4];
            completed.Result.Should().NotBeNull();
            completed.Receipt.Should().NotBeNull();
            completed.Receipt!.Steps.Should().HaveCount(2);
            completed.Receipt.TokensIn.Should().BeGreaterThan(0);
            completed.Receipt.TokensOut.Should().BeGreaterThan(0);
        }
        finally
        {
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task StreamTrace_emits_error_event_when_operation_throws()
    {
        var events = new List<AiTraceEvent>();
        await foreach (var evt in Ai.StreamTrace<string>(_ => throw new InvalidOperationException("boom"), TestContext.Current.CancellationToken))
        {
            events.Add(evt);
        }

        var errorEvt = events.Should().ContainSingle().Which;
        errorEvt.Type.Should().Be("error");
        errorEvt.Error.Should().Be("boom");
        errorEvt.Receipt.Should().NotBeNull();
    }

    [Fact]
    public void AssertAi_Passed_validates_disposition_and_minimum_confidence()
    {
        var passed = new JudgeVerdict(JudgeDisposition.Passed, 0.92, "Grounded", "stub");
        AssertAi.Passed(passed);
        AssertAi.Passed(passed, minConfidence: 0.90);

        var belowMin = () => AssertAi.Passed(passed, minConfidence: 0.95);
        belowMin.Should().Throw<FailException>()
            .WithMessage("*confidence >= 0.950*");

        var uncertain = new JudgeVerdict(JudgeDisposition.Uncertain, 0.55, "Ambiguous", "stub");
        var onUncertain = () => AssertAi.Passed(uncertain);
        onUncertain.Should().Throw<FailException>()
            .WithMessage("*Passed*Uncertain*");

        var rejected = new JudgeVerdict(JudgeDisposition.Rejected, 0.10, "Hallucinated", "stub");
        var onRejected = () => AssertAi.Passed(rejected);
        onRejected.Should().Throw<FailException>()
            .WithMessage("*Passed*Rejected*");
    }

    [Fact]
    public void AssertAi_WithinBudget_enforces_steps_tokens_and_latency_bounds()
    {
        var steps = new[]
        {
            new AiStepReceipt("Step1", "Understand<Brief>", "stub", "stub-1", 40, 20, TimeSpan.FromMilliseconds(25)),
            new AiStepReceipt("Step2", "Evaluate", "stub", "eval-1", 30, 10, TimeSpan.FromMilliseconds(35))
        };
        var receipt = new AiReceipt(
            Provider: "stub",
            Model: "stub-1",
            TokensIn: 70,
            TokensOut: 30,
            Latency: TimeSpan.FromMilliseconds(60),
            Steps: steps);
        var traced = new AiTraced<string>("ok", receipt);

        AssertAi.WithinBudget(traced, maxSteps: 2, maxTokens: 100, maxLatency: TimeSpan.FromMilliseconds(100));

        var overSteps = () => AssertAi.WithinBudget(traced, maxSteps: 1);
        overSteps.Should().Throw<FailException>()
            .WithMessage("*steps=2 exceeded maxSteps=1*");

        var overTokens = () => AssertAi.WithinBudget(traced, maxTokens: 99);
        overTokens.Should().Throw<FailException>()
            .WithMessage("*tokens=100*exceeded maxTokens=99*");

        var overLatency = () => AssertAi.WithinBudget(traced, maxLatency: TimeSpan.FromMilliseconds(50));
        overLatency.Should().Throw<FailException>()
            .WithMessage("*exceeded maxLatency=50.0ms*");
    }
}
