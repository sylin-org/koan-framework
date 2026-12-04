using Koan.Core.Failures;
using Koan.Core.Http;
using System.Net;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.AI.Web.Tests.Support;
using Xunit;

namespace Koan.AI.Web.Tests;

/// <summary>
/// <c>POST /ai/chat/stream</c> as a real <c>text/event-stream</c>: exact framing of ordered text deltas, how the stream
/// ends, client cancellation reaching the adapter, and the two failure boundaries (before the first byte a Problem,
/// after it a broken stream).
/// </summary>
public sealed class AiChatStreamProjectionSpec
{
    private const string StreamBody = """
        { "messages": [ { "role": "user", "content": "Count to three" } ], "model": "alpha-chat-fast" }
        """;

    [Fact]
    public async Task Stream_writes_each_non_empty_delta_as_an_ordered_message_event_and_ends_with_the_response()
    {
        var alpha = new StubAiAdapter("alpha") { OnStream = (request, ct) => Deltas(request, ct, "Hel", "", "lo", " world") };
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, [alpha], configureServices: null, settings: null);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var response = await client.SendAsync(
            AiWebWire.Post("/ai/chat/stream", StreamBody, AiWebWire.EventStreamMediaType),
            HttpCompletionOption.ResponseHeadersRead,
            ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.EventStreamMediaType);
        response.Headers.CacheControl?.NoCache.Should().BeTrue();

        var body = await response.Content.ReadAsStringAsync(ct);

        // The exact wire: one "message" event per non-empty delta, in order; the empty delta is not written; a
        // leading space in a delta survives because the writer puts one separator space after "data:". There is no
        // terminal event: the stream ends when the response completes.
        body.Should().Be("event: message\ndata: Hel\n\nevent: message\ndata: lo\n\nevent: message\ndata:  world\n\n");
        AiWebWire.ParseFrames(body).Should().Equal(
            new AiWebSseFrame("message", "Hel"),
            new AiWebSseFrame("message", "lo"),
            new AiWebSseFrame("message", " world"));

