using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>The Messages SSE stream, framed event by event by a real Kestrel response with a flush per event.</summary>
public sealed class AnthropicStreamingWireSpec : IAsyncLifetime
{
    private const string StreamModel = "claude-wire-stream-model";

    private AiWireServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    internal static IReadOnlyList<string> HelloWireStream() => AiWireSse.Anthropic(
        ("message_start", """{"type":"message_start","message":{"id":"msg_s1","type":"message","role":"assistant","model":""" +
                          "\"" + StreamModel + "\"" +
                          ""","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":12,"output_tokens":1}}}"""),
        ("content_block_start", """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}"""),
        ("ping", """{"type":"ping"}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hel"}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"lo"}}"""),
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":" wire"}}"""),
        ("content_block_stop", """{"type":"content_block_stop","index":0}"""),
        ("message_delta", """{"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":9}}"""),
        ("message_stop", """{"type":"message_stop"}"""),
        // Anything after message_stop must never reach the caller.
        ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":" AFTER-STOP"}}"""));

    [Fact]
    public async Task Stream_requests_sse_and_yields_text_deltas_in_order_then_output_usage()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(HelloWireStream()));
        using var adapter = AnthropicWire.Adapter(_server, new RecordingTimeProvider(AnthropicWire.Now), new AiRetryOptions());

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in adapter.Stream(
                           new AiChatRequest { Messages = [new AiMessage("user", "Say hello.")] },
                           TestContext.Current.CancellationToken))
        {
            chunks.Add(chunk);
        }

        var exchange = _server.Exchanges.Should().ContainSingle().Which;
        exchange.Path.Should().Be(AnthropicWire.MessagesPath);
        exchange.Header("Accept").Should().Contain("text/event-stream");
        exchange.Header("x-api-key").Should().Be(AnthropicWire.FakeKey);
        exchange.RequireJson().GetProperty("stream").GetBoolean().Should().BeTrue();

        chunks.Where(static c => !string.IsNullOrEmpty(c.DeltaText)).Select(static c => c.DeltaText)
            .Should().Equal("Hel", "lo", " wire");
        chunks.Select(static c => c.Index).Should().Equal(0, 1, 2, 3);
        chunks.Should().OnlyContain(c => c.AdapterId == "anthropic" && c.Model == StreamModel);

        var usage = chunks[^1];
        usage.DeltaText.Should().BeNullOrEmpty("usage arrives on a text-free final chunk");
        usage.TokensOutInc.Should().Be(9);
        chunks.Sum(static c => c.TokensOutInc ?? 0).Should().Be(9);
    }

    [Fact]
    public async Task Stream_tolerates_crlf_framing()
    {
        var events = new[]
        {
            AiWireSse.Event("message_start", """{"type":"message_start","message":{"model":"claude-crlf"}}""", "\r\n"),
            AiWireSse.Event("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"ok"}}""", "\r\n"),
            AiWireSse.Event("message_stop", """{"type":"message_stop"}""", "\r\n")
        };
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(events));
        using var adapter = AnthropicWire.Adapter(_server, new RecordingTimeProvider(AnthropicWire.Now), new AiRetryOptions());

        var texts = new List<string?>();
        await foreach (var chunk in adapter.Stream(
                           new AiChatRequest { Messages = [new AiMessage("user", "hi")] },
                           TestContext.Current.CancellationToken))
        {
            texts.Add(chunk.DeltaText);
        }

        texts.Should().Equal("ok");
    }
}
