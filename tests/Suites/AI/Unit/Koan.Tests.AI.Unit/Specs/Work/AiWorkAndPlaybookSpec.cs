using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Work;

[Trait("Category", "Unit")]
public sealed class AiWorkAndPlaybookSpec : IDisposable
{
    private readonly IServiceProvider? _initialHost = AppHost.Current;

    public AiWorkAndPlaybookSpec()
    {
        AppHost.Current = null;
    }

    public void Dispose()
    {
        AppHost.Current = _initialHost;
    }

    public enum UrgencyLevel
    {
        Low,
        Normal,
        High
    }

    public sealed record CustomerMeta(
        [property: Description("Customer tier name")] string Tier);

    [Prompt("Extract structured triage details for the ticket.")]
    public sealed record TicketTriage : IValidatedAiOutput
    {
        [Description("Short one-line summary of the customer issue")]
        [MinLength(3)]
        public required string Summary { get; init; }

        [Description("Ticket urgency level")]
        public required UrgencyLevel Urgency { get; init; }

        [Range(1, 10)]
        public int SeverityScore { get; init; }

        public required CustomerMeta Customer { get; init; }

        public void Validate(ICollection<ValidationResult> results)
        {
            if (Summary.Contains("INVALID", StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new ValidationResult("Summary cannot contain INVALID.", [nameof(Summary)]));
            }
        }
    }

    public sealed record PosterModel(string Theme, string Venue);

    public sealed record TicketInput(string Text, string Reference);

    public sealed record TicketOutcome(string Summary, bool Escalated, bool PassedQuality);

    [Prompt("Triage summary must be concise, accurate, and grounded in the ticket.")]
    [AiEvaluator(PassAbove = 0.80, RejectBelow = 0.35)]
    public sealed class TriageQualityJudge : AiJudge;

    [Prompt("Create a minimalist retro poster for {Theme} at {Venue}")]
    [AiMedia(AspectRatio = "16:9", Model = "poster-gen")]
    public sealed class EventPosterArt : AiImage<PosterModel>;

    public sealed class SupportTriagePlaybook : AiPlaybook<TicketInput, TicketOutcome>
    {
        public static async Task<TicketOutcome> Run(TicketInput input, CancellationToken ct = default)
        {
            var triage = await Ai.Understand<TicketTriage>(input.Text, ct: ct);
            if (triage.Urgency == UrgencyLevel.High)
            {
                var verdict = await TriageQualityJudge.Judge(triage.Summary, input.Reference, ct);
                return new TicketOutcome(triage.Summary, Escalated: true, verdict.Passed);
            }

            return new TicketOutcome(triage.Summary, Escalated: false, PassedQuality: true);
        }
    }

    [Fact]
    public void AiShape_generates_strict_json_schema_with_descriptions_enums_and_nested_objects()
    {
        var descriptor = AiShape<TicketTriage>.Descriptor;
        var json = descriptor.Schema.GetRawText();

        descriptor.SchemaName.Should().Be(nameof(TicketTriage));
        descriptor.DefaultPrompt.Should().Be("Extract structured triage details for the ticket.");

        descriptor.Schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        var required = descriptor.Schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray();
        required.Should().Contain(["summary", "urgency", "severityScore", "customer"]);

        var props = descriptor.Schema.GetProperty("properties");
        props.GetProperty("summary").GetProperty("description").GetString().Should().Contain("Short one-line summary");
        props.GetProperty("severityScore").GetProperty("description").GetString().Should().Contain("Range: [1, 10].");
        props.GetProperty("customer").GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        json.Should().Contain("urgency");
    }