        var received = alpha.StreamRequests.Should().ContainSingle().Subject;
        received.Messages.Select(m => (m.Role, m.Content)).Should().Equal(("user", "Count to three"));
        received.Model.Should().Be("alpha-chat-fast");
        received.InternalConnectionString.Should().Be(AiWebTestSources.MemberUrl("alpha"));
        alpha.ChatRequests.Should().BeEmpty("streaming never falls back to the non-streaming call");
    }

    [Fact]
    public async Task Client_cancellation_after_the_first_event_cancels_the_adapter_stream()
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var alpha = new StubAiAdapter("alpha") { OnStream = (request, ct) => FirstThenWait(request, cancelled, ct) };
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, [alpha], configureServices: null, settings: null);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);

        using var response = await client.SendAsync(
            AiWebWire.Post("/ai/chat/stream", StreamBody, AiWebWire.EventStreamMediaType),
            HttpCompletionOption.ResponseHeadersRead,
            caller.Token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        await using (var stream = await response.Content.ReadAsStreamAsync(ct))
        using (var reader = new StreamReader(stream))
        {
            var first = await AiWebWire.ReadFrame(reader, ct);
            first.Should().Be(new AiWebSseFrame("message", "first"));

            // The caller walks away mid-stream.
            await caller.CancelAsync();
        }

        response.Dispose();

        // A guard so a regression fails instead of hanging; no duration is asserted.
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        cancelled.Task.IsCompletedSuccessfully.Should().BeTrue("the adapter observed the client leaving through its token");
    }

    [Theory]
    [InlineData(AiWebTestHost.Development)]
    [InlineData(AiWebTestHost.Production)]
    public async Task A_provider_failure_before_the_first_delta_answers_the_mapped_Problem_instead_of_an_event_stream(string environment)
    {
        var failure = AiFailure.Create(
            new HttpFailure
            {
                Meaning = AdapterFailureKind.RateLimited,
                Status = HttpStatusCode.TooManyRequests,
                NativeCode = "rate_limit_exceeded",
                RetryAfter = TimeSpan.FromSeconds(4),
                Attempts = 3,
                Capture = $$$"""{"error":{"message":"Rate limit reached for key {{{AiWebWire.FakeKey}}}","type":"requests","code":"rate_limit_exceeded"}}"""
            },
            "openai",
            "Set OPENAI_API_KEY.");
        var alpha = new StubAiAdapter("alpha") { OnStream = (_, ct) => ThrowBeforeFirst(failure, ct) };
        await using var host = await AiWebTestHost.Start(
            environment,
            [alpha],
            configureServices: null,
            settings: new Dictionary<string, string?> { ["Koan:AI:Web:AllowAnonymousInProduction"] = "true" });
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var response = await client.SendAsync(
            AiWebWire.Post("/ai/chat/stream", StreamBody, AiWebWire.EventStreamMediaType),
            HttpCompletionOption.ResponseHeadersRead,
            ct);

        alpha.StreamRequests.Should().ContainSingle("the adapter was reached before the stream opened");
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
        AiWebWire.Header(response, "Retry-After").Should().Be("4");

        var text = await response.Content.ReadAsStringAsync(ct);
        text.Should().NotContain(AiWebWire.FakeKey);
        AiWebWire.HeaderLines(response).Should().NotContain(line => line.Contains(AiWebWire.FakeKey));

        using var document = System.Text.Json.JsonDocument.Parse(text);
        var problem = document.RootElement;
        problem.GetProperty("status").GetInt32().Should().Be(429);
        problem.GetProperty("word").GetString().Should().Be("provider-rate-limited");
        if (environment == AiWebTestHost.Development)
        {
            problem.GetProperty("detail").GetString().Should().Be(failure.Message);
            problem.GetProperty("errors").GetProperty("providerCode")[0].GetString().Should().Be("rate_limit_exceeded");
        }
        else
        {
            problem.GetProperty("detail").GetString().Should().Be("The AI provider is rate limiting this server. Try again later.");
            problem.TryGetProperty("errors", out _).Should().BeFalse();
        }
    }

    [Fact]
    public async Task A_provider_failure_after_the_first_delta_breaks_the_open_stream_without_writing_a_Problem()
    {
        var profile = new HttpProfile
        {
            Timeout = TimeSpan.FromSeconds(1),
            Failures = new FailureMap(("overloaded_error", AdapterFailureKind.Overloaded)),
            ReadCodes = static _ => ["overloaded_error"]
        };
        AiFailure.TryCreateFromStreamEvent(
                "anthropic",
                "Set ANTHROPIC_API_KEY.",
                "error",
                $$$"""{"type":"error","error":{"type":"overloaded_error","message":"Overloaded; key {{{AiWebWire.FakeKey}}}"}}""",
                out var failure,
                profile)
            .Should().BeTrue();
        var alpha = new StubAiAdapter("alpha") { OnStream = (request, ct) => FirstThenThrow(request, failure!, ct) };
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Development, [alpha], configureServices: null, settings: null);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var response = await client.SendAsync(
            AiWebWire.Post("/ai/chat/stream", StreamBody, AiWebWire.EventStreamMediaType),
            HttpCompletionOption.ResponseHeadersRead,
            ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the status line was sent with the first delta");
        response.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.EventStreamMediaType);

        var frames = new List<AiWebSseFrame>();
        var broken = false;
        await using (var stream = await response.Content.ReadAsStreamAsync(ct))
        using (var reader = new StreamReader(stream))
        {
            try
            {
                while (await AiWebWire.ReadFrame(reader, ct) is { } frame)
                {
                    frames.Add(frame);
                }
            }
            catch (Exception exception) when (exception is IOException or HttpRequestException)
            {
                broken = true;
            }
        }

        // Whether the delta written before the failure is still readable once the transport aborts is the
        // transport's business (TestServer discards it; a socket usually delivers it). What the projection owns is
        // that nothing other than that delta was ever written.
        frames.Should().BeSubsetOf([new AiWebSseFrame("message", "partial")]);
        frames.Should().NotContain(frame => frame.Data.Contains(AiWebWire.FakeKey) || frame.Data.Contains("provider"));
        broken.Should().BeTrue(
            "the projection writes no terminal event, so only a broken transport tells the reader the answer was truncated");
    }

    private static async IAsyncEnumerable<AiChatChunk> Deltas(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct,
        params string[] deltas)
    {
        for (var index = 0; index < deltas.Length; index++)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            yield return new AiChatChunk { DeltaText = deltas[index], Index = index, Model = request.Model };
        }
    }

    private static async IAsyncEnumerable<AiChatChunk> FirstThenWait(
        AiChatRequest request,
        TaskCompletionSource cancelled,
        [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new AiChatChunk { DeltaText = "first", Index = 0, Model = request.Model };
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled.TrySetResult();
            throw;
        }

        yield return new AiChatChunk { DeltaText = "never", Index = 1, Model = request.Model };
    }

    private static async IAsyncEnumerable<AiChatChunk> ThrowBeforeFirst(
        AdapterFailureException failure,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        if (failure is not null)
        {
            throw failure;
        }

        yield break;
    }

    private static async IAsyncEnumerable<AiChatChunk> FirstThenThrow(
        AiChatRequest request,
        AdapterFailureException failure,
        [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new AiChatChunk { DeltaText = "partial", Index = 0, Model = request.Model };
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        throw failure;
    }
}
