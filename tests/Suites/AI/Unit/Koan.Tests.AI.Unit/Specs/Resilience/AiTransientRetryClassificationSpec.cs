using System.Net;
using System.Text;
using Koan.AI.Resilience;

namespace Koan.Tests.AI.Unit.Specs.Resilience;

/// <summary>
/// Which HTTP 429 answers the transient retry handler treats as final: a 429 whose vendor code (read by the same parser
/// and classifier <see cref="AiProviderFailure"/> uses) means an exhausted quota or balance, or a rejected credential,
/// is answered after one send with its body and content headers intact; a rate-limit 429, a 429 without a recognised
/// code, and every 503/529 are still retried. Bodies are classified only when they lie wholly within 8 KiB.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiTransientRetryClassificationSpec
{
    private const string Endpoint = "https://provider.test/v1/chat/completions";
    private const string Payload = "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"ping\"}]}";
    private const string JsonMediaType = "application/json";
    private const int Bound = 8192;

    // Harness bound only (not production timing): a handler that ignores cancellation or never reads the body would
    // otherwise hang the cancellation spec; the timeout turns that hang into a red result.
    private const int HangGuardMilliseconds = 30_000;
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The type member is deliberately neutral, so only the code under test decides the classification.
    private static string OpenAiError(string code)
        => "{\"error\":{\"message\":\"Request refused.\",\"type\":\"invalid_request_error\",\"param\":null,\"code\":\""
            + code + "\"}}";

    private static string GlmError(string code)
        => "{\"error\":{\"code\":\"" + code + "\",\"message\":\"Request refused.\"}}";

    public static TheoryData<string, AiProviderFailureKind, string> FinalRateLimits => new()
    {
        { OpenAiError("insufficient_quota"), AiProviderFailureKind.Forbidden, "insufficient_quota" },
        { OpenAiError("billing_error"), AiProviderFailureKind.Forbidden, "billing_error" },
        { OpenAiError("credit_balance_exhausted"), AiProviderFailureKind.Forbidden, "credit_balance_exhausted" },
        { GlmError("1113"), AiProviderFailureKind.Forbidden, "1113" },
        { GlmError("1316"), AiProviderFailureKind.Forbidden, "1316" },
        { GlmError("1317"), AiProviderFailureKind.Forbidden, "1317" },
        { OpenAiError("invalid_api_key"), AiProviderFailureKind.Unauthenticated, "invalid_api_key" }
    };

    [Theory]
    [MemberData(nameof(FinalRateLimits))]
    public async Task Non_transient_429_is_answered_after_one_send_with_its_body_and_content_type_intact(
        string body,
        AiProviderFailureKind kind,
        string code)
    {
        var (client, inner, delay) = Create(
            ScriptedHandler.Answer(429, body),
            ScriptedHandler.Answer(200, "{\"ok\":true}"));

        using var response = await client.PostAsync(Endpoint, Json(), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        inner.Sends.Should().ContainSingle("an exhausted quota or rejected credential does not clear by waiting");
        delay.Waits.Should().BeEmpty();
        response.Content.Headers.ContentType!.MediaType.Should().Be(JsonMediaType);
        response.Content.Headers.ContentType.CharSet.Should().Be("utf-8");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(body);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(body, "the replacement body is replayable");

        var failure = await AiProviderFailure.Create(response, "openai", "Set OPENAI_API_KEY", Ct);
        failure.Kind.Should().Be(kind);
        failure.ProviderErrorCode.Should().Be(code);
        failure.Attempts.Should().Be(1);
    }

    [Theory]
    [InlineData("{\"error\":{\"message\":\"Rate limit reached for requests\",\"type\":\"requests\",\"param\":null,\"code\":\"rate_limit_exceeded\"}}")]
    [InlineData("{\"error\":{\"code\":\"1302\",\"message\":\"Rate limit reached for requests\"}}")]
    [InlineData("{\"error\":{\"code\":\"1305\",\"message\":\"The service may be temporarily overloaded\"}}")]
    [InlineData("{\"error\":{\"code\":\"9999\",\"message\":\"An unknown business code\"}}")]
    [InlineData("{not json")]
    [InlineData("")]
    public async Task Rate_limit_or_unrecognised_429_is_still_retried(string body)
    {
        var (client, inner, delay) = Create(
            ScriptedHandler.Answer(429, body),
            ScriptedHandler.Answer(200, "{\"ok\":true}"));

        using var response = await client.PostAsync(Endpoint, Json(), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
        inner.Sends.Should().OnlyContain(send => send.Body == Payload);
        delay.Waits.Should().ContainSingle();
    }

    [Fact]
    public async Task Rate_limit_429_honours_Retry_After_after_its_body_was_inspected()
    {
        var (client, inner, delay) = Create(
            ScriptedHandler.Answer(429, OpenAiError("rate_limit_exceeded"),
                r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(4))),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
        delay.Waits.Should().Equal(TimeSpan.FromSeconds(4));
    }

    [Theory]
    [InlineData(503)]
    [InlineData(529)]
    public async Task Overload_statuses_are_retried_whatever_their_body_says(int status)
    {
        var (client, inner, _) = Create(
            ScriptedHandler.Answer(status, OpenAiError("insufficient_quota")),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
    }

    [Fact]
    public async Task Declared_body_of_exactly_the_bound_is_classified()
    {
        var body = Pad(OpenAiError("insufficient_quota"), Bound);
        var (client, inner, _) = Create(ScriptedHandler.Answer(429, body), ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        inner.Sends.Should().ContainSingle();
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(body);
    }

    [Fact]
    public async Task Declared_body_over_the_bound_is_not_read_and_the_429_is_retried()
    {
        var (client, inner, delay) = Create(
            ScriptedHandler.Answer(429, Pad(OpenAiError("insufficient_quota"), Bound + 1)),
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2, "a body that cannot be classified whole keeps today's retry");
        delay.Waits.Should().ContainSingle();
    }

    [Fact]
    public async Task Undeclared_body_within_the_bound_is_buffered_with_every_content_header_and_the_original_disposed()
    {
        var body = Pad(GlmError("1113"), Bound);
        var original = new UnsizedContent(Encoding.UTF8.GetBytes(body), JsonMediaType);
        original.Headers.ContentLanguage.Add("en");
        original.Headers.TryAddWithoutValidation("Content-Disposition", "inline");
        var (client, inner, _) = Create(
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = original },
            ScriptedHandler.Answer(200));

        using var response = await client.PostAsync(Endpoint, Json(), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        inner.Sends.Should().ContainSingle();
        original.Disposed.Should().BeTrue("the drained wire content is replaced and released");
        response.Content.Should().NotBeSameAs(original);
        response.Content.Headers.ContentType!.MediaType.Should().Be(JsonMediaType);
        response.Content.Headers.ContentType.CharSet.Should().Be("utf-8");
        response.Content.Headers.ContentLanguage.Should().Equal("en");
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("inline");
        response.Content.Headers.ContentLength.Should().Be(Bound);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(body);

        var failure = await AiProviderFailure.Create(response, "glm", "Set GLM_API_KEY", Ct);
        failure.Kind.Should().Be(AiProviderFailureKind.Forbidden);
        failure.ProviderErrorCode.Should().Be("1113");
    }

    [Fact]
    public async Task Undeclared_body_over_the_bound_is_retried_and_the_partial_read_never_reaches_the_caller()
    {
        var original = new UnsizedContent(Encoding.UTF8.GetBytes(Pad(GlmError("1113"), Bound + 1)), JsonMediaType);
        var (client, inner, _) = Create(
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = original },
            ScriptedHandler.Answer(200, "{\"ok\":true}"));

        using var response = await client.PostAsync(Endpoint, Json(), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
        original.Disposed.Should().BeTrue("the discarded 429 is disposed before the retry");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be("{\"ok\":true}");
    }

    [Fact]
    public async Task Last_attempt_429_is_returned_without_inspection()
    {
        var original = new UnsizedContent(Encoding.UTF8.GetBytes(OpenAiError("insufficient_quota")), JsonMediaType);
        var (client, inner, _) = Create(
            new AiRetryOptions { MaxAttempts = 1 },
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = original });

        using var response = await client.PostAsync(Endpoint, Json(), Ct);

        inner.Sends.Should().ContainSingle();
        original.Disposed.Should().BeFalse();
        response.Content.Should().BeSameAs(original, "a response the handler would not retry is handed over untouched");
    }

    [Fact(Timeout = HangGuardMilliseconds)]
    public async Task Cancellation_while_reading_a_429_body_stops_without_another_send_and_disposes_the_response()
    {
        var stalled = new StalledContent();
        var (client, inner, delay) = Create(
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = stalled },
            ScriptedHandler.Answer(200));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var sending = client.PostAsync(Endpoint, Json(), cancellation.Token);
        await stalled.Reading.WaitAsync(Ct);
        await cancellation.CancelAsync();

        var act = async () => await sending;
        await act.Should().ThrowAsync<OperationCanceledException>();
        inner.Sends.Should().ContainSingle();
        delay.Waits.Should().BeEmpty();
        stalled.Disposed.Should().BeTrue();
    }

    private static string Pad(string json, int bytes)
    {
        json.Length.Should().BeLessThan(bytes);
        return json + new string(' ', bytes - json.Length);
    }

    private static (HttpClient Client, ScriptedHandler Inner, RecordingDelay Delay) Create(
        params Func<HttpRequestMessage, HttpResponseMessage>[] script)
        => Create(new AiRetryOptions(), script);

    private static (HttpClient Client, ScriptedHandler Inner, RecordingDelay Delay) Create(
        AiRetryOptions options,
        params Func<HttpRequestMessage, HttpResponseMessage>[] script)
    {
        var inner = new ScriptedHandler(script);
        var delay = new RecordingDelay();
        var handler = new AiTransientRetryHandler(options, new FixedTimeProvider(Now), delay.Delay) { InnerHandler = inner };
        return (new HttpClient(handler), inner, delay);
    }

    private static StringContent Json() => new(Payload, Encoding.UTF8, JsonMediaType);
}
