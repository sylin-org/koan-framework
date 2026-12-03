using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>What the adapter puts on the Messages API wire, read back from a real loopback socket.</summary>
public sealed class AnthropicMessagesWireSpec : IAsyncLifetime
{
    private AiWireServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Chat_posts_v1_messages_with_key_version_max_tokens_system_and_messages()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(AnthropicWire.TextMessage("Hello from the wire.", 21, 7)));
        using var adapter = AnthropicWire.Adapter(_server, new RecordingTimeProvider(AnthropicWire.Now), new AiRetryOptions());

        var response = await adapter.Chat(new AiChatRequest
        {
            Messages =
            [
                new AiMessage("system", "You are terse."),
                new AiMessage("user", "Say hello.")
            ],
            Options = new AiPromptOptions { MaxOutputTokens = 48, Temperature = 0.2 }
        }, TestContext.Current.CancellationToken);

        var exchange = _server.Exchanges.Should().ContainSingle().Which;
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
        response.FinishReason.Should().Be("end_turn");
        response.TokensIn.Should().Be(21);
        response.TokensOut.Should().Be(7);
        response.Model.Should().Be(AnthropicWire.Model);
        response.AdapterId.Should().Be("anthropic");
    }

    [Fact]
    public async Task Chat_sends_DefaultMaxTokens_when_the_request_names_none()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        using var adapter = AnthropicWire.Adapter(
            _server,
            new RecordingTimeProvider(AnthropicWire.Now),
            new AiRetryOptions(),
            new AnthropicOptions { ApiKey = AnthropicWire.FakeKey, DefaultModel = AnthropicWire.Model, DefaultMaxTokens = 777 });

        await adapter.Chat(new AiChatRequest { Messages = [new AiMessage("user", "hi")] }, TestContext.Current.CancellationToken);

        _server.Exchanges.Should().ContainSingle().Which.RequireJson()
            .GetProperty("max_tokens").GetInt32().Should().Be(777);
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1023, false)]
    public async Task Prompt_cache_marks_the_system_block_from_1024_characters(int length, bool expectCacheControl)
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        using var adapter = AnthropicWire.Adapter(_server, new RecordingTimeProvider(AnthropicWire.Now), new AiRetryOptions());

        await adapter.Chat(new AiChatRequest
        {
            Messages = [new AiMessage("system", new string('S', length)), new AiMessage("user", "hi")]
        }, TestContext.Current.CancellationToken);

        var system = _server.Exchanges.Should().ContainSingle().Which.RequireJson()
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
        using var adapter = AnthropicWire.Adapter(
            _server,
            new RecordingTimeProvider(AnthropicWire.Now),
            new AiRetryOptions(),
            new AnthropicOptions { ApiKey = AnthropicWire.FakeKey, DefaultModel = AnthropicWire.Model, EnablePromptCaching = false });

        await adapter.Chat(new AiChatRequest
        {
            Messages = [new AiMessage("system", new string('S', 4096)), new AiMessage("user", "hi")]
        }, TestContext.Current.CancellationToken);

        _server.Exchanges.Should().ContainSingle().Which.RequireJson()
            .GetProperty("system")[0].TryGetProperty("cache_control", out _).Should().BeFalse();
    }

    [Fact]
    public void Adapter_does_not_advertise_or_implement_embeddings()
    {
        var options = new AnthropicOptions { ApiKey = AnthropicWire.FakeKey };
        using var adapter = new AnthropicAdapter(
            AnthropicAdapter.CreateHttp(options, new AiRetryOptions(), TimeProvider.System),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AnthropicAdapter>.Instance,
            options);

        adapter.Capabilities.Should().NotContain(AiCapability.Embed).And.NotContain(AiCapability.BatchEmbed);
        adapter.Capabilities.Should().Contain(new[] { AiCapability.Chat, AiCapability.Streaming, AiCapability.Tools, AiCapability.JsonSchema });
        typeof(IEmbedAdapter).IsAssignableFrom(typeof(AnthropicAdapter))
            .Should().BeFalse("the Messages API has no embeddings endpoint");
    }
}