    [Fact]
    public async Task Understand_performs_one_shot_repair_retry_when_initial_output_fails_validation()
    {
        var calls = 0;
        AiChatRequest? repairRequest = null;

        var pipeline = new ScriptedPipeline(req =>
        {
            calls++;
            if (calls == 1)
            {
                // Fails Range(1, 10) and IValidatedAiOutput ("INVALID")
                return """{"summary":"INVALID draft","urgency":"High","severityScore":99,"customer":{"tier":"Gold"}}""";
            }

            repairRequest = req;
            return """{"summary":"Checkout timeout on payment","urgency":"High","severityScore":8,"customer":{"tier":"Gold"}}""";
        });

        using (Ai.With(pipeline))
        {
            var result = await Ai.Understand<TicketTriage>("Payment page timed out for Gold customer.");

            calls.Should().Be(2);
            result.Summary.Should().Be("Checkout timeout on payment");
            result.Urgency.Should().Be(UrgencyLevel.High);
            result.SeverityScore.Should().Be(8);
            result.Customer.Tier.Should().Be("Gold");

            repairRequest.Should().NotBeNull();
            repairRequest!.Messages.Should().Contain(m =>
                m.Role == "user" && m.Content.Contains("failed JSON/schema validation", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task Judge_and_Verify_produce_Passed_Uncertain_and_Rejected_dispositions()
    {
        double nextScore = 0.92;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddKoan();
        builder.Services.AddInMemoryAi(ai => ai.StubJudge(_ => (nextScore, $"score={nextScore:F2}")));

        using var host = builder.Build();
        await host.StartAsync();
        AppHost.Current = host.Services;

        try
        {
            var passed = await TriageQualityJudge.Judge("Checkout fails on card payment", "Card payment checkout failure");
            passed.Disposition.Should().Be(JudgeDisposition.Passed);
            passed.Passed.Should().BeTrue();
            passed.Rejected.Should().BeFalse();
            passed.Uncertain.Should().BeFalse();

            nextScore = 0.55;
            var uncertain = await "Some partial match".Verify(against: "Full specification", passAbove: 0.80, rejectBelow: 0.35);
            uncertain.Disposition.Should().Be(JudgeDisposition.Uncertain);
            uncertain.Uncertain.Should().BeTrue();

            nextScore = 0.15;
            var rejected = await "Completely unrelated".Verify(against: "Full specification");
            rejected.Disposition.Should().Be(JudgeDisposition.Rejected);
            rejected.Rejected.Should().BeTrue();
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task AiImage_Render_templates_prompt_and_forwards_aspect_ratio_dimensions()
    {
        var expectedBytes = new byte[] { 1, 2, 3, 4, 5 };
        string? capturedPrompt = null;
        int? capturedWidth = null;
        int? capturedHeight = null;
        string? capturedModel = null;

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddKoan();
        builder.Services.AddInMemoryAi(ai => ai.StubImage(req =>
        {
            capturedPrompt = req.Prompt;
            capturedWidth = req.Width;
            capturedHeight = req.Height;
            capturedModel = req.Model;
            return expectedBytes;
        }));

        using var host = builder.Build();
        await host.StartAsync();
        AppHost.Current = host.Services;

        try
        {
            var artifact = await EventPosterArt.Render(new PosterModel("Jazz Night", "Blue Note"));

            artifact.Data.Should().Equal(expectedBytes);
            artifact.ContentType.Should().Be("image/png");
            capturedPrompt.Should().Be("Create a minimalist retro poster for Jazz Night at Blue Note");
            capturedWidth.Should().Be(1344);
            capturedHeight.Should().Be(768);
            capturedModel.Should().Be("poster-gen");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task Playbook_branching_and_Ai_Traced_capture_step_by_step_receipt_and_compile_time_topology()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddKoan();
        builder.Services.AddInMemoryAi(ai => ai
            .Stub<TicketTriage>(input => input.Contains("urgent", StringComparison.OrdinalIgnoreCase)
                ? new TicketTriage
                {
                    Summary = "Database outage in eu-west",
                    Urgency = UrgencyLevel.High,
                    SeverityScore = 10,
                    Customer = new CustomerMeta("Enterprise")
                }
                : new TicketTriage
                {
                    Summary = "Button color feedback",
                    Urgency = UrgencyLevel.Low,
                    SeverityScore = 2,
                    Customer = new CustomerMeta("Free")
                })
            .StubJudge(0.95, "Grounded and concise."));

        var playbooks = KoanRegistry.GetAiPlaybooks(builder.Services);
        var descriptor = playbooks.Should().ContainSingle(p => p.PlaybookType == typeof(SupportTriagePlaybook)).Which;
        descriptor.InputType.Should().Be(typeof(TicketInput));
        descriptor.OutputType.Should().Be(typeof(TicketOutcome));
        descriptor.WorkTypes.Should().Contain(typeof(TriageQualityJudge));
        descriptor.UnderstandTypes.Should().Contain(typeof(TicketTriage));

        using var host = builder.Build();
        await host.StartAsync();
        AppHost.Current = host.Services;

        try
        {
            var tracedHigh = await Ai.Traced(() =>
                SupportTriagePlaybook.Run(new TicketInput("urgent database outage", "EU-west database outage")));

            tracedHigh.Value.Escalated.Should().BeTrue();
            tracedHigh.Value.PassedQuality.Should().BeTrue();
            tracedHigh.Receipt.Steps.Should().HaveCount(2);
            tracedHigh.Receipt.Steps.Select(static s => (s.Name, s.Kind)).Should().ContainInOrder(
                ($"Understand<{nameof(TicketTriage)}>", "Chat"), ("Judge", "Evaluate"));
            tracedHigh.Receipt.TokensIn.Should().BeGreaterThan(0);
            tracedHigh.Receipt.TokensOut.Should().BeGreaterThan(0);

            var tracedLow = await AiPlaybook.RunTraced(ct =>
                SupportTriagePlaybook.Run(new TicketInput("minor cosmetic tweak", "cosmetic feedback"), ct));

            tracedLow.Value.Escalated.Should().BeFalse();
            tracedLow.Receipt.Steps.Should().ContainSingle();
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private sealed class ScriptedPipeline(Func<AiChatRequest, string> responder) : IAiPipeline
    {
        public Task<AiChatResponse> Prompt(AiChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiChatResponse
            {
                Text = responder(request),
                Model = "scripted",
                AdapterId = "scripted",
                TokensIn = 12,
                TokensOut = 18
            });

        public Task<string> Prompt(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default)
            => Task.FromResult(responder(new AiChatRequest { Messages = [new AiMessage("user", message)], Model = model, Options = opts }));

        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield return new AiChatChunk { DeltaText = responder(request), Index = 0, Model = "scripted" };
        }

        public async IAsyncEnumerable<AiChatChunk> Stream(string message, string? model = null, AiPromptOptions? opts = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield return new AiChatChunk { DeltaText = responder(new AiChatRequest { Messages = [new AiMessage("user", message)] }), Index = 0, Model = "scripted" };
        }

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
