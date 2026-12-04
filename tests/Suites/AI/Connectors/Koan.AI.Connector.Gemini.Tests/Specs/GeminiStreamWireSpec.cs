using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.Core.Failures;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// <c>:streamGenerateContent?alt=sse</c> over real SSE framing (one flush per event), read by the layer's reader and
/// assembled by its assembler. The facade cell proves ordered deltas through <c>Ai.Stream</c>; the adapter cells prove
/// what the facade's string projection cannot show: token increments, the final chunk's finish, usage and tool calls, a
/// blocked prompt, a malformed event, and an error event inside a 200 stream.
/// </summary>
public sealed class GeminiStreamWireSpec
{
    private static AiChatRequest Ask(string text, string? model = null) => new() { Model = model, Messages = [new AiMessage("user", text)] };

    [Fact]
    public async Task Facade_stream_posts_alt_sse_and_yields_text_deltas_in_order_over_crlf_framing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.GeminiCrlf(
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"Koan "}]}}],"modelVersion":"gemini-2.5-flash-001"}""",
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"streams "}]}}]}""",
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"Gemini."}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":3,"candidatesTokenCount":4}}""")));
        await using var host = await GeminiHost.Start(server);
        using var scope = host.Enter();

        var deltas = new List<string>();
        await foreach (var delta in Ai.Stream("Stream a sentence", ct))
        {
            deltas.Add(delta);
        }

        deltas.Should().Equal("Koan ", "streams ", "Gemini.");
        var exchange = GeminiWire.Posts(server).Should().ContainSingle().Which;
        exchange.Path.Should().Be(GeminiWire.StreamGenerateContentPath);
        exchange.Query.Should().Be(GeminiWire.StreamQuery, "alt=sse is the only query parameter; the key is a header");
        exchange.Header(GeminiWire.ApiKeyHeader).Should().Be(GeminiWire.FakeKey);
        exchange.RequireJson().GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()
            .Should().Be("Stream a sentence");
    }

    [Fact]
    public async Task Cumulative_usage_becomes_increments_thoughts_are_skipped_and_the_final_chunk_carries_finish_and_usage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(
        [
            AiWireSse.Event(null, """{"candidates":[{"content":{"role":"model","parts":[{"text":"One"}]}}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":1},"modelVersion":"gemini-2.5-flash-001"}"""),
            AiWireSse.Comment("keep-alive"),
            AiWireSse.Event(null, """{"candidates":[{"content":{"role":"model","parts":[{"text":"pondering","thought":true}]}}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":3}}"""),
            AiWireSse.Event(null, """{"candidates":[{"content":{"role":"model","parts":[{"text":", two"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":6}}"""),
            AiWireSse.Event(null, """{"candidates":[{"content":{"role":"model","parts":[{"text":""}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":8},"modelVersion":"gemini-2.5-flash-002"}""")
        ]));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var chunks = await Collect(host.Adapter.Stream(Ask("Count"), ct));

        chunks.Select(static c => c.DeltaText).Should().Equal("One", ", two", null);
        chunks.Select(static c => c.Index).Should().Equal(0, 1, 2);
        chunks.Select(static c => c.TokensOutInc).Should().Equal(1, 5, 2);
        chunks.Sum(static c => c.TokensOutInc ?? 0).Should().Be(8, "the increments add up to Gemini's final candidatesTokenCount");
        var last = chunks[^1];
        last.Finish.Should().Be(AiFinishReason.Stop);
        last.NativeFinish.Should().Be("STOP");
        last.TokensIn.Should().Be(5);
        last.TokensOut.Should().Be(8);
        last.Model.Should().Be("gemini-2.5-flash-002");
        chunks.Should().OnlyContain(static c => c.AdapterId == "gemini");
    }

    [Fact]
    public async Task A_streamed_function_call_arrives_complete_on_the_final_chunk_finishing_as_tool_calls()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.Gemini(
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"Checking."}]}}]}""",
            """{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"get_weather","args":{"city":"Lisbon"}}}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":9,"candidatesTokenCount":4}}""")));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var chunks = await Collect(host.Adapter.Stream(Ask("Weather?"), ct));

        var last = chunks[^1];
        last.Finish.Should().Be(AiFinishReason.ToolCalls);
        last.NativeFinish.Should().Be("STOP");
        var call = last.ToolCalls.Should().ContainSingle().Which;
        call.Name.Should().Be("get_weather");
        call.Id.Should().Be("get_weather", "a call without Gemini's id is named by its function");
        call.ArgumentsJson.Should().Be("""{"city":"Lisbon"}""");
        chunks.Take(chunks.Count - 1).Should().OnlyContain(static c => c.ToolCalls == null);
    }

    [Fact]
    public async Task A_blocked_prompt_in_the_stream_finishes_Blocked_with_its_block_reason()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.Gemini(
            """{"promptFeedback":{"blockReason":"PROHIBITED_CONTENT"},"usageMetadata":{"promptTokenCount":4,"totalTokenCount":4}}""")));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var chunks = await Collect(host.Adapter.Stream(Ask("blocked?"), ct));

        var last = chunks.Should().ContainSingle("a blocked prompt yields no text, only the final chunk").Which;
        last.Finish.Should().Be(AiFinishReason.Blocked);
        last.NativeFinish.Should().Be("PROHIBITED_CONTENT");
        last.TokensIn.Should().Be(4);
    }

    [Fact]
    public async Task A_malformed_event_fails_the_stream_with_InvalidResponse_after_earlier_deltas()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.Gemini(
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"partial"}]}}]}""",
            """{"candidates":[ not json""")));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var received = new List<string?>();
        var act = async () =>
        {
            await foreach (var chunk in host.Adapter.Stream(Ask("go"), ct)) received.Add(chunk.DeltaText);
        };

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
        failure.NodeId.Should().Be(AiFailure.NodeIdOf("gemini"));
        received.Should().Equal("partial");
    }

    [Fact]
    public async Task An_error_event_inside_a_200_stream_throws_the_classified_failure_after_earlier_deltas()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.Gemini(
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"partial"}]}}]}""",
            GeminiWire.GoogleError(503, "UNAVAILABLE", "The model is overloaded. Please try again later."))));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var received = new List<string?>();
        var act = async () =>
        {
            await foreach (var chunk in host.Adapter.Stream(Ask("go"), ct)) received.Add(chunk.DeltaText);
        };

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Overloaded);
        failure.Message.Should().Contain("HTTP 503");
        failure.NativeCode.Should().Be("UNAVAILABLE");
        received.Should().Equal("partial");
        GeminiWire.Posts(server).Should().ContainSingle("a failure after the headers of a 200 is never retried");
    }

    [Fact]
    public async Task An_array_error_event_uses_the_profile_map_status_and_retry_delay_after_an_unknown_reason()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        var arrayError = "[" + GeminiWire.GoogleError(429, "RESOURCE_EXHAUSTED", "Quota exhausted.", reason: "UNRECOGNIZED_REASON", retryDelay: "1.5s") + "]";
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.Gemini(arrayError)));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var act = async () => await host.Adapter.Stream(Ask("go"), ct).ToListAsync(ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.RateLimited);
        failure.NativeCode.Should().Be("RESOURCE_EXHAUSTED");
        failure.RetryAfter.Should().Be(TimeSpan.FromMilliseconds(1500));
        failure.Message.Should().Contain("HTTP 429");
        GeminiWire.Posts(server).Should().ContainSingle();
    }

    [Fact]
    public async Task A_cancelled_stream_throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.Gemini(
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"one"}]}}]}""",
            """{"candidates":[{"content":{"role":"model","parts":[{"text":" two"}]},"finishReason":"STOP"}]}""")));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var act = async () =>
        {
            await foreach (var _ in host.Adapter.Stream(Ask("go"), cts.Token)) await cts.CancelAsync();
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task A_non_success_before_the_first_event_throws_before_any_delta()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        // Scripted on the path the unknown model produces: an unscripted path answers 599, which would make this
        // a test of the wire server and not of the adapter.
        server.Enqueue("POST", "/v1beta/models/gemini-0-nope:streamGenerateContent", AiWireResponse.Json(
            404, GeminiWire.GoogleError(404, "NOT_FOUND", "models/gemini-0-nope is not found for API version v1beta.")));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var act = async () =>
        {
            await foreach (var _ in host.Adapter.Stream(Ask("go", "gemini-0-nope"), ct))
            {
            }
        };

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.NotFound);
        failure.Message.Should().Contain("HTTP 404");
        GeminiWire.Posts(server).Should().ContainSingle().Which.Path.Should().Be("/v1beta/models/gemini-0-nope:streamGenerateContent");
    }

    private static async Task<List<AiChatChunk>> Collect(IAsyncEnumerable<AiChatChunk> stream)
    {
        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in stream) chunks.Add(chunk);
        return chunks;
    }
}
