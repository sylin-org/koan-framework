using Koan.Core.Failures;
using Koan.Core.Http;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Koan.AI;
using Koan.AI.Resilience;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Tests.AI.Unit.Specs.Resilience;

/// <summary>
/// The one failure shape for hosted AI providers: each vendor's error body classifies to a provider-neutral kind, the
/// retry hint survives, the message is corrective, and no credential the request carried or the body echoed can reach
/// the exception's message or ToString(). Each failure is a real call through the connector's <see cref="AdapterHttp"/>
/// (built from <see cref="AiProviderFailure.Profile"/>) on a scripted transport.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiProviderFailureSpec
{
    private const string OpenAiHint = "Set OPENAI_API_KEY to enable OpenAI Cloud API";
    private const string FakeBearerKey = "sk-test-not-a-real-key-0123456789";
    private const string FakePlainKey = "plain-fake-credential-value-7781";
    private const string FakeGoogleKey = "AIzaFAKEfakeFAKEfakeFAKEfake0000000";

    public static TheoryData<int, string, AdapterFailureKind, string?> VendorShapes => new()
    {
        // OpenAI {error:{message,type,code}}
        { 401, """{"error":{"message":"Incorrect API key provided.","type":"invalid_request_error","code":"invalid_api_key"}}""", AdapterFailureKind.Unauthenticated, "invalid_api_key" },
        { 429, """{"error":{"message":"Rate limit reached.","type":"requests","code":"rate_limit_exceeded"}}""", AdapterFailureKind.RateLimited, "rate_limit_exceeded" },
        { 429, """{"error":{"message":"You exceeded your current quota.","type":"insufficient_quota","code":"insufficient_quota"}}""", AdapterFailureKind.Forbidden, "insufficient_quota" },
        { 404, """{"error":{"message":"The model 'gpt-x' does not exist.","type":"invalid_request_error","code":"model_not_found"}}""", AdapterFailureKind.NotFound, "model_not_found" },
        { 400, """{"error":{"message":"Invalid schema.","type":"invalid_request_error","code":null}}""", AdapterFailureKind.InvalidRequest, "invalid_request_error" },
        // Anthropic {type:"error",error:{type,message}}
        { 529, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", AdapterFailureKind.Overloaded, "overloaded_error" },
        { 500, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", AdapterFailureKind.Overloaded, "overloaded_error" },
        { 401, """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", AdapterFailureKind.Unauthenticated, "authentication_error" },
        { 403, """{"type":"error","error":{"type":"permission_error","message":"Your key lacks access."}}""", AdapterFailureKind.Forbidden, "permission_error" },
        { 429, """{"type":"error","error":{"type":"rate_limit_error","message":"Number of requests has exceeded your rate limit."}}""", AdapterFailureKind.RateLimited, "rate_limit_error" },
        // Gemini {error:{code,message,status,details}}
        { 429, """{"error":{"code":429,"message":"Resource has been exhausted.","status":"RESOURCE_EXHAUSTED"}}""", AdapterFailureKind.RateLimited, "RESOURCE_EXHAUSTED" },
        { 503, """{"error":{"code":503,"message":"The model is overloaded.","status":"UNAVAILABLE"}}""", AdapterFailureKind.Overloaded, "UNAVAILABLE" },
        { 400, """{"error":{"code":400,"message":"API key not valid.","status":"INVALID_ARGUMENT","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"API_KEY_INVALID"}]}}""", AdapterFailureKind.Unauthenticated, "API_KEY_INVALID" },
        { 403, """{"error":{"code":403,"message":"Permission denied.","status":"PERMISSION_DENIED"}}""", AdapterFailureKind.Forbidden, "PERMISSION_DENIED" },
        { 400, """[{"error":{"code":400,"message":"Invalid JSON payload.","status":"INVALID_ARGUMENT"}}]""", AdapterFailureKind.InvalidRequest, "INVALID_ARGUMENT" },
        // Any other shape falls back to the status without failing
        { 500, "<html><body>upstream exploded</body></html>", AdapterFailureKind.Transient, null },
        { 502, """{"detail":"bad gateway"}""", AdapterFailureKind.Unreachable, null },
        { 422, """{"error":"model is required"}""", AdapterFailureKind.InvalidRequest, null },
        { 503, "", AdapterFailureKind.Overloaded, null }
    };

    [Theory]
    [MemberData(nameof(VendorShapes))]
    public async Task Vendor_error_bodies_classify_by_vendor_code_then_status(
        int status,
        string body,
        AdapterFailureKind expectedKind,
        string? expectedCode)
    {
        using var response = Response(status, body);

        var failure = await Fail(response, "provider", OpenAiHint);

        failure.Kind.Should().Be(expectedKind);
        failure.ProviderErrorCode.Should().Be(expectedCode);
        failure.StatusCode.Should().Be((HttpStatusCode)status);
        failure.Provider.Should().Be("provider");
        failure.Should().BeAssignableTo<AdapterFailureException>();
    }

    [Fact]
    public async Task A_success_is_returned_and_a_failure_throws_a_corrective_adapter_failure()
    {
        using var transport = new ScriptedHandler(ScriptedHandler.Answer(200, "{}"));
        using var http = Http("openai", OpenAiHint, transport);
        using var ok = await http.Send(new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions"), RetryScope.Safe, ct: TestContext.Current.CancellationToken);
        ok.StatusCode.Should().Be(HttpStatusCode.OK);

        using var unauthorized = Response(401, """{"error":{"message":"Incorrect API key provided.","type":"invalid_request_error","code":"invalid_api_key"}}""");
        var failure = await Fail(unauthorized, "openai", OpenAiHint);

        failure.Should().BeAssignableTo<AdapterFailureException>();
        failure.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        failure.Kind.Should().Be(AdapterFailureKind.Unauthenticated);
        failure.Message.Should().Contain("'openai'")
            .And.Contain("HTTP 401")
            .And.Contain("invalid_api_key")
            .And.EndWith(OpenAiHint);
        failure.IsTransient.Should().BeFalse();
    }

    [Fact]
    public async Task Retry_after_comes_from_the_header_or_from_gemini_retry_info()
    {
        using var anthropic = Response(429, """{"type":"error","error":{"type":"rate_limit_error","message":"slow"}}""");
        anthropic.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(17));
        var fromHeader = await Fail(anthropic, "anthropic", "Set ANTHROPIC_API_KEY");

        using var gemini = Response(429, """{"error":{"code":429,"message":"Quota exceeded.","status":"RESOURCE_EXHAUSTED","details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"21s"}]}}""");
        var fromBody = await Fail(gemini, "gemini", "Set GEMINI_API_KEY");

        using var milliseconds = Response(503, "");
        milliseconds.Headers.TryAddWithoutValidation("retry-after-ms", "1500");
        var fromMilliseconds = await Fail(milliseconds, "glm", "Set GLM_API_KEY");

        fromHeader.RetryAfter.Should().Be(TimeSpan.FromSeconds(17));
        fromHeader.IsTransient.Should().BeTrue();
        fromHeader.Message.Should().Contain("wait 17 s");
        fromBody.RetryAfter.Should().Be(TimeSpan.FromSeconds(21));
        fromMilliseconds.RetryAfter.Should().Be(TimeSpan.FromMilliseconds(1500));
    }

    [Fact]
    public async Task No_credential_the_request_carried_or_the_body_echoed_reaches_the_exception()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://provider.test/v1beta/models/m:generateContent?alt=sse&key={FakeGoogleKey}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", FakeBearerKey);
        request.Headers.TryAddWithoutValidation("x-api-key", FakePlainKey);
        request.Headers.TryAddWithoutValidation("x-goog-api-key", FakeGoogleKey);
        request.Headers.TryAddWithoutValidation("api-key", FakePlainKey);

        var echoing = $$$"""{"error":{"message":"Key {{{FakeBearerKey}}} / {{{FakePlainKey}}} / {{{FakeGoogleKey}}} rejected for Bearer {{{FakeBearerKey}}}","type":"invalid_request_error","code":"bad {{{FakePlainKey}}}"}}""";
        using var response = Response(401, echoing);
        response.RequestMessage = request;
        response.Headers.TryAddWithoutValidation("Set-Cookie", $"session={FakePlainKey}");

        var failure = await Fail(response, "openai", OpenAiHint);

        foreach (var secret in new[] { FakeBearerKey, FakePlainKey, FakeGoogleKey })
        {
            failure.Message.Should().NotContain(secret);
            failure.ToString().Should().NotContain(secret);
            (failure.ProviderMessage ?? string.Empty).Should().NotContain(secret);
            (failure.ProviderErrorCode ?? string.Empty).Should().NotContain(secret);
        }

        failure.ProviderMessage.Should().Contain("[redacted]").And.Contain("rejected");
        failure.Kind.Should().Be(AdapterFailureKind.Unauthenticated);
    }

    [Fact]
    public async Task Organization_project_and_cookie_values_the_request_carried_are_scrubbed_when_the_body_echoes_them()
    {
        // The project id matches no id pattern, so only exact-value scrubbing from the request headers can catch it.
        const string organization = "org-FAKEfakeFAKEfake00001111";
        const string project = "fake-project-77";
        const string cookie = "fake-session-cookie-4411";
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://provider.test/v1/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", FakeBearerKey);
        request.Headers.TryAddWithoutValidation("OpenAI-Organization", organization);
        request.Headers.TryAddWithoutValidation("OpenAI-Project", project);
        request.Headers.TryAddWithoutValidation("Cookie", $"session={cookie}; theme=dark");

        var echoing = $$$"""{"error":{"message":"Project {{{project}}} in organization {{{organization}}} is not accessible (session {{{cookie}}}).","type":"invalid_request_error","code":"project_access_denied"}}""";
        using var response = Response(403, echoing);
        response.RequestMessage = request;

        var failure = await Fail(response, "openai", OpenAiHint);

        foreach (var value in new[] { organization, project, cookie })
        {
            failure.Message.Should().NotContain(value);
            failure.ToString().Should().NotContain(value);
            (failure.ProviderMessage ?? string.Empty).Should().NotContain(value);
        }

        failure.ProviderMessage.Should().Contain("[redacted]").And.Contain("not accessible");
        failure.ProviderErrorCode.Should().Be("project_access_denied");
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
    }

    [Fact]
    public void The_public_constructor_redacts_key_shaped_vendor_text_a_producer_did_not_scrub()
    {
        var failure = new AiProviderException(
            "openai",
            AdapterFailureKind.RateLimited,
            HttpStatusCode.TooManyRequests,
            "AI provider 'openai' is rate limiting this application (HTTP 429).",
            retryAfter: null,
            providerErrorCode: FakeBearerKey,
            providerMessage: $"limit hit for {FakeGoogleKey} in org-FAKEfakeFAKEfake00001111",
            attempts: 1);

        failure.ProviderErrorCode.Should().Be("[redacted]");
        failure.ProviderMessage.Should().Be("limit hit for [redacted] in [redacted]");
    }

    [Fact]
    public async Task Key_shaped_tokens_are_redacted_even_when_the_request_did_not_carry_them()
    {
        using var response = Response(400, """{"error":{"message":"bad key sk-ant-api03-FAKEfakeFAKE and 0123456789abcdef0123456789abcdef.FakeSecretPart","type":"invalid_request_error"}}""");

        var failure = await Fail(response, "anthropic", "Set ANTHROPIC_API_KEY");

        failure.Message.Should().NotContain("sk-ant-api03-FAKEfakeFAKE").And.NotContain("FakeSecretPart");
    }

    [Fact]
    public async Task Only_a_bounded_prefix_of_a_huge_body_is_read_and_vendor_text_is_bounded()
    {
        var huge = "{\"error\":{\"message\":\"" + new string('x', 20_000) + "\",\"type\":\"server_error\"}}";
        using var truncated = Response(500, huge);
        var fromHuge = await Fail(truncated, "openai", OpenAiHint);

        var longMessage = "{\"error\":{\"message\":\"" + new string('y', 4_000) + "\",\"type\":\"server_error\"}}";
        using var bounded = Response(500, longMessage);
        var fromLong = await Fail(bounded, "openai", OpenAiHint);

        fromHuge.Kind.Should().Be(AdapterFailureKind.Transient, "a body cut at the capture bound is not JSON and falls back to the status");
        fromHuge.Message.Length.Should().BeLessThan(1_000);
        fromLong.ProviderMessage!.Length.Should().BeLessThanOrEqualTo(240);
        fromLong.Message.Length.Should().BeLessThan(1_000);
    }

    [Fact]
    public void Stream_error_events_classify_and_ordinary_events_do_not()
    {
        AiProviderFailure.TryCreateFromStreamEvent(
                "anthropic",
                "Set ANTHROPIC_API_KEY",
                "error",
                """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""",
                out var anthropic)
            .Should().BeTrue();
        anthropic!.Kind.Should().Be(AdapterFailureKind.Overloaded);
        anthropic.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        anthropic.ProviderErrorCode.Should().Be("overloaded_error");

        AiProviderFailure.TryCreateFromStreamEvent(
                "gemini",
                "Set GEMINI_API_KEY",
                null,
                """{"error":{"code":429,"message":"Resource has been exhausted.","status":"RESOURCE_EXHAUSTED"}}""",
                out var gemini)
            .Should().BeTrue();
        gemini!.Kind.Should().Be(AdapterFailureKind.RateLimited);
        gemini.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        AiProviderFailure.TryCreateFromStreamEvent("openai", OpenAiHint, null, "not json at all", out var garbled)
            .Should().BeFalse();
        garbled.Should().BeNull();

        AiProviderFailure.TryCreateFromStreamEvent("anthropic", "Set ANTHROPIC_API_KEY", "error", "not json", out var unnamed)
            .Should().BeTrue();
        unnamed!.Kind.Should().Be(AdapterFailureKind.Unknown);
        unnamed.StatusCode.Should().BeNull();
        unnamed.Message.Should().Contain("stream");

        AiProviderFailure.TryCreateFromStreamEvent(
                "openai",
                OpenAiHint,
                null,
                """{"id":"chatcmpl-1","choices":[{"index":0,"delta":{"content":"Hi"}}]}""",
                out var content)
            .Should().BeFalse();
        content.Should().BeNull();

        AiProviderFailure.TryCreateFromStreamEvent(
                "anthropic",
                "Set ANTHROPIC_API_KEY",
                "content_block_delta",
                """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hi"}}""",
                out var delta)
            .Should().BeFalse();
        delta.Should().BeNull();
    }

    [Theory]
    [InlineData(401, null, AdapterFailureKind.Unauthenticated)]
    [InlineData(403, null, AdapterFailureKind.Forbidden)]
    [InlineData(404, null, AdapterFailureKind.NotFound)]
    [InlineData(409, null, AdapterFailureKind.InvalidRequest)]
    [InlineData(413, null, AdapterFailureKind.InvalidRequest)]
    [InlineData(429, null, AdapterFailureKind.RateLimited)]
    [InlineData(503, null, AdapterFailureKind.Overloaded)]
    [InlineData(529, null, AdapterFailureKind.Overloaded)]
    [InlineData(500, null, AdapterFailureKind.Transient)]
    [InlineData(502, null, AdapterFailureKind.Unreachable)]
    [InlineData(408, null, AdapterFailureKind.Timeout)]
    [InlineData(418, null, AdapterFailureKind.Unknown)]
    [InlineData(200, "overloaded_error", AdapterFailureKind.Overloaded)]
    [InlineData(400, "API_KEY_INVALID", AdapterFailureKind.Unauthenticated)]
    [InlineData(429, "insufficient_quota", AdapterFailureKind.Forbidden)]
    public void Classify_uses_strong_vendor_codes_before_the_status(int status, string? vendorCode, AdapterFailureKind expected)
        => AiProviderFailure.Classify((HttpStatusCode)status, vendorCode).Should().Be(expected);

    [Fact]
    public void A_status_inside_a_stream_event_means_what_the_same_status_means_from_AdapterHttp()
    {
        AiProviderFailure.TryCreateFromStreamEvent(
                "gemini",
                "Set GEMINI_API_KEY",
                null,
                """{"error":{"code":500,"message":"Internal error.","status":"INTERNAL"}}""",
                out var failure)
            .Should().BeTrue();

        failure!.Kind.Should().Be(AdapterFailureKind.Transient);
        failure.Kind.Should().Be(Koan.Core.Http.AdapterHttp.MeaningOf(HttpStatusCode.InternalServerError).Kind);
        failure.IsTransient.Should().BeTrue();
    }

    [Fact]
    public void Retry_options_bind_from_koan_ai_retry_and_default_when_unbound()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Ai:Retry:Enabled"] = "false",
                ["Koan:Ai:Retry:MaxAttempts"] = "5",
                ["Koan:Ai:Retry:MaxDelaySeconds"] = "9",
                ["Koan:Ai:Retry:BaseDelayMilliseconds"] = "250"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAi();
        using var provider = services.BuildServiceProvider();

        var bound = AiRetryOptions.Resolve(provider);
        var defaults = AiRetryOptions.Resolve(new ServiceCollection().BuildServiceProvider());

        bound.Enabled.Should().BeFalse();
        bound.MaxAttempts.Should().Be(5);
        bound.MaxDelaySeconds.Should().Be(9);
        bound.BaseDelayMilliseconds.Should().Be(250);
        defaults.Enabled.Should().BeTrue();
        defaults.MaxAttempts.Should().Be(3);
        defaults.MaxDelaySeconds.Should().Be(30);
        AiRetryOptions.SectionPath.Should().Be("Koan:Ai:Retry");
    }

    [Fact]
    public void Retry_options_outside_their_range_fail_validation()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Koan:Ai:Retry:MaxAttempts"] = "0" })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAi();
        using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IOptions<AiRetryOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*MaxAttempts*");
    }

    private static AdapterHttp Http(string provider, string hint, HttpMessageHandler transport)
        => AdapterHttp.Create(
            AiProviderFailure.Profile(provider, hint, new AiRetryOptions { Enabled = false }, TimeSpan.FromSeconds(30)),
            new Uri("https://provider.test/"),
            credential: null,
            TimeProvider.System,
            transport);

    /// <summary>Sends the response's request through a connector <see cref="AdapterHttp"/> whose transport answers with
    /// the response, and returns the exception the call surfaced.</summary>
    private static async Task<AiProviderException> Fail(HttpResponseMessage response, string provider, string hint)
    {
        var request = response.RequestMessage!;
        using var transport = new ScriptedHandler(_ => response);
        using var http = Http(provider, hint, transport);

        var act = () => http.Send(request, RetryScope.Safe, ct: TestContext.Current.CancellationToken);

        return (await act.Should().ThrowAsync<AiProviderException>()).Which;
    }

    private static HttpResponseMessage Response(int status, string body)
        => new((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Post, "https://provider.test/v1/chat/completions")
        };
}
