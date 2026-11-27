using System.ComponentModel.DataAnnotations;
using System.Text;
using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Testing;
using Xunit;

namespace Koan.Tests.AI.Unit.Conformance;

/// <summary>
/// Reusable behavioral conformance suite for Koan AI adapters. Concrete specs override
/// <see cref="CreateAdapter"/> and return an <see cref="IAiAdapter"/>; each conformance fact
/// verifies the implemented adapter contracts (<see cref="IChatAdapter"/>, <see cref="IEmbedAdapter"/>,
/// <see cref="IEvaluatorAdapter"/>, <see cref="IRerankAdapter"/>, <see cref="IImagineAdapter"/>,
/// <see cref="IEditAdapter"/>) and skips cleanly when a specific adapter does not implement a capability.
/// </summary>
[Trait("Category", "Unit")]
[Trait("Conformance", "AI")]
public abstract class AiAdapterConformanceSpecsBase
{
    public sealed record ConformanceShapeOutput(
        [property: Required] string Summary,
        [property: Range(0.0, 1.0)] double Confidence);

    protected abstract IAiAdapter CreateAdapter();

    protected virtual string? PreferredModel => null;

    [Fact]
    public async Task Adapter_exposes_valid_identity_and_model_catalog()
    {
        var adapter = CreateAdapter();

        adapter.Id.Should().NotBeNullOrWhiteSpace();
        adapter.Name.Should().NotBeNullOrWhiteSpace();
        adapter.Type.Should().NotBeNullOrWhiteSpace();

        var models = await adapter.ListModels();
        models.Should().NotBeNull();
    }

    [Fact]
    public async Task Chat_adapter_responds_with_text_and_adapter_identity()
    {
        if (CreateAdapter() is not IChatAdapter chat)
            return;

        chat.Capabilities.Should().Contain(AiCapability.Chat);

        var request = new AiChatRequest
        {
            Model = PreferredModel,
            Messages = [new AiMessage("user", "Reply with a short confirmation.")],
        };

        chat.CanServe(request).Should().BeTrue();
        var response = await chat.Chat(request);

        response.Should().NotBeNull();
        response.Text.Should().NotBeNullOrWhiteSpace();
        response.AdapterId.Should().Be(chat.Id);
    }

