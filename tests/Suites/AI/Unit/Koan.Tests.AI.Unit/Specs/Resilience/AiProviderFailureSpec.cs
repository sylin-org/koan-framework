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
/// the exception's message or ToString().
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiProviderFailureSpec
{
    private const string OpenAiHint = "Set OPENAI_API_KEY to enable OpenAI Cloud API";
    private const string FakeBearerKey = "sk-test-not-a-real-key-0123456789";
    private const string FakePlainKey = "plain-fake-credential-value-7781";
    private const string FakeGoogleKey = "AIzaFAKEfakeFAKEfakeFAKEfake0000000";

    public static TheoryData<int, string, AiProviderFailureKind, string?> VendorShapes => new()
    {
        // OpenAI {error:{message,type,code}}
        { 401, """{"error":{"message":"Incorrect API key provided.","type":"invalid_request_error","code":"invalid_api_key"}}""", AiProviderFailureKind.Unauthenticated, "invalid_api_key" },
        { 429, """{"error":{"message":"Rate limit reached.","type":"requests","code":"rate_limit_exceeded"}}""", AiProviderFailureKind.RateLimited, "rate_limit_exceeded" },
        { 429, """{"error":{"message":"You exceeded your current quota.","type":"insufficient_quota","code":"insufficient_quota"}}""", AiProviderFailureKind.Forbidden, "insufficient_quota" },
        { 404, """{"error":{"message":"The model 'gpt-x' does not exist.","type":"invalid_request_error","code":"model_not_found"}}""", AiProviderFailureKind.NotFound, "model_not_found" },
        { 400, """{"error":{"message":"Invalid schema.","type":"invalid_request_error","code":null}}""", AiProviderFailureKind.InvalidRequest, "invalid_request_error" },
        // Anthropic {type:"error",error:{type,message}}
        { 529, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", AiProviderFailureKind.Overloaded, "overloaded_error" },
        { 500, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", AiProviderFailureKind.Overloaded, "overloaded_error" },
        { 401, """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""", AiProviderFailureKind.Unauthenticated, "authentication_error" },
        { 403, """{"type":"error","error":{"type":"permission_error","message":"Your key lacks access."}}""", AiProviderFailureKind.Forbidden, "permission_error" },
        { 429, """{"type":"error","error":{"type":"rate_limit_error","message":"Number of requests has exceeded your rate limit."}}""", AiProviderFailureKind.RateLimited, "rate_limit_error" },
        // Gemini {error:{code,message,status,details}}
        { 429, """{"error":{"code":429,"message":"Resource has been exhausted.","status":"RESOURCE_EXHAUSTED"}}""", AiProviderFailureKind.RateLimited, "RESOURCE_EXHAUSTED" },
        { 503, """{"error":{"code":503,"message":"The model is overloaded.","status":"UNAVAILABLE"}}""", AiProviderFailureKind.Overloaded, "UNAVAILABLE" },
        { 400, """{"error":{"code":400,"message":"API key not valid.","status":"INVALID_ARGUMENT","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"API_KEY_INVALID"}]}}""", AiProviderFailureKind.Unauthenticated, "API_KEY_INVALID" },
        { 403, """{"error":{"code":403,"message":"Permission denied.","status":"PERMISSION_DENIED"}}""", AiProviderFailureKind.Forbidden, "PERMISSION_DENIED" },
        { 400, """[{"error":{"code":400,"message":"Invalid JSON payload.","status":"INVALID_ARGUMENT"}}]""", AiProviderFailureKind.InvalidRequest, "INVALID_ARGUMENT" },
        // Any other shape falls back to the status without failing
        { 500, "<html><body>upstream exploded</body></html>", AiProviderFailureKind.Upstream, null },
        { 502, """{"detail":"bad gateway"}""", AiProviderFailureKind.Upstream, null },
        { 422, """{"error":"model is required"}""", AiProviderFailureKind.InvalidRequest, null },
        { 503, "", AiProviderFailureKind.Overloaded, null }
    };

    [Theory]
    [MemberData(nameof(VendorShapes))]
    public async Task Vendor_error_bodies_classify_by_vendor_code_then_status(
        int status,
        string body,
        AiProviderFailureKind expectedKind,
        string? expectedCode)
    {
        using var response = Response(status, body);

        var failure = await AiProviderFailure.Create(response, "provider", OpenAiHint, TestContext.Current.CancellationToken);

        failure.Kind.Should().Be(expectedKind);
        failure.ProviderErrorCode.Should().Be(expectedCode);
        failure.StatusCode.Should().Be((HttpStatusCode)status);
        failure.Provider.Should().Be("provider");
        failure.Should().BeAssignableTo<HttpRequestException>();
    }

    [Fact]
    public async Task Ensure_success_passes_a_success_and_throws_a_corrective_http_request_exception_otherwise()
    {
        using var ok = Response(200, "{}");
        await AiProviderFailure.EnsureSuccess(ok, "openai", OpenAiHint, TestContext.Current.CancellationToken);

        using var unauthorized = Response(401, """{"error":{"message":"Incorrect API key provided.","type":"invalid_request_error","code":"invalid_api_key"}}""");
        var act = () => AiProviderFailure.EnsureSuccess(unauthorized, "openai", OpenAiHint, TestContext.Current.CancellationToken);

        var thrown = await act.Should().ThrowAsync<HttpRequestException>();
        var failure = thrown.Which.Should().BeOfType<AiProviderException>().Subject;
        failure.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        failure.Kind.Should().Be(AiProviderFailureKind.Unauthenticated);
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
        var fromHeader = await AiProviderFailure.Create(anthropic, "anthropic", "Set ANTHROPIC_API_KEY", TestContext.Current.CancellationToken);

        using var gemini = Response(429, """{"error":{"code":429,"message":"Quota exceeded.","status":"RESOURCE_EXHAUSTED","details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"21s"}]}}""");
        var fromBody = await AiProviderFailure.Create(gemini, "gemini", "Set GEMINI_API_KEY", TestContext.Current.CancellationToken);

        using var milliseconds = Response(503, "");
        milliseconds.Headers.TryAddWithoutValidation("retry-after-ms", "1500");
        var fromMilliseconds = await AiProviderFailure.Create(milliseconds, "glm", "Set GLM_API_KEY", TestContext.Current.CancellationToken);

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

        var failure = await AiProviderFailure.Create(response, "openai", OpenAiHint, TestContext.Current.CancellationToken);

        foreach (var secret in new[] { FakeBearerKey, FakePlainKey, FakeGoogleKey })
        {
            failure.Message.Should().NotContain(secret);
            failure.ToString().Should().NotContain(secret);
            (failure.ProviderMessage ?? string.Empty).Should().NotContain(secret);
            (failure.ProviderErrorCode ?? string.Empty).Should().NotContain(secret);
        }

        failure.ProviderMessage.Should().Contain("[redacted]").And.Contain("rejected");
        failure.Kind.Should().Be(AiProviderFailureKind.Unauthenticated);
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

        var failure = await AiProviderFailure.Create(response, "openai", OpenAiHint, TestContext.Current.CancellationToken);

        foreach (var value in new[] { organization, project, cookie })
        {
            failure.Message.Should().NotContain(value);
            failure.ToString().Should().NotContain(value);
            (failure.ProviderMessage ?? string.Empty).Should().NotContain(value);
        }

        failure.ProviderMessage.Should().Contain("[redacted]").And.Contain("not accessible");
        failure.ProviderErrorCode.Should().Be("project_access_denied");
        failure.Kind.Should().Be(AiProviderFailureKind.Forbidden);
    }

    [Fact]
    public void The_public_constructor_redacts_key_shaped_vendor_text_a_producer_did_not_scrub()
    {
        var failure = new AiProviderException(
            "openai",
            AiProviderFailureKind.RateLimited,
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

        var failure = await AiProviderFailure.Create(response, "anthropic", "Set ANTHROPIC_API_KEY", TestContext.Current.CancellationToken);

        failure.Message.Should().NotContain("sk-ant-api03-FAKEfakeFAKE").And.NotContain("FakeSecretPart");
    }

    [Fact]
    public async Task Only_a_bounded_prefix_of_a_huge_body_is_read_and_vendor_text_is_bounded()
    {
        var huge = "{\"error\":{\"message\":\"" + new string('x', 20_000) + "\",\"type\":\"server_error\"}}";
        using var truncated = Response(500, huge);
        var fromHuge = await AiProviderFailure.Create(truncated, "openai", OpenAiHint, TestContext.Current.CancellationToken);

        var longMessage = "{\"error\":{\"message\":\"" + new string('y', 4_000) + "\",\"type\":\"server_error\"}}";
        using var bounded = Response(500, longMessage);
        var fromLong = await AiProviderFailure.Create(bounded, "openai", OpenAiHint, TestContext.Current.CancellationToken);

        fromHuge.Kind.Should().Be(AiProviderFailureKind.Upstream, "a body cut at the read bound is not JSON and falls back to the status");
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
        anthropic!.Kind.Should().Be(AiProviderFailureKind.Overloaded);
        anthropic.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        anthropic.ProviderErrorCode.Should().Be("overloaded_error");

        AiProviderFailure.TryCreateFromStreamEvent(
                "gemini",
                "Set GEMINI_API_KEY",
                null,
                """{"error":{"code":429,"message":"Resource has been exhausted.","status":"RESOURCE_EXHAUSTED"}}""",
                out var gemini)
            .Should().BeTrue();
        gemini!.Kind.Should().Be(AiProviderFailureKind.RateLimited);
        gemini.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        AiProviderFailure.TryCreateFromStreamEvent("openai", OpenAiHint, null, "not json at all", out var garbled)
            .Should().BeFalse();
        garbled.Should().BeNull();

        AiProviderFailure.TryCreateFromStreamEvent("anthropic", "Set ANTHROPIC_API_KEY", "error", "not json", out var unnamed)
            .Should().BeTrue();
        unnamed!.Kind.Should().Be(AiProviderFailureKind.Upstream);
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
    [InlineData(401, null, AiProviderFailureKind.Unauthenticated)]
    [InlineData(403, null, AiProviderFailureKind.Forbidden)]
    [InlineData(404, null, AiProviderFailureKind.NotFound)]
    [InlineData(409, null, AiProviderFailureKind.InvalidRequest)]
    [InlineData(413, null, AiProviderFailureKind.InvalidRequest)]
    [InlineData(429, null, AiProviderFailureKind.RateLimited)]
    [InlineData(503, null, AiProviderFailureKind.Overloaded)]
    [InlineData(529, null, AiProviderFailureKind.Overloaded)]
    [InlineData(500, null, AiProviderFailureKind.Upstream)]
    [InlineData(408, null, AiProviderFailureKind.Upstream)]
    [InlineData(200, "overloaded_error", AiProviderFailureKind.Overloaded)]
    [InlineData(400, "API_KEY_INVALID", AiProviderFailureKind.Unauthenticated)]
    [InlineData(429, "insufficient_quota", AiProviderFailureKind.Forbidden)]
    public void Classify_uses_strong_vendor_codes_before_the_status(int status, string? vendorCode, AiProviderFailureKind expected)
        => AiProviderFailure.Classify((HttpStatusCode)status, vendorCode).Should().Be(expected);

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

        var bound = AiHttpClientFactory.ResolveRetryOptions(provider);
        var defaults = AiHttpClientFactory.ResolveRetryOptions(new ServiceCollection().BuildServiceProvider());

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

    private static HttpResponseMessage Response(int status, string body)
        => new((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Post, "https://provider.test/v1/chat/completions")
        };
}
