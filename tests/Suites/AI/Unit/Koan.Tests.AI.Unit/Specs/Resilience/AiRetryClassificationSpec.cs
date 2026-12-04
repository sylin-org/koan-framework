using Koan.AI.Connectors.Testing;
using Koan.Core.Failures;
using Koan.Core.Http;
using System.Net;
using System.Text;
using Koan.AI.Resilience;

namespace Koan.Tests.AI.Unit.Specs.Resilience;

/// <summary>
/// Which failed answers a hosted AI connector's <see cref="AdapterHttp"/> retries, as decided by the kind the AI
/// profile (<see cref="AiFailure.Profile"/>) gives them: a 429 whose vendor code means an exhausted quota or
/// balance, or a rejected credential, fails after one send; a rate-limit 429, a 429 without a recognised code, and an
/// overload status with a neutral body are retried. A body is classified only when it lies wholly within 8 KiB.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiRetryClassificationSpec
{
    private const string Endpoint = "https://provider.test/v1/chat/completions";
    private const string Payload = "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"ping\"}]}";
    private const string JsonMediaType = "application/json";
    private const int Bound = 8192;

    // Harness bound only (not production timing): a pipeline that ignores cancellation or never reads the body would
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

    public static TheoryData<string, AdapterFailureKind, string> FinalRateLimits => new()
    {
        { OpenAiError("insufficient_quota"), AdapterFailureKind.Forbidden, "insufficient_quota" },
        { OpenAiError("billing_error"), AdapterFailureKind.Forbidden, "billing_error" },
        { OpenAiError("credit_balance_exhausted"), AdapterFailureKind.Forbidden, "credit_balance_exhausted" },
        { GlmError("1113"), AdapterFailureKind.Forbidden, "1113" },
        { GlmError("1316"), AdapterFailureKind.Forbidden, "1316" },
        { GlmError("1317"), AdapterFailureKind.Forbidden, "1317" },
        { OpenAiError("invalid_api_key"), AdapterFailureKind.Unauthenticated, "invalid_api_key" }
    };

    [Theory]
    [MemberData(nameof(FinalRateLimits))]
    public async Task Non_transient_429_fails_after_one_send_with_the_vendor_code(
        string body,
        AdapterFailureKind kind,
        string code)
    {
        var (http, inner, clock) = Create(
            ScriptedHandler.Answer(429, body),
            ScriptedHandler.Answer(200, "{\"ok\":true}"));
        using var owned = http;

        var failure = await Fails(http, clock);

        inner.Sends.Should().ContainSingle("an exhausted quota or rejected credential does not clear by waiting");
        clock.Delays.Should().BeEmpty();
        failure.Kind.Should().Be(kind);
        failure.Message.Should().Contain("HTTP 429");
        failure.NativeCode.Should().Be(code);
    }

    [Theory]
    [InlineData("{\"error\":{\"message\":\"Rate limit reached for requests\",\"type\":\"requests\",\"param\":null,\"code\":\"rate_limit_exceeded\"}}")]
    [InlineData("{\"error\":{\"code\":\"1302\",\"message\":\"Rate limit reached for requests\"}}")]
    [InlineData("{\"error\":{\"code\":\"1305\",\"message\":\"The service may be temporarily overloaded\"}}")]
    [InlineData("{\"error\":{\"code\":\"9999\",\"message\":\"An unknown business code\"}}")]
    [InlineData("{not json")]
    [InlineData("")]
    public async Task Rate_limit_or_unrecognised_429_is_retried_with_the_same_payload(string body)
    {
        var (http, inner, clock) = Create(
            ScriptedHandler.Answer(429, body),
            ScriptedHandler.Answer(200, "{\"ok\":true}"));
        using var owned = http;

        using var response = await Post(http, clock);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
        inner.Sends.Should().OnlyContain(send => send.Body == Payload);
        clock.Delays.Should().ContainSingle();
    }

    [Fact]
    public async Task Rate_limit_429_honours_Retry_After_after_its_body_was_inspected()
    {
        var (http, inner, clock) = Create(
            ScriptedHandler.Answer(429, OpenAiError("rate_limit_exceeded"),
                r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(4))),
            ScriptedHandler.Answer(200));
        using var owned = http;

        using var response = await Post(http, clock);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
        clock.Delays.Should().Equal(TimeSpan.FromSeconds(4));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(529)]
    public async Task Overload_and_server_statuses_with_a_neutral_body_are_retried(int status)
    {
        var (http, inner, clock) = Create(ScriptedHandler.Answer(status, string.Empty), ScriptedHandler.Answer(200));
        using var owned = http;

        using var response = await Post(http, clock);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
    }

    [Fact]
    public async Task The_kind_decides_so_an_overload_status_carrying_an_exhausted_quota_is_not_retried()
    {
        var (http, inner, clock) = Create(ScriptedHandler.Answer(503, OpenAiError("insufficient_quota")), ScriptedHandler.Answer(200));
        using var owned = http;

        var failure = await Fails(http, clock);

        inner.Sends.Should().ContainSingle();
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
    }

    [Fact]
    public async Task Declared_body_of_exactly_the_bound_is_classified()
    {
        var body = Pad(OpenAiError("insufficient_quota"), Bound);
        var (http, inner, clock) = Create(ScriptedHandler.Answer(429, body), ScriptedHandler.Answer(200));
        using var owned = http;

        var failure = await Fails(http, clock);

        inner.Sends.Should().ContainSingle();
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
    }

    [Fact]
    public async Task Declared_body_over_the_bound_is_not_read_and_the_429_is_retried()
    {
        var (http, inner, clock) = Create(
            ScriptedHandler.Answer(429, Pad(OpenAiError("insufficient_quota"), Bound + 1)),
            ScriptedHandler.Answer(200));
        using var owned = http;

        using var response = await Post(http, clock);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2, "a body that cannot be classified whole keeps the status's meaning");
        clock.Delays.Should().ContainSingle();
    }

    [Fact]
    public async Task Undeclared_body_within_the_bound_is_classified_and_the_original_disposed()
    {
        var body = Pad(GlmError("1113"), Bound);
        var original = new UnsizedContent(Encoding.UTF8.GetBytes(body), JsonMediaType);
        var (http, inner, clock) = Create(
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = original },
            ScriptedHandler.Answer(200));
        using var owned = http;

        var failure = await Fails(http, clock);

        inner.Sends.Should().ContainSingle();
        original.Disposed.Should().BeTrue("the drained wire content is replaced and released");
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
        failure.NativeCode.Should().Be("1113");
    }

    [Fact]
    public async Task Undeclared_body_over_the_bound_is_retried_and_the_partial_read_never_reaches_the_caller()
    {
        var original = new UnsizedContent(Encoding.UTF8.GetBytes(Pad(GlmError("1113"), Bound + 1)), JsonMediaType);
        var (http, inner, clock) = Create(
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = original },
            ScriptedHandler.Answer(200, "{\"ok\":true}"));
        using var owned = http;

        using var response = await Post(http, clock);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        inner.Sends.Should().HaveCount(2);
        original.Disposed.Should().BeTrue("the discarded 429 is disposed before the retry");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be("{\"ok\":true}");
    }

    [Fact]
    public async Task One_attempt_sends_once_and_the_failure_still_reads_the_vendor_code()
    {
        var (http, inner, clock) = Create(
            new AiRetryOptions { MaxAttempts = 1 },
            ScriptedHandler.Answer(429, OpenAiError("rate_limit_exceeded")));
        using var owned = http;

        var failure = await Fails(http, clock);

        inner.Sends.Should().ContainSingle();
        clock.Delays.Should().BeEmpty();
        failure.Kind.Should().Be(AdapterFailureKind.RateLimited);
        failure.NativeCode.Should().Be("rate_limit_exceeded");
        failure.Message.Should().Contain("sent the request 1 time(s)");
    }

    [Fact(Timeout = HangGuardMilliseconds)]
    public async Task Cancellation_while_reading_a_429_body_stops_without_another_send_and_disposes_the_response()
    {
        var stalled = new StalledContent();
        var (http, inner, clock) = Create(
            _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = stalled },
            ScriptedHandler.Answer(200));
        using var owned = http;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var sending = http.Send(Request(), RetryScope.Safe, ct: cancellation.Token);
        await stalled.Reading.WaitAsync(Ct);
        await cancellation.CancelAsync();

        var act = async () => await sending;
        await act.Should().ThrowAsync<OperationCanceledException>();
        inner.Sends.Should().ContainSingle();
        clock.Delays.Should().BeEmpty();
        stalled.Disposed.Should().BeTrue();
    }

    private static string Pad(string json, int bytes)
    {
        json.Length.Should().BeLessThan(bytes);
        return json + new string(' ', bytes - json.Length);
    }

    private static (AdapterHttp Http, ScriptedHandler Inner, WaitRecordingClock Clock) Create(
        params Func<HttpRequestMessage, HttpResponseMessage>[] script)
        => Create(new AiRetryOptions(), script);

    private static (AdapterHttp Http, ScriptedHandler Inner, WaitRecordingClock Clock) Create(
        AiRetryOptions options,
        params Func<HttpRequestMessage, HttpResponseMessage>[] script)
    {
        var inner = new ScriptedHandler(script);
        var clock = new WaitRecordingClock(Now);
        var http = AdapterHttp.Create(
            AiFailure.Profile("openai", "Set OPENAI_API_KEY", options, TimeSpan.FromMinutes(2), AiFailureTestMap.Map, AiFailureTestMap.Codes),
            new Uri("https://provider.test/"),
            credential: null,
            clock,
            inner);
        return (http, inner, clock);
    }

    private static HttpRequestMessage Request()
        => new(HttpMethod.Post, Endpoint) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Payload)) };

    private static Task<HttpResponseMessage> Post(AdapterHttp http, WaitRecordingClock clock)
        => clock.Drive(http.Send(Request(), RetryScope.Safe, ct: Ct), Ct);

    private static async Task<AdapterFailureException> Fails(AdapterHttp http, WaitRecordingClock clock)
    {
        var act = () => Post(http, clock);
        return (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
    }
}
