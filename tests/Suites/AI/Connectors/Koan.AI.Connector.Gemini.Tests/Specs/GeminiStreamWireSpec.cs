using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.Core.Failures;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// <c>:streamGenerateContent?alt=sse</c> over real SSE framing (one flush per event). The facade cell proves ordered
/// deltas through <c>Ai.Stream</c>; the adapter cells prove what the facade's string projection cannot show: token
/// increments, skipped empty candidates, a blocked prompt, and an error event inside a 200 stream.
/// </summary>
public sealed class GeminiStreamWireSpec
{
    [Fact]
    public async Task Facade_stream_posts_alt_sse_and_yields_text_deltas_in_order_over_crlf_framing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.GeminiCrlf(
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"Koan "}]}}],"modelVersion":"gemini-2.5-flash-001"}""",
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"streams "}]}}]}""",
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"Gemini."}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":3,"candidatesTokenCount":4}}""")));
        await using var host = await AiWireHost.Start(GeminiWire.HostSettings(server), ct);
        using var scope = host.Enter();

        var deltas = new List<string>();
        await foreach (var delta in Ai.Stream("Stream a sentence", ct))
        {
            deltas.Add(delta);
        }

        deltas.Should().Equal("Koan ", "streams ", "Gemini.");
        var exchange = GeminiWire.Posts(server).Should().ContainSingle().Which;
        exchange.Method.Should().Be("POST");
        exchange.Path.Should().Be(GeminiWire.StreamGenerateContentPath);
        exchange.Query.Should().Be(GeminiWire.StreamQuery, "alt=sse is the only query parameter; the key is a header");
        exchange.Header(GeminiWire.ApiKeyHeader).Should().Be(GeminiWire.FakeKey);
        exchange.Header("Accept").Should().Contain("text/event-stream");
        exchange.RequireJson().GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()
            .Should().Be("Stream a sentence");
    }

    [Fact]
    public async Task Cumulative_usage_becomes_increments_and_empty_or_thought_candidates_are_skipped()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(
        [
            AiWireSse.Event(null, """{"candidates":[{"content":{"role":"model","parts":[{"text":"One"}]}}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":1},"modelVersion":"gemini-2.5-flash-001"}"""),
            AiWireSse.Comment("keep-alive"),
            AiWireSse.Event(null, """{"candidates":[{"content":{"role":"model","parts":[{"text":"pondering","thought":true}]}}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":3}}"""),
            AiWireSse.Event(null, """{"candidates":[{"finishReason":"SAFETY","index":0}]}"""),
            AiWireSse.Event(null, """{"candidates":[{"content":{"role":"model","parts":[{"text":", two"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":6}}""")
        ]));
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System);

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in adapter.Stream(new AiChatRequest { Messages = [new AiMessage("user", "Count")] }, ct))
        {
            chunks.Add(chunk);
        }

        chunks.Select(static c => c.DeltaText).Should().Equal("One", ", two");
        chunks.Select(static c => c.Index).Should().Equal(0, 1);
        chunks.Select(static c => c.TokensOutInc).Should().Equal(1, 5);
        chunks.Sum(static c => c.TokensOutInc ?? 0).Should().Be(6, "the increments add up to Gemini's final candidatesTokenCount");
        chunks[0].Model.Should().Be("gemini-2.5-flash-001");
        chunks[1].Model.Should().Be(GeminiWire.ChatModel);
        chunks.Should().OnlyContain(static c => c.AdapterId == "gemini");
        GeminiWire.Posts(server).Should().ContainSingle().Which.Query.Should().Be(GeminiWire.StreamQuery);
    }

    [Fact]
    public async Task A_trailing_usage_only_event_is_emitted_as_a_final_empty_chunk_carrying_the_unreported_tokens()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.Gemini(
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"Hello"}]}}],"usageMetadata":{"promptTokenCount":2,"candidatesTokenCount":2}}""",
            """{"candidates":[{"content":{"role":"model","parts":[{"text":" there"}]}}]}""",
            """{"candidates":[{"content":{"role":"model","parts":[{"text":""}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":2,"candidatesTokenCount":7,"totalTokenCount":9},"modelVersion":"gemini-2.5-flash-002"}""")));
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System);

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in adapter.Stream(new AiChatRequest { Messages = [new AiMessage("user", "Greet")] }, ct))
        {
            chunks.Add(chunk);
        }

        chunks.Select(static c => c.DeltaText).Should().Equal("Hello", " there", string.Empty);
        chunks.Select(static c => c.Index).Should().Equal(0, 1, 2);
        chunks.Select(static c => c.TokensOutInc).Should().Equal(2, null, 5);
        chunks.Sum(static c => c.TokensOutInc ?? 0).Should().Be(7, "the closing usage-only event's count is not dropped");
        chunks[2].Model.Should().Be("gemini-2.5-flash-002");
        chunks.Should().OnlyContain(static c => c.AdapterId == "gemini");
    }

    [Fact]
    public async Task A_blocked_prompt_in_the_stream_throws_an_invalid_request_failure_instead_of_ending_empty()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.Gemini(
            """{"promptFeedback":{"blockReason":"PROHIBITED_CONTENT"},"usageMetadata":{"promptTokenCount":4,"totalTokenCount":4}}""")));
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System);

        var received = new List<string?>();
        var act = async () =>
        {
            await foreach (var chunk in adapter.Stream(new AiChatRequest { Messages = [new AiMessage("user", "blocked?")] }, ct))
            {
                received.Add(chunk.DeltaText);
            }
        };

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.Meaning.FamilyKind.Should().Be(AiFailureKind.Blocked);
        failure.RetrySafe.Should().BeFalse();
        failure.NodeId.Should().Be(AiFailure.NodeIdOf("gemini"));
        failure.Message.Should().Contain("blocked the prompt").And.NotContain("HTTP ", "a blocked prompt carries no status");
        failure.NativeCode.Should().Be("PROHIBITED_CONTENT");
        failure.Message.Should().Contain("blockReason PROHIBITED_CONTENT");
        received.Should().BeEmpty();
    }

    [Fact]
    public async Task An_error_event_inside_a_200_stream_throws_the_classified_failure_after_earlier_deltas()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.StreamGenerateContentPath, AiWireResponse.Sse(AiWireSse.Gemini(
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"partial"}]}}]}""",
            GeminiWire.GoogleError(503, "UNAVAILABLE", "The model is overloaded. Please try again later."))));
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System);

        var received = new List<string?>();
        var act = async () =>
        {
            await foreach (var chunk in adapter.Stream(new AiChatRequest { Messages = [new AiMessage("user", "go")] }, ct))
            {
                received.Add(chunk.DeltaText);
            }
        };

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Overloaded);
        failure.Message.Should().Contain("HTTP 503");
        failure.NativeCode.Should().Be("UNAVAILABLE");
        received.Should().Equal("partial");
        GeminiWire.Posts(server).Should().ContainSingle("a failure after the headers of a 200 is never retried");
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
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System);

        var act = async () =>
        {
            await foreach (var _ in adapter.Stream(new AiChatRequest { Messages = [new AiMessage("user", "go")], Model = "gemini-0-nope" }, ct))
            {
            }
        };

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.NotFound);
        failure.Message.Should().Contain("HTTP 404");
        GeminiWire.Posts(server).Should().ContainSingle().Which.Path.Should().Be("/v1beta/models/gemini-0-nope:streamGenerateContent");
    }
}
