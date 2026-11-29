using System.Net;
using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// Google error statuses reach the caller as one classified <see cref="AiProviderException"/>; 429 and 503 are retried
/// by the shared handler the module builds the client with, waiting what the provider asked through the injected clock.
/// </summary>
public sealed class GeminiFailureWireSpec
{
    private static AiChatRequest Hello() => new() { Messages = [new AiMessage("user", "hello")] };

    [Theory]
    [InlineData(429, "RESOURCE_EXHAUSTED", null, AiProviderFailureKind.RateLimited, "RESOURCE_EXHAUSTED")]
    [InlineData(503, "UNAVAILABLE", null, AiProviderFailureKind.Overloaded, "UNAVAILABLE")]
    [InlineData(401, "UNAUTHENTICATED", null, AiProviderFailureKind.Unauthenticated, "UNAUTHENTICATED")]
    [InlineData(403, "PERMISSION_DENIED", null, AiProviderFailureKind.Forbidden, "PERMISSION_DENIED")]
    [InlineData(400, "INVALID_ARGUMENT", null, AiProviderFailureKind.InvalidRequest, "INVALID_ARGUMENT")]
    [InlineData(404, "NOT_FOUND", null, AiProviderFailureKind.NotFound, "NOT_FOUND")]
    [InlineData(400, "INVALID_ARGUMENT", "API_KEY_INVALID", AiProviderFailureKind.Unauthenticated, "API_KEY_INVALID")]
    [InlineData(500, "INTERNAL", null, AiProviderFailureKind.Upstream, "INTERNAL")]
    public async Task Each_google_error_status_maps_to_one_classified_failure(
        int status,
        string googleStatus,
        string? reason,
        AiProviderFailureKind expectedKind,
        string expectedCode)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            status, GeminiWire.GoogleError(status, googleStatus, "Scripted failure.", reason)));
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System);

        var act = () => adapter.Chat(Hello(), ct);

        var failure = (await act.Should().ThrowAsync<AiProviderException>()).Which;
        failure.Should().BeAssignableTo<HttpRequestException>();
        failure.Provider.Should().Be("gemini");
        failure.Kind.Should().Be(expectedKind);
        failure.StatusCode.Should().Be((HttpStatusCode)status);
        failure.ProviderErrorCode.Should().Be(expectedCode);
        failure.Attempts.Should().Be(1);
        failure.Message.Should().Contain("AI provider 'gemini'").And.Contain($"HTTP {status}");
        server.Exchanges.Should().ContainSingle();
    }

    [Fact]
    public async Task Resource_exhausted_carries_the_retryInfo_delay_from_the_body()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            429, GeminiWire.GoogleError(429, "RESOURCE_EXHAUSTED", "Quota exceeded for metric generate_content_requests.", retryDelay: "21s")));
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System);

        var failure = (await FluentChat(adapter, ct)).Which;

        failure.Kind.Should().Be(AiProviderFailureKind.RateLimited);
        failure.RetryAfter.Should().Be(TimeSpan.FromSeconds(21));
        failure.IsTransient.Should().BeTrue();
        failure.Message.Should().Contain("Koan:Ai:Retry");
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
        var logger = new RecordingLogger<GeminiAdapter>();
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System, logger);

        var failure = (await FluentChat(adapter, ct)).Which;

        failure.Kind.Should().BeOneOf(AiProviderFailureKind.Unauthenticated, AiProviderFailureKind.Forbidden);
        failure.Message.Should().Contain("Koan:Ai:Gemini:ApiKey")
            .And.Contain(GeminiWire.GeminiKeyVariable)
            .And.Contain(GeminiWire.GoogleKeyVariable);
        failure.Message.Should().NotContain(GeminiWire.FakeKey);
        failure.ToString().Should().NotContain(GeminiWire.FakeKey);
        (failure.ProviderMessage ?? string.Empty).Should().NotContain(GeminiWire.FakeKey);

        server.Exchanges.Should().ContainSingle().Which.Header(GeminiWire.ApiKeyHeader).Should().Be(GeminiWire.FakeKey,
            "the key did reach the wire, so its absence above is redaction, not omission");
        logger.Lines.Should().NotBeEmpty();
        logger.Lines.Should().OnlyContain(line =>
            !line.Contains(GeminiWire.FakeKey, StringComparison.Ordinal) &&
            !line.Contains(echoedBody, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rate_limit_with_retry_after_is_retried_once_with_the_same_payload_after_the_requested_wait()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
                429, GeminiWire.GoogleError(429, "RESOURCE_EXHAUSTED", "Resource has been exhausted (e.g. check quota)."))
            .WithHeader("Retry-After", "7"));
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("after the wait", 3, 3)));
        var clock = new RecordingTimeProvider(fireImmediately: true);
        using var adapter = GeminiWire.Adapter(server, new AiRetryOptions { MaxAttempts = 3, MaxDelaySeconds = 30 }, clock);

        var response = await adapter.Chat(Hello(), ct);

        response.Text.Should().Be("after the wait");
        clock.OneShotDelays.Should().Equal(TimeSpan.FromSeconds(7));
        var exchanges = server.Exchanges;
        exchanges.Should().HaveCount(2);
        exchanges[1].Body.Should().Be(exchanges[0].Body);
        exchanges.Should().OnlyContain(static e => e.Header(GeminiWire.ApiKeyHeader) == GeminiWire.FakeKey);
    }

    [Fact]
    public async Task Unavailable_without_retry_after_backs_off_and_reports_the_attempts_when_exhausted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Handle(
            static e => e.Path == GeminiWire.GenerateContentPath,
            static _ => AiWireResponse.Json(503, GeminiWire.GoogleError(503, "UNAVAILABLE", "The model is overloaded.")));
        var clock = new RecordingTimeProvider(fireImmediately: true);
        using var adapter = GeminiWire.Adapter(
            server,
            new AiRetryOptions { MaxAttempts = 3, BaseDelayMilliseconds = 250, MaxDelaySeconds = 30 },
            clock);

        var failure = (await FluentChat(adapter, ct)).Which;

        failure.Kind.Should().Be(AiProviderFailureKind.Overloaded);
        failure.Attempts.Should().Be(3);
        failure.Message.Should().Contain("3 time(s)");
        clock.OneShotDelays.Should().Equal(TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500));
        server.Exchanges.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_non_transient_failure_is_sent_once_even_with_retries_enabled()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Handle(
            static e => e.Path == GeminiWire.GenerateContentPath,
            static _ => AiWireResponse.Json(400, GeminiWire.GoogleError(400, "INVALID_ARGUMENT", "Invalid JSON payload received.")));
        var clock = new RecordingTimeProvider(fireImmediately: true);
        using var adapter = GeminiWire.Adapter(server, new AiRetryOptions { MaxAttempts = 3 }, clock);

        var failure = (await FluentChat(adapter, ct)).Which;

        failure.Kind.Should().Be(AiProviderFailureKind.InvalidRequest);
        server.Exchanges.Should().ContainSingle();
        clock.OneShotDelays.Should().BeEmpty();
    }

    [Fact]
    public async Task The_module_client_retries_through_the_host_retry_options_and_clock()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
                429, GeminiWire.GoogleError(429, "RESOURCE_EXHAUSTED", "Resource has been exhausted."))
            .WithHeader("Retry-After", "1"));
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("served on retry", 2, 3)));

        // Inside a full host other components may create timers, so this clock records without shortening waits.
        var clock = new RecordingTimeProvider(fireImmediately: false);
        var settings = GeminiWire.HostSettings(server);
        settings["Koan:Ai:Retry:MaxAttempts"] = "2";
        settings["Koan:Ai:Retry:MaxDelaySeconds"] = "5";
        await using var host = await AiWireHost.Start(
            settings,
            AiWireHost.DefaultEnvironment,
            services => services.AddSingleton<TimeProvider>(clock),
            ct);
        using var scope = host.Enter();

        var text = await Ai.Chat("hello", ct);

        text.Should().Be("served on retry");
        server.Exchanges.Should().HaveCount(2);
        clock.OneShotDelays.Should().Contain(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task The_facade_surfaces_the_provider_failure_unwrapped()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            403, GeminiWire.GoogleError(403, "PERMISSION_DENIED", "Method doesn't allow unregistered callers.")));
        await using var host = await AiWireHost.Start(GeminiWire.HostSettings(server), ct);
        using var scope = host.Enter();

        var act = () => Ai.Chat("hello", ct);

        var failure = (await act.Should().ThrowAsync<AiProviderException>()).Which;
        failure.Kind.Should().Be(AiProviderFailureKind.Forbidden);
        failure.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        server.Exchanges.Should().ContainSingle("403 is not transient");
    }

    private static Task<AwesomeAssertions.Specialized.ExceptionAssertions<AiProviderException>> FluentChat(
        GeminiAdapter adapter,
        CancellationToken ct)
    {
        var act = () => adapter.Chat(Hello(), ct);
        return act.Should().ThrowAsync<AiProviderException>();
    }
}
