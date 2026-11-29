using System.Text.Json;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// Native structured output (<c>output_config.format</c>) on the Messages wire, read back from a real loopback socket:
/// no synthetic tool, no forced <c>tool_choice</c>, the JSON read from text content, and refusal / truncation as a
/// corrective failure.
/// </summary>
public sealed class AnthropicStructuredOutputWireSpec : IAsyncLifetime
{
    private const string QuoteSchema = """
        {
          "type": "object",
          "properties": {
            "carrier": { "type": "string" },
            "days": { "type": "integer" }
          },
          "required": ["carrier", "days"],
          "additionalProperties": false
        }
        """;

    private const string QuoteJson = """{"carrier":"Koan Freight","days":3}""";

    private const string ForecastToolSchema = """
        { "type": "object", "properties": { "city": { "type": "string" } }, "required": ["city"] }
        """;

    private AiWireServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task A_ResponseSchema_rides_in_output_config_format_with_no_tools_or_tool_choice_and_the_text_is_the_JSON()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock(QuoteJson), "end_turn")));
        using var adapter = Adapter();

        var response = await adapter.Chat(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken);

        var body = _server.Exchanges.Should().ContainSingle().Which.RequireJson();
        var format = body.GetProperty("output_config").GetProperty("format");
        format.GetProperty("type").GetString().Should().Be("json_schema");
        var schema = format.GetProperty("schema");
        schema.GetProperty("type").GetString().Should().Be("object");
        schema.GetProperty("properties").GetProperty("carrier").GetProperty("type").GetString().Should().Be("string");
        schema.GetProperty("properties").GetProperty("days").GetProperty("type").GetString().Should().Be("integer");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        body.TryGetProperty("tools", out _).Should().BeFalse("a schema alone must not synthesize a tool");
        body.TryGetProperty("tool_choice", out _).Should().BeFalse("newer Claude models reject a forced tool_choice");

        response.Text.Should().Be(QuoteJson);
        response.ToolCalls.Should().BeNull();
        response.FinishReason.Should().Be("end_turn");
    }

    [Fact]
    public async Task Object_schemas_without_additionalProperties_are_closed_at_every_depth_and_nothing_else_is_rewritten()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock(QuoteJson), "end_turn")));
        using var adapter = Adapter();
        const string open = """
            {
              "type": "object",
              "properties": {
                "label": { "type": "string", "description": "MinLength: 2." },
                "origin": { "type": ["object", "null"], "properties": { "city": { "type": "string" } } },
                "stops": { "type": "array", "items": { "type": "object", "properties": { "code": { "type": "string" } } } },
                "choice": { "anyOf": [ { "type": "object", "properties": { "a": { "type": "string" } } }, { "type": "null" } ] },
                "bare": { "type": "object" },
                "maybe": { "type": ["object", "null"] }
              },
              "$defs": {
                "Leg": { "type": "object", "properties": { "km": { "type": "number" } } },
                "Note": { "type": "object" }
              }
            }
            """;

        await adapter.Chat(StructuredRequest(Schema(open)), TestContext.Current.CancellationToken);

        var schema = _server.Exchanges.Should().ContainSingle().Which.RequireJson()
            .GetProperty("output_config").GetProperty("format").GetProperty("schema");
        var properties = schema.GetProperty("properties");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        properties.GetProperty("origin").GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        properties.GetProperty("stops").GetProperty("items").GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        properties.GetProperty("choice").GetProperty("anyOf")[0].GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        schema.GetProperty("$defs").GetProperty("Leg").GetProperty("additionalProperties").GetBoolean().Should().BeFalse();

        // Schemas without "properties": only the "type" check can close these.
        properties.GetProperty("bare").GetProperty("additionalProperties").GetBoolean().Should().BeFalse("type \"object\" alone is an object schema");
        properties.GetProperty("maybe").GetProperty("additionalProperties").GetBoolean().Should().BeFalse("a type array naming \"object\" is an object schema");
        schema.GetProperty("$defs").GetProperty("Note").GetProperty("additionalProperties").GetBoolean().Should().BeFalse();

        properties.GetProperty("label").TryGetProperty("additionalProperties", out _)
            .Should().BeFalse("a string schema is not an object schema");
        properties.GetProperty("label").GetProperty("description").GetString().Should().Be("MinLength: 2.");
        properties.GetProperty("choice").GetProperty("anyOf")[1].TryGetProperty("additionalProperties", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Real_tools_stay_declared_beside_output_config_and_their_calls_are_returned()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(Message(
            """{ "type": "tool_use", "id": "toolu_real", "name": "get_forecast", "input": { "city": "Tokyo" } }""",
            "tool_use")));
        using var adapter = Adapter();
        var request = StructuredRequest(Schema(QuoteSchema)) with
        {
            Tools = [new AiToolDefinition("get_forecast", "Forecast for a city.", ForecastToolSchema)]
        };

        var response = await adapter.Chat(request, TestContext.Current.CancellationToken);

        var body = _server.Exchanges.Should().ContainSingle().Which.RequireJson();
        var tool = body.GetProperty("tools").EnumerateArray().Should().ContainSingle("only the caller's real tool is declared").Which;
        tool.GetProperty("name").GetString().Should().Be("get_forecast");
        body.TryGetProperty("tool_choice", out _).Should().BeFalse();
        body.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString().Should().Be("json_schema");

        var call = response.ToolCalls.Should().ContainSingle().Which;
        call.Id.Should().Be("toolu_real");
        call.Name.Should().Be("get_forecast");
        call.ArgumentsJson.Should().Contain("Tokyo");
    }

    [Fact]
    public async Task A_vendor_output_config_merges_with_the_structured_format()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock(QuoteJson), "end_turn")));
        using var adapter = Adapter();
        var request = new AiChatRequest
        {
            Messages = [new AiMessage("user", "Quote shipping for one parcel.")],
            Options = new AiPromptOptions
            {
                ResponseSchema = Schema(QuoteSchema),
                VendorOptions = new Dictionary<string, JsonElement> { ["output_config"] = Schema("""{ "effort": "low" }""") }
            }
        };

        await adapter.Chat(request, TestContext.Current.CancellationToken);

        var outputConfig = _server.Exchanges.Should().ContainSingle().Which.RequireJson().GetProperty("output_config");
        outputConfig.GetProperty("effort").GetString().Should().Be("low");
        outputConfig.GetProperty("format").GetProperty("type").GetString().Should().Be("json_schema");
    }

    [Fact]
    public async Task A_refused_structured_answer_is_a_corrective_failure_that_never_echoes_the_model_text()
    {
        const string refusalText = "REFUSAL-TEXT-MUST-NOT-LEAK";
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock(refusalText), "refusal")));
        using var adapter = Adapter();

        var act = () => adapter.Chat(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        failure.Message.Should().Contain("refusal").And.NotContain(refusalText);
    }

    [Fact]
    public async Task A_max_tokens_truncated_structured_answer_is_a_corrective_failure_not_partial_JSON()
    {
        const string partial = "{\"carrier\":\"Koan Fre";
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock(partial), "max_tokens")));
        using var adapter = Adapter();

        var act = () => adapter.Chat(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        failure.Message.Should().Contain("max_tokens").And.Contain("MaxOutputTokens").And.NotContain("Koan Fre");
    }

    [Fact]
    public async Task A_structured_answer_that_filled_the_context_window_is_a_corrective_failure_not_partial_JSON()
    {
        const string partial = "{\"carrier\":\"Koan Fre";
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock(partial), "model_context_window_exceeded")));
        using var adapter = Adapter();

        var act = () => adapter.Chat(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        failure.Message.Should().Contain("model_context_window_exceeded").And.NotContain("Koan Fre");
    }

    [Fact]
    public async Task A_structured_stream_that_filled_the_context_window_ends_with_the_corrective_failure()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(JsonStream("model_context_window_exceeded")));
        using var adapter = Adapter();

        var act = async () =>
        {
            await foreach (var _ in adapter.Stream(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken))
            {
            }
        };

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("model_context_window_exceeded");
    }

    [Fact]
    public async Task An_open_object_such_as_a_dictionary_member_is_rejected_before_sending_with_its_location()
    {
        const string dictionaryShaped = """
            {
              "type": "object",
              "properties": {
                "carrier": { "type": "string" },
                "tags": { "type": "object", "additionalProperties": { "type": "string" } }
              },
              "required": ["carrier", "tags"],
              "additionalProperties": false
            }
            """;
        using var adapter = Adapter();

        var act = () => adapter.Chat(StructuredRequest(Schema(dictionaryShaped)), TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        failure.Message.Should().Contain("#/properties/tags").And.Contain("additionalProperties: false");
        _server.Exchanges.Should().BeEmpty("the request is rejected before it reaches the provider");
    }

    [Fact]
    public async Task Without_a_schema_a_max_tokens_answer_is_still_returned_as_text()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock("cut short"), "max_tokens")));
        using var adapter = Adapter();

        var response = await adapter.Chat(
            new AiChatRequest { Messages = [new AiMessage("user", "hi")] },
            TestContext.Current.CancellationToken);

        response.Text.Should().Be("cut short");
        response.FinishReason.Should().Be("max_tokens");
    }

    [Fact]
    public async Task Streaming_with_a_schema_sends_output_config_and_yields_the_JSON_as_text_deltas()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(JsonStream("end_turn")));
        using var adapter = Adapter();

        var text = new List<string>();
        await foreach (var chunk in adapter.Stream(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken))
        {
            if (!string.IsNullOrEmpty(chunk.DeltaText))
            {
                text.Add(chunk.DeltaText);
            }
        }

        var body = _server.Exchanges.Should().ContainSingle().Which.RequireJson();
        body.GetProperty("stream").GetBoolean().Should().BeTrue();
        body.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString().Should().Be("json_schema");
        body.TryGetProperty("tools", out _).Should().BeFalse();
        body.TryGetProperty("tool_choice", out _).Should().BeFalse();
        string.Concat(text).Should().Be(QuoteJson);
    }

    [Fact]
    public async Task A_structured_stream_that_stops_at_max_tokens_ends_with_the_corrective_failure()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(JsonStream("max_tokens")));
        using var adapter = Adapter();
        var text = new List<string>();

        var act = async () =>
        {
            await foreach (var chunk in adapter.Stream(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken))
            {
                if (!string.IsNullOrEmpty(chunk.DeltaText))
                {
                    text.Add(chunk.DeltaText);
                }
            }
        };

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("max_tokens");
        text.Should().NotBeEmpty("deltas already streamed before the stop reason arrived");
    }

    private AnthropicAdapter Adapter()
        => AnthropicWire.Adapter(_server, new RecordingTimeProvider(AnthropicWire.Now), new AiRetryOptions());

    private static AiChatRequest StructuredRequest(JsonElement schema) => new()
    {
        Messages = [new AiMessage("user", "Quote shipping for one parcel.")],
        Options = new AiPromptOptions { ResponseSchema = schema, ResponseSchemaName = "ShippingQuote" }
    };

    private static JsonElement Schema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string TextBlock(string text) => $$"""{ "type": "text", "text": {{JsonSerializer.Serialize(text)}} }""";

    private static string Message(string contentBlock, string stopReason) =>
        $$$"""
        {
          "id": "msg_structured",
          "type": "message",
          "role": "assistant",
          "model": "{{{AnthropicWire.Model}}}",
          "content": [ {{{contentBlock}}} ],
          "stop_reason": "{{{stopReason}}}",
          "stop_sequence": null,
          "usage": { "input_tokens": 30, "output_tokens": 12 }
        }
        """;

    private static IReadOnlyList<string> JsonStream(string stopReason) => AiWireSse.Anthropic(
        ("message_start", """{"type":"message_start","message":{"id":"msg_s2","type":"message","role":"assistant","model":"claude-wire-stream-model","content":[],"stop_reason":null,"usage":{"input_tokens":12,"output_tokens":1}}}"""),
        ("content_block_start", """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"{\"carrier\":\"Koan Freight\","}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"\"days\":3}"}}"""),
        ("content_block_stop", """{"type":"content_block_stop","index":0}"""),
        ("message_delta", "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"" + stopReason + "\",\"stop_sequence\":null},\"usage\":{\"output_tokens\":9}}"),
        ("message_stop", """{"type":"message_stop"}"""));
}
