using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.Core.Failures;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// Native structured output (<c>output_config.format</c>) on the Messages wire, read back from a real loopback socket:
/// no synthetic tool, no forced <c>tool_choice</c>, the JSON read from text content, and a refused or cut-short answer
/// returned with its finish reason: the AI layer, not the adapter, fails a typed call on it (Ai§3 Typed output).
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

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task A_ResponseSchema_rides_in_output_config_format_with_no_tools_or_tool_choice_and_the_text_is_the_JSON()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock(QuoteJson), "end_turn")));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        var response = await adapter.Chat(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken);

        var body = AnthropicWire.SingleMessages(_server).RequireJson();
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
        response.Finish.Should().Be(AiFinishReason.Stop);
        response.NativeFinish.Should().Be("end_turn");
    }

    [Fact]
    public async Task Object_schemas_without_additionalProperties_are_closed_at_every_depth_and_nothing_else_is_rewritten()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock(QuoteJson), "end_turn")));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;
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

        var schema = AnthropicWire.SingleMessages(_server).RequireJson()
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

    public sealed record InvoiceSummary(
        [property: Required] string Vendor,
        [property: Range(0.0, 1_000_000.0)] double Total);

    [Fact]
    public async Task A_schema_derived_from_a_record_maps_to_a_closed_native_format_and_the_text_parses_back()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock("""{"vendor":"Anthropic Labs","total":42.0}"""), "end_turn")));
        await using var host = await AnthropicHost.Start(_server);

        var response = await host.Adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages = [new AiMessage("user", "Extract invoice")],
            Options = new AiPromptOptions
            {
                ResponseFormat = "json_schema",
                ResponseSchema = AiShape<InvoiceSummary>.Schema,
                ResponseSchemaName = AiShape<InvoiceSummary>.SchemaName
            }
        }, TestContext.Current.CancellationToken);

        var body = AnthropicWire.SingleMessages(_server).RequireJson();
        body.TryGetProperty("tool_choice", out _).Should().BeFalse();
        body.TryGetProperty("tools", out _).Should().BeFalse();
        var format = body.GetProperty("output_config").GetProperty("format");
        format.GetProperty("type").GetString().Should().Be("json_schema");
        format.GetProperty("schema").GetProperty("properties").TryGetProperty("vendor", out _).Should().BeTrue();
        format.GetProperty("schema").GetProperty("additionalProperties").GetBoolean().Should().BeFalse();

        AiShape<InvoiceSummary>.TryParse(response.Text, out var parsed, out var errors)
            .Should().BeTrue(string.Join("; ", errors));
        parsed!.Vendor.Should().Be("Anthropic Labs");
        parsed.Total.Should().Be(42.0);
        response.ToolCalls.Should().BeNull();
    }

    [Fact]
    public async Task Real_tools_stay_declared_beside_output_config_and_their_calls_are_returned()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(Message(
            """{ "type": "tool_use", "id": "toolu_real", "name": "get_forecast", "input": { "city": "Tokyo" } }""",
            "tool_use")));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;
        var request = StructuredRequest(Schema(QuoteSchema)) with
        {
            Tools = [new AiToolDefinition("get_forecast", "Forecast for a city.", ForecastToolSchema)]
        };

        var response = await adapter.Chat(request, TestContext.Current.CancellationToken);

        var body = AnthropicWire.SingleMessages(_server).RequireJson();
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
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;
        var request = new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages = [new AiMessage("user", "Quote shipping for one parcel.")],
            Options = new AiPromptOptions
            {
                ResponseSchema = Schema(QuoteSchema),
                VendorOptions = new Dictionary<string, JsonElement> { ["output_config"] = Schema("""{ "effort": "low" }""") }
            }
        };

        await adapter.Chat(request, TestContext.Current.CancellationToken);

        var outputConfig = AnthropicWire.SingleMessages(_server).RequireJson().GetProperty("output_config");
        outputConfig.GetProperty("effort").GetString().Should().Be("low");
        outputConfig.GetProperty("format").GetProperty("type").GetString().Should().Be("json_schema");
    }

    [Theory]
    [InlineData("refusal", AiFinishReason.Refused)]
    [InlineData("max_tokens", AiFinishReason.Length)]
    [InlineData("model_context_window_exceeded", AiFinishReason.Length)]
    public async Task A_refused_or_cut_short_structured_answer_is_returned_with_its_finish_for_the_layer_to_decide(
        string stopReason, AiFinishReason expected)
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock("{\"carrier\":\"Koan Fre"), stopReason)));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        var response = await adapter.Chat(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken);

        response.Finish.Should().Be(expected);
        response.NativeFinish.Should().Be(stopReason);
    }

    [Theory]
    [InlineData("max_tokens")]
    [InlineData("model_context_window_exceeded")]
    public async Task A_structured_stream_that_stops_short_ends_without_the_adapter_throwing(string stopReason)
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(JsonStream(stopReason)));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;
        var text = new List<string>();

        await foreach (var chunk in adapter.Stream(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken))
        {
            if (!string.IsNullOrEmpty(chunk.DeltaText))
            {
                text.Add(chunk.DeltaText);
            }
        }

        text.Should().NotBeEmpty();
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
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        var act = () => adapter.Chat(StructuredRequest(Schema(dictionaryShaped)), TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.Message.Should().Contain("#/properties/tags").And.Contain("additionalProperties: false");
        AnthropicWire.MessagesRequests(_server).Should().BeEmpty("the request is rejected before it reaches the provider");
    }

    [Fact]
    public async Task Without_a_schema_a_max_tokens_answer_is_still_returned_as_text()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(Message(TextBlock("cut short"), "max_tokens")));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        var response = await adapter.Chat(
            new AiChatRequest { Model = AnthropicWire.Model, Messages = [new AiMessage("user", "hi")] },
            TestContext.Current.CancellationToken);

        response.Text.Should().Be("cut short");
        response.Finish.Should().Be(AiFinishReason.Length);
        response.NativeFinish.Should().Be("max_tokens");
    }

    [Fact]
    public async Task Streaming_with_a_schema_sends_output_config_and_yields_the_JSON_as_text_deltas()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(JsonStream("end_turn")));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        var text = new List<string>();
        await foreach (var chunk in adapter.Stream(StructuredRequest(Schema(QuoteSchema)), TestContext.Current.CancellationToken))
        {
            if (!string.IsNullOrEmpty(chunk.DeltaText))
            {
                text.Add(chunk.DeltaText);
            }
        }

        var body = AnthropicWire.SingleMessages(_server).RequireJson();
        body.GetProperty("stream").GetBoolean().Should().BeTrue();
        body.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString().Should().Be("json_schema");
        body.TryGetProperty("tools", out _).Should().BeFalse();
        body.TryGetProperty("tool_choice", out _).Should().BeFalse();
        string.Concat(text).Should().Be(QuoteJson);
    }

    private static AiChatRequest StructuredRequest(JsonElement schema) => new()
    {
        Model = AnthropicWire.Model,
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
