using Koan.Core.Failures;
using System.Net;
using System.Text;
using Koan.AI.Resilience;

namespace Koan.Tests.AI.Unit.Specs.Resilience;

/// <summary>
/// The transient retry owner for hosted AI providers: what is retried (429/503/529 only), how long it waits
/// (Retry-After seconds or HTTP-date, else doubling backoff, always capped), how often (bounded attempts), and when it
/// must not retry (disabled, non-replayable content). Waits are recorded through the handler's delay seam, never timed.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiTransientRetryHandlerSpec
{
    private const string Endpoint = "https://provider.test/v1/chat/completions";
    private const string Payload = "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"ping\"}]}";
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    [InlineData(529)]
    public async Task Transient_status_is_retried_and_the_same_payload_is_sent_again(int status)
    {
        var (client, inner, delay) = Create(new AiRetryOptions(),
            ScriptedHandler.Answer(status),
            ScriptedHandler.Answer(200, "{\"ok\":true}"));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
        inner.Sends.Should().OnlyContain(send => send.Body == Payload && send.Uri!.ToString() == Endpoint);
        delay.Waits.Should().Equal(TimeSpan.FromMilliseconds(1000));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(502)]
    public async Task Non_transient_status_is_returned_after_one_send(int status)
    {
        var (client, inner, delay) = Create(new AiRetryOptions(), ScriptedHandler.Answer(status));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        ((int)response.StatusCode).Should().Be(status);
        inner.Sends.Should().ContainSingle();
        delay.Waits.Should().BeEmpty();
    }

    [Fact]
    public async Task Retry_after_delta_seconds_is_honoured_then_backoff_doubles_without_a_hint()
    {
        var (client, inner, delay) = Create(new AiRetryOptions { MaxAttempts = 3 },
            ScriptedHandler.RetryAfterSeconds(429, 7),
            ScriptedHandler.Answer(503),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(3);
        delay.Waits.Should().Equal(TimeSpan.FromSeconds(7), TimeSpan.FromMilliseconds(2000));
    }

    [Fact]
    public async Task Retry_after_http_date_is_measured_from_the_injected_clock()
    {
        var (client, _, delay) = Create(new AiRetryOptions(),
            ScriptedHandler.RetryAfterDate(503, Now.AddSeconds(12)),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        delay.Waits.Should().Equal(TimeSpan.FromSeconds(12));
    }

    [Fact]
    public async Task Retry_after_date_in_the_past_retries_without_waiting()
    {
        var (client, _, delay) = Create(new AiRetryOptions(),
            ScriptedHandler.RetryAfterDate(429, Now.AddMinutes(-5)),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        delay.Waits.Should().Equal(TimeSpan.Zero);
    }

    [Fact]
    public async Task Retry_after_longer_than_the_maximum_is_capped_for_seconds_and_dates()
    {
        var (client, _, delay) = Create(new AiRetryOptions { MaxAttempts = 3, MaxDelaySeconds = 30 },
            ScriptedHandler.RetryAfterSeconds(429, 120),
            ScriptedHandler.RetryAfterDate(429, Now.AddHours(1)),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        delay.Waits.Should().Equal(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Backoff_doubles_per_retry_and_is_capped_by_the_maximum_delay()
    {
        var (client, inner, delay) = Create(new AiRetryOptions { MaxAttempts = 5, BaseDelayMilliseconds = 1000, MaxDelaySeconds = 3 },
            ScriptedHandler.Answer(503),
            ScriptedHandler.Answer(503),
            ScriptedHandler.Answer(503),
            ScriptedHandler.Answer(503),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(5);
        delay.Waits.Should().Equal(
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(3),
            TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Attempts_are_bounded_and_the_last_transient_answer_is_returned_with_its_count()
    {
        var (client, inner, delay) = Create(new AiRetryOptions { MaxAttempts = 3 },
            ScriptedHandler.Answer(429, "{\"error\":{\"message\":\"slow down\",\"type\":\"requests\",\"code\":\"rate_limit_exceeded\"}}"),
            ScriptedHandler.Answer(429, "{\"error\":{\"message\":\"slow down\",\"type\":\"requests\",\"code\":\"rate_limit_exceeded\"}}"),
            ScriptedHandler.Answer(429, "{\"error\":{\"message\":\"slow down\",\"type\":\"requests\",\"code\":\"rate_limit_exceeded\"}}"),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        inner.Sends.Should().HaveCount(3, "MaxAttempts counts the first send");
        delay.Waits.Should().HaveCount(2);

        var failure = await AiProviderFailure.Create(response, "openai", "Set OPENAI_API_KEY", TestContext.Current.CancellationToken);
        failure.Kind.Should().Be(AdapterFailureKind.RateLimited);
        failure.Attempts.Should().Be(3);
        failure.Message.Should().Contain("3 time(s)").And.Contain("Koan:Ai:Retry");
    }

    [Fact]
    public async Task Max_attempts_of_one_never_retries()
    {
        var (client, inner, delay) = Create(new AiRetryOptions { MaxAttempts = 1 },
            ScriptedHandler.Answer(503),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        inner.Sends.Should().ContainSingle();
        delay.Waits.Should().BeEmpty();
    }

    [Fact]
    public async Task Disabled_policy_sends_once()
    {
        var (client, inner, delay) = Create(new AiRetryOptions { Enabled = false },
            ScriptedHandler.Answer(429),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        inner.Sends.Should().ContainSingle();
        delay.Waits.Should().BeEmpty();
    }

    [Fact]
    public async Task Non_replayable_stream_content_is_sent_once()
    {
        var (client, inner, delay) = Create(new AiRetryOptions(),
            ScriptedHandler.Answer(503),
            ScriptedHandler.Answer(200));

        using var content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(Payload)));
        using var response = await client.PostAsync(Endpoint, content, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        inner.Sends.Should().ContainSingle().Which.Body.Should().Be(Payload);
        delay.Waits.Should().BeEmpty();
    }

    [Fact]
    public async Task Multipart_of_byte_content_is_replayable()
    {
        var (client, inner, _) = Create(new AiRetryOptions(),
            ScriptedHandler.Answer(429),
            ScriptedHandler.Answer(200));

        using var form = new MultipartFormDataContent("koan-boundary")
        {
            { new StringContent("whisper-1"), "model" },
            { new ByteArrayContent([1, 2, 3]), "file", "a.wav" }
        };
        using var response = await client.PostAsync(Endpoint, form, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
        inner.Sends[1].Body.Should().Be(inner.Sends[0].Body);
    }

    [Fact]
    public async Task A_success_is_returned_after_its_headers_without_a_second_send()
    {
        var (client, inner, delay) = Create(new AiRetryOptions(),
            ScriptedHandler.Answer(200, "data: {}\n\n"),
            ScriptedHandler.Answer(200));

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = Json() };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().ContainSingle();
        delay.Waits.Should().BeEmpty();
    }

    [Fact]
    public async Task Cancellation_during_a_wait_stops_without_another_send()
    {
        var delay = new RecordingDelay { BlockUntilCancelled = true };
        var inner = new ScriptedHandler(ScriptedHandler.RetryAfterSeconds(429, 20), ScriptedHandler.Answer(200));
        var handler = new AiTransientRetryHandler(new AiRetryOptions(), new FixedTimeProvider(Now), delay.Delay) { InnerHandler = inner };
        using var client = new HttpClient(handler);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var sending = client.PostAsync(Endpoint, Json(), cancellation.Token);
        await delay.Waiting.WaitAsync(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        var act = async () => await sending;
        await act.Should().ThrowAsync<OperationCanceledException>();
        inner.Sends.Should().ContainSingle();
        delay.Waits.Should().Equal(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Public_constructor_waits_through_the_time_provider_and_retries()
    {
        // Non-zero waits: Task.Delay short-circuits a zero wait without consulting the provider, so only real due
        // times prove the handler waits on the injected clock rather than the system one.
        var clock = new TimerRecordingTimeProvider(Now);
        var inner = new ScriptedHandler(
            ScriptedHandler.RetryAfterSeconds(429, 7),
            ScriptedHandler.Answer(503),
            ScriptedHandler.Answer(200));
        var handler = new AiTransientRetryHandler(new AiRetryOptions { BaseDelayMilliseconds = 250 }, clock)
        {
            InnerHandler = inner
        };
        using var client = new HttpClient(handler);

        using var response = await client.PostAsync(Endpoint, Json(), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(3);
        // First wait honours Retry-After; second is the doubled backoff for the second failed attempt (250 ms * 2).
        clock.DueTimes.Should().Equal(TimeSpan.FromSeconds(7), TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public void Factory_client_puts_the_retry_handler_over_sockets_and_keeps_the_timeout()
    {
        using var client = AiHttpClientFactory.Create(new AiRetryOptions(), TimeProvider.System, TimeSpan.FromSeconds(42), new Uri("https://provider.test/"));

        client.Timeout.Should().Be(TimeSpan.FromSeconds(42));
        client.BaseAddress.Should().Be(new Uri("https://provider.test/"));

        var handler = AiHttpClientFactory.CreateHandler(new AiRetryOptions(), TimeProvider.System);
        handler.Should().BeOfType<AiTransientRetryHandler>()
            .Which.InnerHandler.Should().BeOfType<SocketsHttpHandler>()
            .Which.UseCookies.Should().BeFalse();
        handler.Dispose();
    }

    private static (HttpClient Client, ScriptedHandler Inner, RecordingDelay Delay) Create(
        AiRetryOptions options,
        params Func<HttpRequestMessage, HttpResponseMessage>[] script)
    {
        var inner = new ScriptedHandler(script);
        var delay = new RecordingDelay();
        var handler = new AiTransientRetryHandler(options, new FixedTimeProvider(Now), delay.Delay) { InnerHandler = inner };
        return (new HttpClient(handler), inner, delay);
    }

    private static StringContent Json() => new(Payload, Encoding.UTF8, "application/json");
}