    [Fact]
    public async Task Chat_adapter_streams_non_empty_deltas()
    {
        if (CreateAdapter() is not IChatAdapter chat)
            return;

        var request = new AiChatRequest
        {
            Model = PreferredModel,
            Messages = [new AiMessage("user", "Stream two words.")],
        };

        var sb = new StringBuilder();
        var count = 0;
        await foreach (var chunk in chat.Stream(request))
        {
            count++;
            if (!string.IsNullOrEmpty(chunk.DeltaText))
            {
                sb.Append(chunk.DeltaText);
            }
        }

        count.Should().BeGreaterThan(0);
        sb.ToString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Chat_adapter_honors_strict_AiShape_ResponseSchema()
    {
        if (CreateAdapter() is not IChatAdapter chat || !chat.HasCapability(AiCapability.JsonSchema))
            return;

        var response = await chat.Chat(new AiChatRequest
        {
            Model = PreferredModel,
            Messages = [new AiMessage("user", "Produce a structured summary.")],
            Options = new AiPromptOptions
            {
                ResponseFormat = "json_schema",
                ResponseSchema = AiShape<ConformanceShapeOutput>.Schema,
                ResponseSchemaName = AiShape<ConformanceShapeOutput>.SchemaName,
            },
        });

        AiShape<ConformanceShapeOutput>.TryParse(response.Text, out var parsed, out var errors)
            .Should().BeTrue($"schema parsing failed: {string.Join("; ", errors)}");
        parsed.Should().NotBeNull();
        parsed!.Summary.Should().NotBeNullOrWhiteSpace();
        parsed.Confidence.Should().BeInRange(0.0, 1.0);
    }

    [Fact]
    public async Task Chat_adapter_surfaces_native_ToolCalls_when_tools_supplied()
    {
        if (CreateAdapter() is not IChatAdapter chat || !chat.HasCapability(AiCapability.Tools))
            return;

        var response = await chat.Chat(new AiChatRequest
        {
            Model = PreferredModel,
            Messages = [new AiMessage("user", "What is the weather in Seattle?")],
            Tools =
            [
                new AiToolDefinition(
                    "lookup_weather",
                    "Look up current weather for a city",
                    """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""")
            ],
        });

        response.ToolCalls.Should().NotBeNullOrEmpty();
        response.ToolCalls![0].Name.Should().Be("lookup_weather");
        response.ToolCalls[0].ArgumentsJson.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Embed_adapter_returns_aligned_non_zero_vectors()
    {
        if (CreateAdapter() is not IEmbedAdapter embed)
            return;

        embed.Capabilities.Should().Contain(AiCapability.Embed);

        var response = await embed.Embed(new AiEmbeddingsRequest
        {
            Model = PreferredModel,
            Input = ["Koan framework greenfield runtime", "Vector embeddings conformance"],
        });

        response.Dimension.Should().NotBeNull();
        response.Dimension!.Value.Should().BeGreaterThan(0);
        response.Vectors.Should().HaveCount(2);
        response.Vectors[0].Should().HaveCount(response.Dimension.Value);
        response.Vectors[1].Should().HaveCount(response.Dimension.Value);
        response.Vectors[0].Should().Contain(v => v != 0f);
    }

    [Fact]
    public async Task Evaluator_adapter_scores_matching_candidate_above_unrelated_candidate()
    {
        if (CreateAdapter() is not IEvaluatorAdapter evaluator)
            return;

        evaluator.Capabilities.Should().Contain(AiCapability.Evaluate);

        var match = await evaluator.Evaluate(new EvaluateRequest
        {
            Model = PreferredModel,
            Reference = "Koan uses PackageReference as architectural intent.",
            Candidate = "Koan uses PackageReference as architectural intent.",
        });

        var mismatch = await evaluator.Evaluate(new EvaluateRequest
        {
            Model = PreferredModel,
            Reference = "Koan uses PackageReference as architectural intent.",
            Candidate = "Bananas grow in tropical rainforests.",
        });

        match.Score.Should().BeInRange(0.0, 1.0);
        mismatch.Score.Should().BeInRange(0.0, 1.0);
        match.Score.Should().BeGreaterThan(mismatch.Score);
    }

    [Fact]
    public async Task Rerank_adapter_orders_relevant_documents_first_and_respects_TopN()
    {
        if (CreateAdapter() is not IRerankAdapter reranker)
            return;

        reranker.Capabilities.Should().Contain(AiCapability.Rerank);

        var response = await reranker.Rerank(new RerankRequest
        {
            Model = PreferredModel,
            Query = "in-process ONNX sentence embeddings",
            Documents =
            [
                "Sourdough bread baking guide",
                "In-process ONNX runtime sentence embeddings and reranking",
                "Tropical fish aquarium maintenance",
            ],
            TopN = 2,
        });

        response.Documents.Should().HaveCount(2);
        response.Documents[0].Score.Should().BeGreaterThanOrEqualTo(response.Documents[1].Score);
        response.Documents[0].Index.Should().Be(1);
    }

    [Fact]
    public async Task Imagine_adapter_returns_non_empty_image_bytes()
    {
        if (CreateAdapter() is not IImagineAdapter imagine)
            return;

        imagine.Capabilities.Should().Contain(AiCapability.Imagine);

        var response = await imagine.Imagine(new ImagineRequest
        {
            Model = PreferredModel,
            Prompt = "Minimalist geometric Koan emblem on dark background",
        });

        response.Image.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Edit_adapter_returns_edited_image_bytes()
    {
        if (CreateAdapter() is not IEditAdapter edit)
            return;

        edit.Capabilities.Should().Contain(AiCapability.Edit);

        var response = await edit.Edit(new EditRequest
        {
            Model = PreferredModel,
            Image = InMemoryAiAdapter.DefaultPngBytes,
            Instruction = "Increase contrast slightly",
        });

        response.Image.Should().NotBeNullOrEmpty();
    }
}

/// <summary>
/// Proves <see cref="InMemoryAiAdapter"/> satisfies every contract in <see cref="AiAdapterConformanceSpecsBase"/>.
/// </summary>
public sealed class InMemoryAiConformanceSpec : AiAdapterConformanceSpecsBase
{
    protected override IAiAdapter CreateAdapter()
    {
        var builder = new InMemoryAiBuilder()
            .Stub(new ConformanceShapeOutput("Structured conformance summary", 0.94))
            .StubChatResponse(req =>
            {
                if (req.Tools is { Count: > 0 })
                {
                    return new AiChatResponse
                    {
                        Text = "",
                        FinishReason = "tool_calls",
                        ToolCalls =
                        [
                            new AiToolCall
                            {
                                Id = "call_1",
                                Name = req.Tools[0].Name,
                                ArgumentsJson = """{"city":"Seattle"}""",
                            }
                        ],
                    };
                }

                return new AiChatResponse
                {
                    Text = "Confirmed.",
                    FinishReason = "stop",
                };
            });

        return new InMemoryAiAdapter(builder);
    }
}
