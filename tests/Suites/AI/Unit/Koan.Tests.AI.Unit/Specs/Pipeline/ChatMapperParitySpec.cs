using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AwesomeAssertions;
using Koan.AI.Contracts.Models;
using Koan.AI.Pipeline;
using Microsoft.Extensions.AI;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Pipeline;

public sealed class ChatMapperParitySpec
{
    [Fact]
    public void ChatResponseMapper_round_trips_AdapterId_on_non_streaming_responses()
    {
        var aiResponse = new AiChatResponse
        {
            Text = "All clear.",
            Model = "llama3.2",
            Finish = AiFinishReason.Stop,
            AdapterId = "ollama",
            TokensIn = 12,
            TokensOut = 5
        };

        var meaiResponse = ChatResponseMapper.FromAiChatResponse(aiResponse);

        meaiResponse.ResponseId.Should().Be("ollama");
        meaiResponse.AdditionalProperties.Should().NotBeNull();
        meaiResponse.AdditionalProperties!["koan:ai:adapter-id"].Should().Be("ollama");

        // Even if downstream middleware overwrites ResponseId, AdditionalProperties preserves AdapterId.
        meaiResponse.ResponseId = "provider-msg-99";
        var roundTripped = ChatResponseMapper.ToAiChatResponse(meaiResponse);

        roundTripped.AdapterId.Should().Be("ollama");
        roundTripped.Text.Should().Be("All clear.");
        roundTripped.Model.Should().Be("llama3.2");
    }

    [Fact]
    public void ChatResponseMapper_falls_back_to_ResponseId_when_adapter_property_absent()
    {
        var meaiResponse = new ChatResponse(new ChatMessage(ChatRole.Assistant, "Fallback"))
        {
            ResponseId = "lmstudio"
        };

        var mapped = ChatResponseMapper.ToAiChatResponse(meaiResponse);

        mapped.AdapterId.Should().Be("lmstudio");
    }

    [Fact]
    public void ChatResponseMapper_maps_tool_call_with_correct_CallId_and_omits_empty_TextContent()
    {
        var aiResponse = new AiChatResponse
        {
            Text = "",
            AdapterId = "llamacpp",
            ToolCalls =
            [
                new AiToolCall
                {
                    Id = "call_123",
                    Name = "get_weather",
                    ArgumentsJson = """{"city":"Paris"}"""
                }
            ]
        };

        var meaiResponse = ChatResponseMapper.FromAiChatResponse(aiResponse);
        var assistantMessage = meaiResponse.Messages.Should().ContainSingle().Subject;

        assistantMessage.Contents.OfType<TextContent>().Should().BeEmpty();
        var call = assistantMessage.Contents.OfType<FunctionCallContent>().Should().ContainSingle().Subject;
        call.CallId.Should().Be("call_123");
        call.Name.Should().Be("get_weather");
        call.Arguments.Should().ContainKey("city");

        var roundTripped = ChatResponseMapper.ToAiChatResponse(meaiResponse);
        var roundTrippedCall = roundTripped.ToolCalls.Should().ContainSingle().Subject;
        roundTrippedCall.Id.Should().Be("call_123");
        roundTrippedCall.Name.Should().Be("get_weather");
    }

    [Fact]
    public void ChatResponseMapper_ParseArguments_returns_fresh_dictionary_per_call()
    {
        var first = ChatResponseMapper.ParseArguments(null);
        first["injected"] = "mutated";

        var second = ChatResponseMapper.ParseArguments(null);
        second.Should().BeEmpty();
    }

    [Fact]
    public void ChatOptionsMapper_round_trips_Tools_and_maps_json_object_ResponseFormat()
    {
        const string schemaJson = """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""";
        var request = new AiChatRequest
        {
            Model = "qwen3",
            Messages = [new AiMessage("user", "Weather in Paris?")],
            Options = new AiPromptOptions
            {
                ResponseFormat = "json_object",
                Temperature = 0.2
            },
            Tools =
            [
                new AiToolDefinition("get_weather", "Lookup current weather for a city", schemaJson)
            ]
        };

        var meaiOptions = ChatOptionsMapper.CreateChatOptions(request);

        meaiOptions.ResponseFormat.Should().Be(ChatResponseFormat.Json);
        var declaration = meaiOptions.Tools.Should().ContainSingle().Which.Should().BeAssignableTo<AIFunctionDeclaration>().Subject;
        declaration.Name.Should().Be("get_weather");
        declaration.Description.Should().Be("Lookup current weather for a city");
        declaration.JsonSchema.GetProperty("type").GetString().Should().Be("object");

        // Exercise ExtractTools directly without PipelineMetadata short-circuiting.
        var strippedOptions = new ChatOptions
        {
            ModelId = meaiOptions.ModelId,
            ResponseFormat = meaiOptions.ResponseFormat,
            Temperature = meaiOptions.Temperature,
            Tools = meaiOptions.Tools
        };

        var roundTripped = ChatOptionsMapper.CreateChatRequest(
            [new ChatMessage(ChatRole.User, "Weather in Paris?")],
            strippedOptions);

        roundTripped.Options!.ResponseFormat.Should().Be("json");
        var tool = roundTripped.Tools.Should().ContainSingle().Subject;
        tool.Name.Should().Be("get_weather");
        tool.Description.Should().Be("Lookup current weather for a city");
        using var doc = JsonDocument.Parse(tool.ParametersSchema!);
        doc.RootElement.GetProperty("required")[0].GetString().Should().Be("city");
    }

    [Fact]
    public void ChatMessageMapper_preserves_FunctionCallContent_and_FunctionResultContent_across_tool_loop()
    {
        var toolPayload = new Dictionary<string, object?> { ["tempC"] = 22, ["condition"] = "sunny" };
        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "What is the weather in Paris?"),
            new(ChatRole.Assistant, [
                new FunctionCallContent(
                    callId: "call_123",
                    name: "get_weather",
                    arguments: new Dictionary<string, object?> { ["city"] = "Paris" })
            ]),
            new(ChatRole.Tool, [
                new FunctionResultContent(callId: "call_123", result: toolPayload)
            ])
        };

        var aiMessages = ChatMessageMapper.ToAiMessages(messages);

        aiMessages.Should().HaveCount(3);
        aiMessages[1].Role.Should().Be("assistant");
        aiMessages[1].Parts.Should().Contain(p => p.Type == "tool-call");

        aiMessages[2].Role.Should().Be("tool");
        aiMessages[2].ToolCallId.Should().Be("call_123");
        aiMessages[2].Content.Should().Contain("sunny");

        var roundTripped = ChatMessageMapper.ToChatMessages(aiMessages);

        roundTripped.Should().HaveCount(3);
        var restoredCall = roundTripped[1].Contents.OfType<FunctionCallContent>().Should().ContainSingle().Subject;
        restoredCall.CallId.Should().Be("call_123");
        restoredCall.Name.Should().Be("get_weather");

        var restoredResult = roundTripped[2].Contents.OfType<FunctionResultContent>().Should().ContainSingle().Subject;
        restoredResult.CallId.Should().Be("call_123");
        restoredResult.Result.Should().NotBeNull();
    }
}
