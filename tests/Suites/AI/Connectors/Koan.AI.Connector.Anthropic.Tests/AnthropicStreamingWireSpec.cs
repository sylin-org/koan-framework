using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.Core.Failures;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>The Messages SSE stream, framed event by event by a real Kestrel response with a flush per event.</summary>
public sealed class AnthropicStreamingWireSpec : IAsyncLifetime
{
    private const string StreamModel = "claude-wire-stream-model";

    private AiWireServer _server = null!;

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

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
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in adapter.Stream(
                           new AiChatRequest { Model = AnthropicWire.Model, Messages = [new AiMessage("user", "Say hello.")] },
                           TestContext.Current.CancellationToken))
        {
            chunks.Add(chunk);
        }

        var exchange = AnthropicWire.SingleMessages(_server);
        exchange.Path.Should().Be(AnthropicWire.MessagesPath);
        exchange.Header("x-api-key").Should().Be(AnthropicWire.FakeKey);
        exchange.RequireJson().GetProperty("stream").GetBoolean().Should().BeTrue();

        chunks.Where(static c => !string.IsNullOrEmpty(c.DeltaText)).Select(static c => c.DeltaText)
            .Should().Equal("Hel", "lo", " wire");
        chunks.Select(static c => c.Index).Should().Equal(0, 1, 2, 3);
        chunks.Should().OnlyContain(c => c.AdapterId == "anthropic" && c.Model == StreamModel);

        var usage = chunks[^1];
        usage.DeltaText.Should().BeNullOrEmpty("usage and finish arrive on one text-free final chunk");
        usage.TokensIn.Should().Be(12);
        usage.TokensOut.Should().Be(9);
        usage.Finish.Should().Be(AiFinishReason.Stop);
        usage.NativeFinish.Should().Be("end_turn");
        chunks.Sum(static c => c.TokensOutInc ?? 0).Should().Be(9);
    }

    [Fact]
    public async Task Stream_sends_the_profiles_version_header()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(HelloWireStream()));
        await using var host = await AnthropicHost.Start(_server);

        await foreach (var _ in host.Adapter.Stream(
                           new AiChatRequest { Model = AnthropicWire.Model, Messages = [new AiMessage("user", "hi")] },
                           TestContext.Current.CancellationToken))
        {
        }

        AnthropicWire.SingleMessages(_server).Header("anthropic-version").Should().Be(AnthropicWire.ApiVersion);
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
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        var texts = new List<string?>();
        await foreach (var chunk in adapter.Stream(
                           new AiChatRequest { Model = AnthropicWire.Model, Messages = [new AiMessage("user", "hi")] },
                           TestContext.Current.CancellationToken))
        {
            texts.Add(chunk.DeltaText);
        }

        texts.Where(static t => !string.IsNullOrEmpty(t)).Should().Equal("ok");
    }

    [Fact]
    public async Task A_stream_with_a_tool_call_ends_with_one_final_chunk_carrying_the_complete_call_finish_and_usage()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(AiWireSse.Anthropic(
            ("message_start", """{"type":"message_start","message":{"id":"msg_s3","type":"message","role":"assistant","model":"claude-wire-stream-model","content":[],"usage":{"input_tokens":12,"output_tokens":1}}}"""),
            ("content_block_start", """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}"""),
            ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Checking."}}"""),
            ("content_block_stop", """{"type":"content_block_stop","index":0}"""),
            ("content_block_start", """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"toolu_9","name":"get_forecast","input":{}}}"""),
            ("content_block_delta", """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"city\":"}}"""),
            ("content_block_delta", """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"\"Tokyo\"}"}}"""),
            ("content_block_stop", """{"type":"content_block_stop","index":1}"""),
            ("message_delta", """{"type":"message_delta","delta":{"stop_reason":"tool_use","stop_sequence":null},"usage":{"output_tokens":20}}"""),
            ("message_stop", """{"type":"message_stop"}"""))));
        await using var host = await AnthropicHost.Start(_server);

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in host.Adapter.Stream(
                           new AiChatRequest { Model = AnthropicWire.Model, Messages = [new AiMessage("user", "Weather?")] },
                           TestContext.Current.CancellationToken))
        {
            chunks.Add(chunk);
        }

        chunks.Where(static c => !string.IsNullOrEmpty(c.DeltaText)).Select(static c => c.DeltaText).Should().Equal("Checking.");
        chunks.Where(static c => c.ToolCalls is not null).Should().ContainSingle("the complete call arrives once, on the final chunk");
        var last = chunks[^1];
        var call = last.ToolCalls.Should().ContainSingle().Which;
        call.Id.Should().Be("toolu_9");
        call.Name.Should().Be("get_forecast");
        using (var arguments = System.Text.Json.JsonDocument.Parse(call.ArgumentsJson))
        {
            arguments.RootElement.GetProperty("city").GetString().Should().Be("Tokyo");
        }

        last.Finish.Should().Be(AiFinishReason.ToolCalls);
        last.NativeFinish.Should().Be("tool_use");
        last.TokensIn.Should().Be(12);
        last.TokensOut.Should().Be(20);
        chunks.Sum(static c => c.TokensOutInc ?? 0).Should().Be(20);
    }

    [Fact]
    public async Task A_malformed_stream_event_fails_the_stream_as_InvalidResponse()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(AiWireSse.Anthropic(
            ("message_start", """{"type":"message_start","message":{"model":"claude-wire-stream-model"}}"""),
            ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Partial"}}"""),
            ("content_block_delta", "{ this is not json"),
            ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":" never"}}"""))));
        await using var host = await AnthropicHost.Start(_server);

        var received = new List<string?>();
        var act = async () =>
        {
            await foreach (var chunk in host.Adapter.Stream(
                               new AiChatRequest { Model = AnthropicWire.Model, Messages = [new AiMessage("user", "hi")] },
                               TestContext.Current.CancellationToken))
            {
                received.Add(chunk.DeltaText);
            }
        };

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
        received.Should().NotContain(" never");
    }

    [Fact]
    public async Task A_cancelled_stream_throws_OperationCanceledException()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(HelloWireStream()));
        await using var host = await AnthropicHost.Start(_server);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var act = async () =>
        {
            await foreach (var chunk in host.Adapter.Stream(
                               new AiChatRequest { Model = AnthropicWire.Model, Messages = [new AiMessage("user", "hi")] },
                               cancellation.Token))
            {
                if (!string.IsNullOrEmpty(chunk.DeltaText))
                {
                    await cancellation.CancelAsync();
                }
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
