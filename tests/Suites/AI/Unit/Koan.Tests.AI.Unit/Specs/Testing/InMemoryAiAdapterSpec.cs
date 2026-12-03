using System.ComponentModel.DataAnnotations;
using System.Text;
using Koan.AI;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Limits;
using Koan.AI.Testing;

namespace Koan.Tests.AI.Unit.Specs.Testing;

/// <summary>
/// The in-memory test adapter (<see cref="InMemoryAiAdapter"/>) honours every verb contract it implements: identity and
/// catalog, chat, stream, strict schema, native tool calls, embed, evaluate, rerank, imagine and edit. It is called
/// directly; connector adapters are proved by the AI family's conformance class on a real host.
/// </summary>
public sealed class InMemoryAiAdapterSpec
{
    public sealed record ShapeOutput(
        [property: Required] string Summary,
        [property: Range(0.0, 1.0)] double Confidence);

    private static InMemoryAiAdapter Adapter()
    {
        var builder = new InMemoryAiBuilder()
            .Stub(new ShapeOutput("Structured conformance summary", 0.94))
            .StubChatResponse(req =>
            {
                if (req.Tools is { Count: > 0 })
                {
                    return new AiChatResponse
                    {
                        Text = "",
                        Finish = AiFinishReason.ToolCalls,
                        ToolCalls = [new AiToolCall { Id = "call_1", Name = req.Tools[0].Name, ArgumentsJson = """{"city":"Seattle"}""" }],
                    };
                }

                return new AiChatResponse { Text = "Confirmed.", Finish = AiFinishReason.Stop };
            });

        return new InMemoryAiAdapter(builder);
    }

    [Fact]
    public async Task Exposes_valid_identity_and_a_model_catalog()
    {
        var adapter = Adapter();

        adapter.Id.Should().NotBeNullOrWhiteSpace();
        adapter.Name.Should().NotBeNullOrWhiteSpace();
        adapter.Type.Should().NotBeNullOrWhiteSpace();

        var snapshot = await new AiModelCatalog(adapter).Read(TestContext.Current.CancellationToken);
        snapshot.Models.Should().NotBeNull();
        snapshot.Authoritative.Should().Be((IAiProvider)adapter is IAiModelCatalog, "only a provider with a model route lists completely");
    }

    [Fact]
    public async Task Chat_answers_with_text_and_the_adapter_identity()
    {
        var adapter = Adapter();
        AiCapabilities.Of(adapter).Should().Contain(AiCapability.Chat);

        var response = await adapter.Chat(
            new AiChatRequest { Messages = [new AiMessage("user", "Reply with a short confirmation.")] },
            TestContext.Current.CancellationToken);

        response.Text.Should().NotBeNullOrWhiteSpace();
        response.AdapterId.Should().Be(adapter.Id);
    }

