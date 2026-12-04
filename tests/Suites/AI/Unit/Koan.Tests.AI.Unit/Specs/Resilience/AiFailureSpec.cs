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
/// (built from <see cref="AiFailure.Profile"/>) on a scripted transport.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiFailureSpec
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
        failure.NativeCode.Should().Be(expectedCode ?? status.ToString(), "the status rides as the native code when the provider named none");
        failure.Message.Should().Contain($"HTTP {status}");
        failure.NodeId.Should().Be(AiFailure.NodeIdOf("provider"));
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
        failure.Message.Should().Contain("HTTP 401");
        failure.Kind.Should().Be(AdapterFailureKind.Unauthenticated);
        failure.Message.Should().Contain("'openai'")
            .And.Contain("HTTP 401")
            .And.Contain("invalid_api_key")
            .And.EndWith(OpenAiHint);
        failure.Kind.IsTransient().Should().BeFalse();
    }

    [Theory]
    [InlineData(RetryScope.Never, false)]
    [InlineData(RetryScope.Safe, true)]
    public async Task Http_failure_keeps_the_callers_retry_scope(RetryScope scope, bool retrySafe)
    {
        using var transport = new ScriptedHandler(ScriptedHandler.Answer(503, "{}"));
        using var http = Http("provider", OpenAiHint, transport);
        using var request = new HttpRequestMessage(HttpMethod.Post, "operation");

        var failure = await Assert.ThrowsAsync<AdapterFailureException>(
            () => http.Send(request, scope, ct: TestContext.Current.CancellationToken));

        failure.Kind.Should().Be(AdapterFailureKind.Overloaded);
        failure.RetrySafe.Should().Be(retrySafe);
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
        fromHeader.Kind.IsTransient().Should().BeTrue();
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
            failure.Message.Should().NotContain(secret);
            (failure.NativeCode ?? string.Empty).Should().NotContain(secret);
        }

        failure.Message.Should().Contain("[redacted]").And.Contain("rejected");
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
            failure.Message.Should().NotContain(value);
        }

        failure.Message.Should().Contain("[redacted]").And.Contain("not accessible");
        failure.NativeCode.Should().Be("project_access_denied");
        failure.Kind.Should().Be(AdapterFailureKind.Forbidden);
    }

    [Fact]
    public void A_stream_error_redacts_key_shaped_vendor_text_the_provider_sent()
    {
        var body = $$$"""{"error":{"code":"{{{FakeBearerKey}}}","message":"limit hit for {{{FakeGoogleKey}}} in org-FAKEfakeFAKEfake00001111","type":"rate_limit_error"}}""";

        StreamFailure("openai", OpenAiHint, null, body, out var failure)
            .Should().BeTrue();

        failure!.NativeCode.Should().Be("rate_limit_error");
        failure.Message.Should().Contain("limit hit for [redacted] in [redacted]")
            .And.NotContain(FakeBearerKey).And.NotContain(FakeGoogleKey);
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
        fromLong.Message.Should().NotContain(new string('y', 241), "the vendor message is bounded to 240 characters");
        fromLong.Message.Length.Should().BeLessThan(1_000);
    }

    [Fact]
    public void Stream_error_events_classify_and_ordinary_events_do_not()
    {
        StreamFailure(
                "anthropic",
                "Set ANTHROPIC_API_KEY",
                "error",
                """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""",
                out var anthropic)
            .Should().BeTrue();
        anthropic!.Kind.Should().Be(AdapterFailureKind.Overloaded);
        anthropic.Message.Should().Contain("HTTP 503");
        anthropic.NativeCode.Should().Be("overloaded_error");

        StreamFailure(
                "gemini",
                "Set GEMINI_API_KEY",
                null,
                """{"error":{"code":429,"message":"Resource has been exhausted.","status":"RESOURCE_EXHAUSTED"}}""",
                out var gemini)
            .Should().BeTrue();
        gemini!.Kind.Should().Be(AdapterFailureKind.RateLimited);
        gemini.Message.Should().Contain("HTTP 429");

        StreamFailure("openai", OpenAiHint, null, "not json at all", out var garbled)
            .Should().BeFalse();
        garbled.Should().BeNull();

        StreamFailure("anthropic", "Set ANTHROPIC_API_KEY", "error", "not json", out var unnamed)
            .Should().BeTrue();
        unnamed!.Kind.Should().Be(AdapterFailureKind.Unknown);
        unnamed.Message.Should().Contain("stream error");
        unnamed.Message.Should().Contain("stream");

        StreamFailure(
                "openai",
                OpenAiHint,
                null,
                """{"id":"chatcmpl-1","choices":[{"index":0,"delta":{"content":"Hi"}}]}""",
                out var content)
            .Should().BeFalse();
        content.Should().BeNull();

        StreamFailure(
                "anthropic",
                "Set ANTHROPIC_API_KEY",
                "content_block_delta",
                """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hi"}}""",
                out var delta)
            .Should().BeFalse();
        delta.Should().BeNull();
    }

    [Fact]
    public void Stream_classification_uses_only_the_supplied_wire_map()
    {
        var firstMap = new FailureMap(("wire-code", AdapterFailureKind.Overloaded));
        var otherMap = new FailureMap(("wire-code", AdapterFailureKind.Forbidden));
        static IEnumerable<string> Codes(string _) => ["wire-code"];
        var firstProfile = new HttpProfile { Timeout = TimeSpan.FromSeconds(1), Failures = firstMap, ReadCodes = Codes };
        var otherProfile = new HttpProfile { Timeout = TimeSpan.FromSeconds(1), Failures = otherMap, ReadCodes = Codes };

        AiFailure.TryCreateFromStreamEvent("wire-one", "configure wire one", null, "{\"error\":{\"message\":\"no capacity\"}}",
            out var first, firstProfile).Should().BeTrue();
        AiFailure.TryCreateFromStreamEvent("wire-two", "configure wire two", null, "{\"error\":{\"message\":\"no capacity\"}}",
            out var second, otherProfile).Should().BeTrue();

        first!.Kind.Should().Be(AdapterFailureKind.Overloaded);
        second!.Kind.Should().Be(AdapterFailureKind.Forbidden);
        first.NativeCode.Should().Be("wire-code");
        second.NativeCode.Should().Be("wire-code");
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
        => AiFailureTestMap.Classify((HttpStatusCode)status, vendorCode).Should().Be(expected);

    [Fact]
    public void A_status_inside_a_stream_event_means_what_the_same_status_means_from_AdapterHttp()
    {
        StreamFailure(
                "gemini",
                "Set GEMINI_API_KEY",
                null,
                """{"error":{"code":500,"message":"Internal error.","status":"INTERNAL"}}""",
                out var failure)
            .Should().BeTrue();

        failure!.Kind.Should().Be(AdapterFailureKind.Transient);
        failure.Kind.Should().Be(Koan.Core.Http.AdapterHttp.MeaningOf(HttpStatusCode.InternalServerError).Kind);
        failure.Kind.IsTransient().Should().BeTrue();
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

    [Fact]
    public void Create_preserves_FailureMeaning_FamilyKind()
    {
        var meaning = AiFailure.Meaning(AiFailureKind.Refused);
        var exception = AiFailure.Create(
            new HttpFailure
            {
                Meaning = meaning,
                Status = HttpStatusCode.BadRequest,
                NativeCode = "safety_refusal",
                RetrySafe = false,
                Attempts = 1
            },
            "openai",
            OpenAiHint);

        exception.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        exception.Meaning.Should().Be(meaning);
        exception.Meaning.FamilyKind.Should().Be(AiFailureKind.Refused);
        exception.NodeId.Should().Be("ai:openai");
    }

    private static AdapterHttp Http(string provider, string hint, HttpMessageHandler transport)
        => AdapterHttp.Create(
            AiFailure.Profile(provider, hint, new AiRetryOptions { Enabled = false }, TimeSpan.FromSeconds(30), AiFailureTestMap.Map, AiFailureTestMap.Codes)
                with { RetryWait = AiFailureTestMap.Wait },
            new Uri("https://provider.test/"),
            credential: null,
            TimeProvider.System,
            transport);

    private static bool StreamFailure(string provider, string hint, string? eventName, string? data,
        out AdapterFailureException? failure)
        => AiFailure.TryCreateFromStreamEvent(provider, hint, eventName, data, out failure,
            AiFailureTestMap.Profile, AiFailureTestMap.Status);

    /// <summary>Sends the response's request through a connector <see cref="AdapterHttp"/> whose transport answers with
    /// the response, and returns the exception the call surfaced.</summary>
    private static async Task<AdapterFailureException> Fail(HttpResponseMessage response, string provider, string hint)
    {
        var request = response.RequestMessage!;
        using var transport = new ScriptedHandler(_ => response);
        using var http = Http(provider, hint, transport);

        var act = () => http.Send(request, RetryScope.Safe, ct: TestContext.Current.CancellationToken);

        return (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
    }

    private static HttpResponseMessage Response(int status, string body)
        => new((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Post, "https://provider.test/v1/chat/completions")
        };
}

internal static class AiFailureTestMap
{
    public static FailureMap Map { get; } = new(
        ("invalid_api_key", AdapterFailureKind.Unauthenticated), ("authentication_error", AdapterFailureKind.Unauthenticated),
        ("API_KEY_INVALID", AdapterFailureKind.Unauthenticated), ("UNAUTHENTICATED", AdapterFailureKind.Unauthenticated),
        ("permission_error", AdapterFailureKind.Forbidden), ("PERMISSION_DENIED", AdapterFailureKind.Forbidden),
        ("insufficient_quota", AdapterFailureKind.Forbidden), ("billing_error", AdapterFailureKind.Forbidden),
        ("credit_balance_exhausted", AdapterFailureKind.Forbidden), ("1113", AdapterFailureKind.Forbidden),
        ("1316", AdapterFailureKind.Forbidden), ("1317", AdapterFailureKind.Forbidden),
        ("rate_limit_error", AdapterFailureKind.RateLimited), ("rate_limit_exceeded", AdapterFailureKind.RateLimited),
        ("RESOURCE_EXHAUSTED", AdapterFailureKind.RateLimited), ("1302", AdapterFailureKind.RateLimited),
        ("overloaded_error", AdapterFailureKind.Overloaded), ("UNAVAILABLE", AdapterFailureKind.Overloaded),
        ("server_overloaded", AdapterFailureKind.Overloaded), ("1305", AdapterFailureKind.Overloaded),
        ("400", AdapterFailureKind.InvalidRequest), ("401", AdapterFailureKind.Unauthenticated), ("403", AdapterFailureKind.Forbidden),
        ("404", AdapterFailureKind.NotFound), ("409", AdapterFailureKind.InvalidRequest), ("413", AdapterFailureKind.InvalidRequest),
        ("415", AdapterFailureKind.InvalidRequest), ("422", AdapterFailureKind.InvalidRequest), ("429", AdapterFailureKind.RateLimited),
        ("503", AdapterFailureKind.Overloaded), ("529", AdapterFailureKind.Overloaded));

    public static HttpProfile Profile { get; } = new()
    {
        Timeout = TimeSpan.FromSeconds(1),
        Failures = Map,
        ReadCodes = Codes,
        RetryWait = Wait
    };

    public static IEnumerable<string> Codes(string body)
    {
        var codes = new List<string>();
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == System.Text.Json.JsonValueKind.Array) root = root[0];
            if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("error", out var error) && error.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                if (error.TryGetProperty("details", out var details) && details.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var detail in details.EnumerateArray())
                        if (detail.ValueKind == System.Text.Json.JsonValueKind.Object && detail.TryGetProperty("reason", out var reason) && reason.ValueKind == System.Text.Json.JsonValueKind.String)
                            codes.Add(reason.GetString()!);
                foreach (var name in new[] { "reason", "code", "status", "type" })
                    if (error.TryGetProperty(name, out var value) && value.ValueKind is System.Text.Json.JsonValueKind.String or System.Text.Json.JsonValueKind.Number)
                        if (name != "code" || value.ValueKind != System.Text.Json.JsonValueKind.Number)
                            codes.Add(value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString()! : value.GetRawText());
            }
        }
        catch (System.Text.Json.JsonException) { }
        return codes;
    }

    public static HttpStatusCode? Status(string body)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("error", out var error) &&
                error.ValueKind == System.Text.Json.JsonValueKind.Object && error.TryGetProperty("code", out var code) &&
                code.ValueKind == System.Text.Json.JsonValueKind.Number && code.TryGetInt32(out var status) && status is >= 100 and <= 599)
                return (HttpStatusCode)status;
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    public static TimeSpan? Wait(HttpFailure failure) => Wait(failure.Capture ?? "");
    public static TimeSpan? Wait(string body)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var details = document.RootElement.GetProperty("error").GetProperty("details");
            foreach (var item in details.EnumerateArray())
                if (item.TryGetProperty("retryDelay", out var value) && value.GetString() is { } text && text.EndsWith('s') &&
                    double.TryParse(text[..^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds)) return TimeSpan.FromSeconds(seconds);
        }
        catch (System.Text.Json.JsonException) { }
        catch (KeyNotFoundException) { }
        catch (InvalidOperationException) { }
        return null;
    }

    public static AdapterFailureKind Classify(HttpStatusCode status, string? code)
    {
        if (code is not null && Map.Classify(code).Kind is { } kind && kind != AdapterFailureKind.Unknown) return kind;
        return status switch
        {
            HttpStatusCode.RequestTimeout => AdapterFailureKind.Timeout,
            HttpStatusCode.InternalServerError => AdapterFailureKind.Transient,
            HttpStatusCode.BadGateway => AdapterFailureKind.Unreachable,
            _ => Map.Classify(((int)status).ToString()).Kind
        };
    }
}
