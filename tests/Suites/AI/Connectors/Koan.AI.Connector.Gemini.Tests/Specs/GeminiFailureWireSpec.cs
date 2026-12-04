using Koan.Core.Failures;
using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// Google error bodies reach the caller as one classified <see cref="AdapterFailureException"/>, read by Gemini's own
/// codes; 429 and 503 are retried by the node's client, waiting what the provider asked (a <c>Retry-After</c> header,
/// else the body's <c>RetryInfo</c>, never longer than <c>MaxDelaySeconds</c>) on the host's clock.
/// </summary>
public sealed class GeminiFailureWireSpec
{
    private static AiChatRequest Hello() => new() { Messages = [new AiMessage("user", "hello")] };

    [Theory]
    [InlineData(429, "RESOURCE_EXHAUSTED", null, AdapterFailureKind.RateLimited, "RESOURCE_EXHAUSTED")]
    [InlineData(503, "UNAVAILABLE", null, AdapterFailureKind.Overloaded, "UNAVAILABLE")]
    [InlineData(401, "UNAUTHENTICATED", null, AdapterFailureKind.Unauthenticated, "UNAUTHENTICATED")]
    [InlineData(403, "PERMISSION_DENIED", null, AdapterFailureKind.Forbidden, "PERMISSION_DENIED")]
    [InlineData(400, "INVALID_ARGUMENT", null, AdapterFailureKind.InvalidRequest, "INVALID_ARGUMENT")]
    [InlineData(400, "FAILED_PRECONDITION", null, AdapterFailureKind.InvalidRequest, "FAILED_PRECONDITION")]
    [InlineData(404, "NOT_FOUND", null, AdapterFailureKind.NotFound, "NOT_FOUND")]
    [InlineData(400, "INVALID_ARGUMENT", "API_KEY_INVALID", AdapterFailureKind.Unauthenticated, "API_KEY_INVALID")]
    [InlineData(500, "INTERNAL", null, AdapterFailureKind.Transient, "INTERNAL")]
    [InlineData(504, "DEADLINE_EXCEEDED", null, AdapterFailureKind.Timeout, "DEADLINE_EXCEEDED")]
    public async Task Each_google_error_status_maps_to_one_classified_failure(
        int status,
        string googleStatus,
        string? reason,
        AdapterFailureKind expectedKind,
        string expectedCode)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            status, GeminiWire.GoogleError(status, googleStatus, "Scripted failure.", reason)));
        var clock = new WaitRecordingClock();
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry, clock);

        var failure = (await Chat(host, clock, ct)).Which;

        failure.NodeId.Should().Be(AiFailure.NodeIdOf("gemini"));
        failure.Kind.Should().Be(expectedKind);
        failure.NativeCode.Should().Be(expectedCode);
        failure.Message.Should().Contain("AI provider 'gemini'").And.Contain($"HTTP {status}");
        GeminiWire.Posts(server).Should().ContainSingle("a no-retry profile sends the request once");
    }

    [Fact]
    public async Task Resource_exhausted_carries_the_retryInfo_delay_from_the_body()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            429, GeminiWire.GoogleError(429, "RESOURCE_EXHAUSTED", "Quota exceeded for metric generate_content_requests.", retryDelay: "21s")));
        var clock = new WaitRecordingClock();
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry, clock);

        var failure = (await Chat(host, clock, ct)).Which;

        failure.Kind.Should().Be(AdapterFailureKind.RateLimited);
        failure.RetryAfter.Should().Be(TimeSpan.FromSeconds(21));
        failure.Kind.IsTransient().Should().BeTrue();
        failure.Message.Should().Contain("Koan:Ai:Retry").And.Contain("wait 21 s");
    }

    [Fact]
    public async Task Without_retry_after_the_retry_waits_the_retryInfo_delay_the_body_states()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            429, GeminiWire.GoogleError(429, "RESOURCE_EXHAUSTED", "Quota exceeded.", retryDelay: "3.5s")));
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("after the stated wait", 3, 3)));
        var clock = new WaitRecordingClock();
        await using var host = await GeminiHost.Start(server, static settings =>
        {
            settings["Koan:Ai:Retry:MaxAttempts"] = "2";
            settings["Koan:Ai:Retry:BaseDelayMilliseconds"] = "250";
            settings["Koan:Ai:Retry:MaxDelaySeconds"] = "10";
        }, clock);

        var response = await clock.Drive(host.Adapter.Chat(Hello(), ct), ct);

        response.Text.Should().Be("after the stated wait");
        clock.Delays.Should().Equal(TimeSpan.FromSeconds(3.5));
        GeminiWire.Posts(server).Should().HaveCount(2);
    }

    [Fact]
    public async Task A_stated_wait_longer_than_MaxDelaySeconds_is_cut_to_it()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            429, GeminiWire.GoogleError(429, "RESOURCE_EXHAUSTED", "Quota exceeded.", retryDelay: "45s")));
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("after the capped wait", 3, 3)));
        var clock = new WaitRecordingClock();
        await using var host = await GeminiHost.Start(server, static settings =>
        {
            settings["Koan:Ai:Retry:MaxAttempts"] = "2";
            settings["Koan:Ai:Retry:MaxDelaySeconds"] = "4";
        }, clock);

        var response = await clock.Drive(host.Adapter.Chat(Hello(), ct), ct);

        response.Text.Should().Be("after the capped wait");
        clock.Delays.Should().Equal(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task A_retry_after_header_wins_over_the_body_delay()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
                429, GeminiWire.GoogleError(429, "RESOURCE_EXHAUSTED", "Resource has been exhausted.", retryDelay: "9s"))
            .WithHeader("Retry-After", "7"));
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("after the wait", 3, 3)));
        var clock = new WaitRecordingClock();
        await using var host = await GeminiHost.Start(server, static settings =>
        {
            settings["Koan:Ai:Retry:MaxAttempts"] = "3";
            settings["Koan:Ai:Retry:MaxDelaySeconds"] = "30";
        }, clock);

        var response = await clock.Drive(host.Adapter.Chat(Hello(), ct), ct);

        response.Text.Should().Be("after the wait");
        clock.Delays.Should().Equal(TimeSpan.FromSeconds(7));
        var exchanges = GeminiWire.Posts(server);
        exchanges.Should().HaveCount(2);
        exchanges[1].Body.Should().Be(exchanges[0].Body);
        exchanges.Should().OnlyContain(static e => e.Header(GeminiWire.ApiKeyHeader) == GeminiWire.FakeKey);
    }

    [Theory]
    [InlineData(401, "UNAUTHENTICATED", null)]
    [InlineData(403, "PERMISSION_DENIED", null)]
    [InlineData(400, "INVALID_ARGUMENT", "API_KEY_INVALID")]
    public async Task Credential_failures_name_the_key_settings_and_never_leak_the_key_or_the_body(int status, string googleStatus, string? reason)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        const string echoedBody = "Request body echo: say hello";
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            status,
            GeminiWire.GoogleError(status, googleStatus, $"API key {GeminiWire.FakeKey} not valid. {echoedBody}", reason)));
        var clock = new WaitRecordingClock();
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry, clock);

        var failure = (await Chat(host, clock, ct)).Which;

        failure.Kind.Should().BeOneOf(AdapterFailureKind.Unauthenticated, AdapterFailureKind.Forbidden);
        failure.Message.Should().Contain("Koan:Ai:Gemini:ApiKey")
            .And.Contain(GeminiWire.GeminiKeyVariable)
            .And.Contain(GeminiWire.GoogleKeyVariable);
        failure.Message.Should().NotContain(GeminiWire.FakeKey);
        failure.ToString().Should().NotContain(GeminiWire.FakeKey);

        GeminiWire.Posts(server).Should().ContainSingle().Which.Header(GeminiWire.ApiKeyHeader).Should().Be(GeminiWire.FakeKey,
            "the key did reach the wire, so its absence above is redaction, not omission");
        host.Logs.Lines.Should().OnlyContain(line =>
            !line.Contains(GeminiWire.FakeKey, StringComparison.Ordinal) &&
            !line.Contains(echoedBody, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unavailable_without_any_stated_wait_backs_off_and_reports_the_attempts_when_exhausted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Handle(
            static e => e.Path == GeminiWire.GenerateContentPath,
            static _ => AiWireResponse.Json(503, GeminiWire.GoogleError(503, "UNAVAILABLE", "The model is overloaded.")));
        var clock = new WaitRecordingClock();
        await using var host = await GeminiHost.Start(server, static settings =>
        {
            settings["Koan:Ai:Retry:MaxAttempts"] = "3";
            settings["Koan:Ai:Retry:BaseDelayMilliseconds"] = "250";
            settings["Koan:Ai:Retry:MaxDelaySeconds"] = "30";
        }, clock);

        var failure = (await Chat(host, clock, ct)).Which;

        failure.Kind.Should().Be(AdapterFailureKind.Overloaded);
        failure.Message.Should().Contain("sent the request 3 time(s)");
        clock.Delays.Should().Equal(TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500));
        GeminiWire.Posts(server).Should().HaveCount(3);
    }

    [Fact]
    public async Task A_non_transient_failure_is_sent_once_even_with_retries_enabled()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Handle(
            static e => e.Path == GeminiWire.GenerateContentPath,
            static _ => AiWireResponse.Json(400, GeminiWire.GoogleError(400, "INVALID_ARGUMENT", "Invalid JSON payload received.")));
        var clock = new WaitRecordingClock();
        await using var host = await GeminiHost.Start(server, static settings => settings["Koan:Ai:Retry:MaxAttempts"] = "3", clock);

        var failure = (await Chat(host, clock, ct)).Which;

        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        GeminiWire.Posts(server).Should().ContainSingle("400 is not transient");
        clock.Delays.Should().BeEmpty();
    }

    [Fact]
    public async Task The_facade_surfaces_the_provider_failure_unwrapped()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            403, GeminiWire.GoogleError(403, "PERMISSION_DENIED", "Method doesn't allow unregistered callers.")));
        await using var host = await GeminiHost.Start(server);
        using var scope = host.Enter();

        var act = () => Ai.Chat("hello", ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
        failure.Message.Should().Contain("HTTP 403");
        GeminiWire.Posts(server).Should().ContainSingle("403 is not transient");
    }

    [Fact]
    public async Task A_body_that_is_not_gemini_json_is_an_InvalidResponse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Text(200, "<html>proxy page</html>", "text/html"));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var act = () => host.Adapter.Chat(Hello(), ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
        failure.NodeId.Should().Be(AiFailure.NodeIdOf("gemini"));
    }

    private static Task<AwesomeAssertions.Specialized.ExceptionAssertions<AdapterFailureException>> Chat(
        GeminiHost host,
        WaitRecordingClock clock,
        CancellationToken ct)
    {
        var act = () => clock.Drive(host.Adapter.Chat(Hello(), ct), ct);
        return act.Should().ThrowAsync<AdapterFailureException>();
    }
}