    [Fact]
    public async Task Stream_yields_non_empty_deltas()
    {
        var adapter = Adapter();
        var text = new StringBuilder();
        var count = 0;
        await foreach (var chunk in adapter.Stream(
                           new AiChatRequest { Messages = [new AiMessage("user", "Stream two words.")] },
                           TestContext.Current.CancellationToken))
        {
            count++;
            if (!string.IsNullOrEmpty(chunk.DeltaText)) text.Append(chunk.DeltaText);
        }

        count.Should().BeGreaterThan(0);
        text.ToString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_strict_schema_answer_parses_as_the_requested_shape()
    {
        var adapter = Adapter();
        if (adapter is not INativeSchema || !adapter.Ai.DefaultLimits.Constrains) return;

        var response = await adapter.Chat(
            new AiChatRequest
            {
                Messages = [new AiMessage("user", "Produce a structured summary.")],
                Options = new AiPromptOptions
                {
                    ResponseFormat = "json_schema",
                    ResponseSchema = AiShape<ShapeOutput>.Schema,
                    ResponseSchemaName = AiShape<ShapeOutput>.SchemaName,
                },
            },
            TestContext.Current.CancellationToken);

        AiShape<ShapeOutput>.TryParse(response.Text, out var parsed, out var errors)
            .Should().BeTrue($"schema parsing failed: {string.Join("; ", errors)}");
        parsed!.Summary.Should().NotBeNullOrWhiteSpace();
        parsed.Confidence.Should().BeInRange(0.0, 1.0);
    }

    [Fact]
    public async Task Supplied_tools_come_back_as_native_tool_calls()
    {
        var adapter = Adapter();
        if (adapter is not IToolCalls || !adapter.Ai.DefaultLimits.CallsTools) return;

        var response = await adapter.Chat(
            new AiChatRequest
            {
                Messages = [new AiMessage("user", "What is the weather in Seattle?")],
                Tools =
                [
                    new AiToolDefinition(
                        "lookup_weather",
                        "Look up current weather for a city",
                        """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""")
                ],
            },
            TestContext.Current.CancellationToken);

        response.ToolCalls.Should().NotBeNullOrEmpty();
        response.ToolCalls![0].Name.Should().Be("lookup_weather");
        response.ToolCalls[0].ArgumentsJson.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Embed_returns_aligned_non_zero_vectors()
    {
        var adapter = Adapter();
        AiCapabilities.Of(adapter).Should().Contain(AiCapability.Embed);

        var response = await adapter.Embed(
            new AiEmbeddingsRequest { Input = ["Koan framework greenfield runtime", "Vector embeddings conformance"] },
            TestContext.Current.CancellationToken);

        response.Dimension.Should().NotBeNull();
        response.Dimension!.Value.Should().BeGreaterThan(0);
        response.Vectors.Should().HaveCount(2);
        response.Vectors[0].Should().HaveCount(response.Dimension.Value);
        response.Vectors[1].Should().HaveCount(response.Dimension.Value);
        response.Vectors[0].Should().Contain(v => v != 0f);
    }

    [Fact]
    public async Task Evaluate_scores_a_matching_candidate_above_an_unrelated_one()
    {
        var adapter = Adapter();
        AiCapabilities.Of(adapter).Should().Contain(AiCapability.Evaluate);
        const string reference = "Koan uses PackageReference as architectural intent.";

        var match = await adapter.Evaluate(
            new EvaluateRequest { Reference = reference, Candidate = reference }, TestContext.Current.CancellationToken);
        var mismatch = await adapter.Evaluate(
            new EvaluateRequest { Reference = reference, Candidate = "Bananas grow in tropical rainforests." },
            TestContext.Current.CancellationToken);

        match.Score.Should().BeInRange(0.0, 1.0);
        mismatch.Score.Should().BeInRange(0.0, 1.0);
        match.Score.Should().BeGreaterThan(mismatch.Score);
    }

    [Fact]
    public async Task Rerank_orders_relevant_documents_first_and_respects_top_n()
    {
        var adapter = Adapter();
        AiCapabilities.Of(adapter).Should().Contain(AiCapability.Rerank);

        var response = await adapter.Rerank(
            new RerankRequest
            {
                Query = "in-process ONNX sentence embeddings",
                Documents =
                [
                    "Sourdough bread baking guide",
                    "In-process ONNX runtime sentence embeddings and reranking",
                    "Tropical fish aquarium maintenance",
                ],
                TopN = 2,
            },
            TestContext.Current.CancellationToken);

        response.Documents.Should().HaveCount(2);
        response.Documents[0].Score.Should().BeGreaterThanOrEqualTo(response.Documents[1].Score);
        response.Documents[0].Index.Should().Be(1);
    }

    [Fact]
    public async Task Imagine_returns_image_bytes()
    {
        var adapter = Adapter();
        AiCapabilities.Of(adapter).Should().Contain(AiCapability.Imagine);

        var response = await adapter.Imagine(
            new ImagineRequest { Prompt = "Minimalist geometric Koan emblem on dark background" },
            TestContext.Current.CancellationToken);

        response.Image.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Edit_returns_edited_image_bytes()
    {
        var adapter = Adapter();
        AiCapabilities.Of(adapter).Should().Contain(AiCapability.Edit);

        var response = await adapter.Edit(
            new EditRequest { Image = InMemoryAiAdapter.DefaultPngBytes, Instruction = "Increase contrast slightly" },
            TestContext.Current.CancellationToken);

        response.Image.Should().NotBeNullOrEmpty();
    }
}
