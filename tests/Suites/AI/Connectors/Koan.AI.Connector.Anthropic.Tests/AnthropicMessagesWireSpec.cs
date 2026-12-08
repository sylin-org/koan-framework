using Koan.AI.Limits;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.Core.Failures;
using System.Text;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>What the adapter puts on the Messages API wire, read back from a real loopback socket.</summary>
public sealed class AnthropicMessagesWireSpec : IAsyncLifetime
{
    private AiWireServer _server = null!;

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Chat_posts_v1_messages_with_key_version_max_tokens_system_and_messages()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(AnthropicWire.TextMessage("Hello from the wire.", 21, 7)));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        var response = await adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages =
            [
                new AiMessage("system", "You are terse."),
                new AiMessage("user", "Say hello.")
            ],
            Options = new AiPromptOptions { MaxOutputTokens = 48, Temperature = 0.2 }
        }, TestContext.Current.CancellationToken);

        var exchange = AnthropicWire.SingleMessages(_server);
        exchange.Method.Should().Be("POST");
        exchange.Path.Should().Be("/v1/messages");
        exchange.Header("x-api-key").Should().Be(AnthropicWire.FakeKey);
        exchange.Header("anthropic-version").Should().Be(AnthropicWire.ApiVersion);
        exchange.Header("Content-Type").Should().StartWith("application/json");
        exchange.Header("Authorization").Should().BeNull("Anthropic authenticates with x-api-key, never a bearer token");

        var body = exchange.RequireJson();
        body.GetProperty("model").GetString().Should().Be(AnthropicWire.Model);
        body.GetProperty("max_tokens").GetInt32().Should().Be(48);
        body.GetProperty("temperature").GetDouble().Should().Be(0.2);
        body.TryGetProperty("stream", out _).Should().BeFalse("a non-streaming call must not ask for SSE");
        body.TryGetProperty("tools", out _).Should().BeFalse();

        var system = body.GetProperty("system").EnumerateArray().Should().ContainSingle().Which;
        system.GetProperty("type").GetString().Should().Be("text");
        system.GetProperty("text").GetString().Should().Be("You are terse.");

        var message = body.GetProperty("messages").EnumerateArray().Should().ContainSingle().Which;
        message.GetProperty("role").GetString().Should().Be("user");
        var block = message.GetProperty("content").EnumerateArray().Should().ContainSingle().Which;
        block.GetProperty("type").GetString().Should().Be("text");
        block.GetProperty("text").GetString().Should().Be("Say hello.");

        response.Text.Should().Be("Hello from the wire.");
        response.Finish.Should().Be(AiFinishReason.Stop);
        response.NativeFinish.Should().Be("end_turn");
        response.TokensIn.Should().Be(21);
        response.TokensOut.Should().Be(7);
        response.Model.Should().Be(AnthropicWire.Model);
        response.AdapterId.Should().Be("anthropic");
    }

    [Fact]
    public async Task Chat_sends_DefaultMaxTokens_when_the_request_names_none()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        await using var host = await AnthropicHost.Start(
            _server, static settings => settings["Koan:Ai:Anthropic:DefaultMaxTokens"] = "777");
        var adapter = host.Adapter;

        await adapter.Chat(new AiChatRequest { Model = AnthropicWire.Model, Messages = [new AiMessage("user", "hi")] }, TestContext.Current.CancellationToken);

        AnthropicWire.SingleMessages(_server).RequireJson()
            .GetProperty("max_tokens").GetInt32().Should().Be(777);
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1023, false)]
    public async Task Prompt_cache_marks_the_system_block_from_1024_characters(int length, bool expectCacheControl)
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        await adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages = [new AiMessage("system", new string('S', length)), new AiMessage("user", "hi")]
        }, TestContext.Current.CancellationToken);

        var system = AnthropicWire.SingleMessages(_server).RequireJson()
            .GetProperty("system").EnumerateArray().Should().ContainSingle().Which;
        system.GetProperty("text").GetString().Should().HaveLength(length);
        if (expectCacheControl)
        {
            var cacheControl = system.GetProperty("cache_control");
            cacheControl.GetProperty("type").GetString().Should().Be("ephemeral");
        }
        else
        {
            system.TryGetProperty("cache_control", out _).Should().BeFalse();
        }
    }

    [Fact]
    public async Task Prompt_cache_is_never_marked_when_EnablePromptCaching_is_false()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        await using var host = await AnthropicHost.Start(
            _server, static settings => settings["Koan:Ai:Anthropic:EnablePromptCaching"] = "false");
        var adapter = host.Adapter;

        await adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages = [new AiMessage("system", new string('S', 4096)), new AiMessage("user", "hi")]
        }, TestContext.Current.CancellationToken);

        AnthropicWire.SingleMessages(_server).RequireJson()
            .GetProperty("system")[0].TryGetProperty("cache_control", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Adapter_does_not_advertise_or_implement_embeddings()
    {
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        AiCapabilities.Of(adapter).Should().NotContain(AiCapability.Embed).And.NotContain(AiCapability.BatchEmbed);
        AiCapabilities.Of(adapter).Should().Contain(new[] { AiCapability.Chat, AiCapability.Streaming, AiCapability.Tools, AiCapability.JsonSchema });
        typeof(IEmbed).IsAssignableFrom(typeof(AnthropicAdapter))
            .Should().BeFalse("the Messages API has no embeddings endpoint");
    }

    [Fact]
    public async Task Chat_sends_vision_and_pdf_blocks_and_coalesces_consecutive_tool_results_into_one_user_turn()
    {
        var imageBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4 mock");
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json("""
            {
              "id": "msg_1",
              "model": "claude-wire-test-model",
              "stop_reason": "tool_use",
              "content": [
                { "type": "text", "text": "Checking weather." },
                { "type": "tool_use", "id": "toolu_3", "name": "get_forecast", "input": { "city": "Tokyo" } }
              ],
              "usage": { "input_tokens": 120, "output_tokens": 25 }
            }
            """));
        await using var host = await AnthropicHost.Start(_server);

        var response = await host.Adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages =
            [
                new AiMessage("system", new string('S', 1100)),
                new AiMessage("user", "Inspect attachment")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "Inspect attachment" },
                        new AiMessagePart { Type = "image", Data = imageBytes, MimeType = "image/jpeg" },
                        new AiMessagePart { Type = "pdf", Data = pdfBytes, MimeType = "application/pdf" }
                    ]
                },
                new AiMessage("assistant", "")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "tool-call", Data = new AiToolCall { Id = "toolu_1", Name = "lookup_a", ArgumentsJson = """{"k":1}""" } },
                        new AiMessagePart { Type = "tool-call", Data = new AiToolCall { Id = "toolu_2", Name = "lookup_b", ArgumentsJson = """{"k":2}""" } }
                    ]
                },
                new AiMessage("tool", "result-a") { ToolCallId = "toolu_1", Name = "lookup_a" },
                new AiMessage("tool", "result-b") { ToolCallId = "toolu_2", Name = "lookup_b" }
            ],
            Tools =
            [
                new AiToolDefinition(
                    "get_forecast",
                    "Get weather forecast",
                    """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""")
            ]
        }, TestContext.Current.CancellationToken);

        var body = AnthropicWire.SingleMessages(_server).RequireJson();
        var system = body.GetProperty("system").EnumerateArray().Should().ContainSingle().Which;
        system.GetProperty("cache_control").GetProperty("type").GetString().Should().Be("ephemeral");

        var turns = body.GetProperty("messages").EnumerateArray().ToArray();
        turns.Should().HaveCount(3);
        turns.Select(static t => t.GetProperty("role").GetString()).Should().Equal("user", "assistant", "user");

        var attachments = turns[0].GetProperty("content").EnumerateArray().ToArray();
        attachments.Should().HaveCount(3);
        attachments[1].GetProperty("type").GetString().Should().Be("image");
        attachments[1].GetProperty("source").GetProperty("type").GetString().Should().Be("base64");
        attachments[1].GetProperty("source").GetProperty("media_type").GetString().Should().Be("image/jpeg");
        attachments[1].GetProperty("source").GetProperty("data").GetString().Should().Be(Convert.ToBase64String(imageBytes));
        attachments[2].GetProperty("type").GetString().Should().Be("document");
        attachments[2].GetProperty("source").GetProperty("type").GetString().Should().Be("base64");
        attachments[2].GetProperty("source").GetProperty("media_type").GetString().Should().Be("application/pdf");
        attachments[2].GetProperty("source").GetProperty("data").GetString().Should().Be(Convert.ToBase64String(pdfBytes));

        turns[1].GetProperty("content").EnumerateArray()
            .Select(static b => (b.GetProperty("type").GetString(), b.GetProperty("id").GetString()))
            .Should().Equal(("tool_use", "toolu_1"), ("tool_use", "toolu_2"));
        turns[2].GetProperty("content").EnumerateArray()
            .Select(static b => (b.GetProperty("type").GetString(), b.GetProperty("tool_use_id").GetString()))
            .Should().Equal(("tool_result", "toolu_1"), ("tool_result", "toolu_2"));

        response.Text.Should().Be("Checking weather.");
        response.Finish.Should().Be(AiFinishReason.ToolCalls);
        response.NativeFinish.Should().Be("tool_use");
        var call = response.ToolCalls.Should().ContainSingle().Which;
        call.Id.Should().Be("toolu_3");
        call.Name.Should().Be("get_forecast");
        call.ArgumentsJson.Should().Contain("Tokyo");
    }

    [Fact]
    public async Task An_image_URL_passes_through_as_a_url_source_and_is_never_downloaded()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("seen", 1, 1)));
        await using var host = await AnthropicHost.Start(_server);

        await host.Adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages =
            [
                new AiMessage("user", "What is this?")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "What is this?" },
                        new AiMessagePart { Type = "image", Data = "https://example.test/cat.png", MimeType = "image/png" }
                    ]
                }
            ]
        }, TestContext.Current.CancellationToken);

        var content = AnthropicWire.SingleMessages(_server).RequireJson()
            .GetProperty("messages")[0].GetProperty("content").EnumerateArray().ToArray();
        content.Should().HaveCount(2);
        content[1].GetProperty("type").GetString().Should().Be("image");
        var source = content[1].GetProperty("source");
        source.GetProperty("type").GetString().Should().Be("url");
        source.GetProperty("url").GetString().Should().Be("https://example.test/cat.png");
        source.TryGetProperty("data", out _).Should().BeFalse();
    }

    [Fact]
    public async Task A_vendor_model_is_refused_as_InvalidRequest_before_anything_is_sent()
    {
        await using var host = await AnthropicHost.Start(_server);

        var act = () => host.Adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages = [new AiMessage("user", "hi")],
            Options = new AiPromptOptions
            {
                VendorOptions = new Dictionary<string, System.Text.Json.JsonElement>
                {
                    ["model"] = System.Text.Json.JsonDocument.Parse("\"claude-other\"").RootElement.Clone()
                }
            }
        }, TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        AnthropicWire.MessagesRequests(_server).Should().BeEmpty();
    }

    [Fact]
    public async Task A_vendor_stream_flag_is_refused_as_InvalidRequest_before_anything_is_sent()
    {
        await using var host = await AnthropicHost.Start(_server);

        var act = () => host.Adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages = [new AiMessage("user", "hi")],
            Options = new AiPromptOptions
            {
                VendorOptions = new Dictionary<string, System.Text.Json.JsonElement>
                {
                    ["stream"] = System.Text.Json.JsonDocument.Parse("true").RootElement.Clone()
                }
            }
        }, TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        AnthropicWire.MessagesRequests(_server).Should().BeEmpty();
    }

    [Fact]
    public async Task A_vendor_option_overlays_the_payload_and_null_removes_a_mapped_field()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        await using var host = await AnthropicHost.Start(_server);

        await host.Adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages = [new AiMessage("user", "hi")],
            Options = new AiPromptOptions
            {
                MaxOutputTokens = 40,
                Temperature = 0.2,
                VendorOptions = new Dictionary<string, System.Text.Json.JsonElement>
                {
                    ["top_k"] = System.Text.Json.JsonDocument.Parse("5").RootElement.Clone(),
                    ["temperature"] = System.Text.Json.JsonDocument.Parse("null").RootElement.Clone()
                }
            }
        }, TestContext.Current.CancellationToken);

        var body = AnthropicWire.SingleMessages(_server).RequireJson();
        body.GetProperty("top_k").GetInt32().Should().Be(5);
        body.TryGetProperty("temperature", out _).Should().BeFalse("a null vendor option removes the mapped field");
        body.GetProperty("max_tokens").GetInt32().Should().Be(40);
    }

    [Fact]
    public async Task Called_directly_with_no_model_the_adapter_refuses_with_InvalidRequest()
    {
        await using var host = await AnthropicHost.Start(_server);

        var act = () => host.Adapter.Chat(new AiChatRequest { Messages = [new AiMessage("user", "hi")] }, TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        AnthropicWire.MessagesRequests(_server).Should().BeEmpty();
    }

    [Fact]
    public async Task ListModels_reads_v1_models_and_marks_sampling_restricted_models()
    {
        // A persistent handler registered first: the node's own validate step lists models too.
        _server.Handle(
            static e => e.Path == AnthropicWire.ModelsPath,
            static _ => AiWireResponse.Json("""
                {"data":[{"id":"claude-sonnet-4-6","display_name":"Sonnet"},{"id":"claude-old-1","display_name":"Old"}]}
                """));
        await using var host = await AnthropicHost.Start(_server);

        var models = await host.Adapter.ListModels(TestContext.Current.CancellationToken);

        models.Select(static m => m.Name).Should().Contain(["claude-sonnet-4-6", "claude-old-1"]);
        var restricted = models.Single(static m => m.Name == "claude-sonnet-4-6");
        var open = models.Single(static m => m.Name == "claude-old-1");
        restricted.Limits.Should().NotBeNull();
        open.Limits.Should().NotBeNull();
        restricted.Limits!.Sampling.Should().NotBe(open.Limits!.Sampling);
        _server.Exchanges.Where(static e => e.Path == AnthropicWire.ModelsPath)
            .Should().OnlyContain(e => e.Header("x-api-key") == AnthropicWire.FakeKey && e.Header("anthropic-version") == AnthropicWire.ApiVersion);
    }
}
