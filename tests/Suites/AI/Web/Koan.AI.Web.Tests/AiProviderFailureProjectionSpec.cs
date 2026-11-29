using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Koan.AI.Resilience;
using Koan.AI.Web.Tests.Support;
using Xunit;

namespace Koan.AI.Web.Tests;

/// <summary>
/// The D2 mapping end to end: a stub adapter throws <see cref="AiProviderException"/> of every
/// <see cref="AiProviderFailureKind"/> from behind <c>POST /ai/chat</c> (and <c>POST /ai/embeddings</c>), and the specs
/// assert the status, <c>Retry-After</c>, Problem shape, Development-only corrective detail, and that a fake key planted
/// in the upstream fields never reaches any response body or header.
/// </summary>
public sealed class AiProviderFailureProjectionSpec
{
    private const string Provider = "openai";
    private const string SetupHint = "Set Koan:Ai:OpenAI:ApiKey or the OPENAI_API_KEY environment variable.";
    private const int ConfiguredMaxDelaySeconds = 7;

    private const string Misconfigured = "The AI provider rejected this server's credentials. The server is misconfigured; contact its operator.";
    private const string RateLimited = "The AI provider is rate limiting this server. Try again later.";
    private const string Overloaded = "The AI provider is temporarily unavailable. Try again later.";
    private const string InvalidRequest = "The AI provider rejected the request as invalid.";
    private const string Failed = "The AI provider failed to complete the request.";

    private static readonly FailureCase[] Cases =
    [
        new("unauthenticated", AiProviderFailureKind.Unauthenticated, HttpStatusCode.Unauthorized, null, 502, "provider-unauthenticated", "failed", null, Misconfigured),
        new("forbidden", AiProviderFailureKind.Forbidden, HttpStatusCode.Forbidden, null, 502, "provider-forbidden", "failed", null, Misconfigured),
        new("rate-limited with hint", AiProviderFailureKind.RateLimited, HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(12.2), 429, "provider-rate-limited", "failed", "13", RateLimited),
        new("rate-limited without hint", AiProviderFailureKind.RateLimited, HttpStatusCode.TooManyRequests, null, 429, "provider-rate-limited", "failed", "7", RateLimited),
        new("overloaded with hint", AiProviderFailureKind.Overloaded, (HttpStatusCode)529, TimeSpan.FromSeconds(5), 503, "provider-overloaded", "failed", "5", Overloaded),
        new("overloaded without hint", AiProviderFailureKind.Overloaded, HttpStatusCode.ServiceUnavailable, null, 503, "provider-overloaded", "failed", null, Overloaded),
        new("invalid request", AiProviderFailureKind.InvalidRequest, HttpStatusCode.BadRequest, null, 400, "provider-invalid-request", "invalid", null, InvalidRequest),
        new("not found", AiProviderFailureKind.NotFound, HttpStatusCode.NotFound, null, 502, "provider-not-found", "failed", null, Failed),
        new("upstream", AiProviderFailureKind.Upstream, HttpStatusCode.InternalServerError, null, 502, "provider-failed", "failed", null, Failed)
    ];

    [Fact]
    public async Task Development_maps_every_kind_with_the_corrective_detail_and_never_the_upstream_text()
    {
        AiProviderException? next = null;
        var alpha = new StubAiAdapter("alpha-ai") { OnChat = (_, _) => throw next! };
        await using var host = await StartHost(AiWebTestHost.Development, alpha);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        foreach (var failureCase in Cases)
        {
            // Development renders the vendor code, so it carries a benign one; the planted key sits in the vendor message.
            next = Throwing(failureCase, providerErrorCode: $"code_{failureCase.Kind}", providerMessage: $"upstream said {AiWebWire.FakeKey}");
            using var response = await client.SendAsync(ChatRequest(), ct);

            var problem = await AssertProblem(response, failureCase, ct);
            problem.GetProperty("detail").GetString().Should().Be(next.Message, "Development shows the corrective message for {0}", failureCase.Name);
            var errors = problem.GetProperty("errors");
            errors.GetProperty("provider")[0].GetString().Should().Be(Provider);
            errors.GetProperty("attempts")[0].GetString().Should().Be("3");
            errors.GetProperty("providerCode")[0].GetString().Should().Be($"code_{failureCase.Kind}");
        }

        alpha.ChatRequests.Should().HaveCount(Cases.Length);
    }

    [Fact]
    public async Task Development_never_renders_a_key_shaped_vendor_code_even_when_the_producer_did_not_redact_it()
    {
        // The AiProviderException constructor is public, so a producer can hand the web boundary an unredacted code.
        // Development is the only environment that writes errors.providerCode, so it is the one place this can leak.
        AiProviderException? next = null;
        var alpha = new StubAiAdapter("alpha-ai") { OnChat = (_, _) => throw next! };
        await using var host = await StartHost(AiWebTestHost.Development, alpha);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        foreach (var failureCase in Cases)
        {
            next = Throwing(failureCase, providerErrorCode: AiWebWire.FakeKey, providerMessage: $"upstream said {AiWebWire.FakeKey}");
            using var response = await client.SendAsync(ChatRequest(), ct);

            var problem = await AssertProblem(response, failureCase, ct);
            problem.GetProperty("detail").GetString().Should().Be(next.Message, "Development still shows the corrective message for {0}", failureCase.Name);
            var errors = problem.GetProperty("errors");
            errors.GetProperty("provider")[0].GetString().Should().Be(Provider);
            if (errors.TryGetProperty("providerCode", out var providerCode))
            {
                providerCode[0].GetString().Should().NotContain("not-a-real-key", "a key-shaped vendor code is redacted for {0}", failureCase.Name);
            }
        }

        alpha.ChatRequests.Should().HaveCount(Cases.Length);
    }

    [Fact]
    public async Task Production_maps_every_kind_to_a_generic_sentence_with_no_errors_and_no_upstream_text()
    {
        AiProviderException? next = null;
        var alpha = new StubAiAdapter("alpha-ai") { OnChat = (_, _) => throw next! };
        await using var host = await StartHost(AiWebTestHost.Production, alpha);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        foreach (var failureCase in Cases)
        {
            next = Throwing(failureCase, providerErrorCode: AiWebWire.FakeKey, providerMessage: $"upstream said {AiWebWire.FakeKey}");
            using var response = await client.SendAsync(ChatRequest(), ct);

            var problem = await AssertProblem(response, failureCase, ct);
            problem.GetProperty("detail").GetString().Should().Be(failureCase.GenericDetail, "Production withholds the corrective message for {0}", failureCase.Name);
            problem.TryGetProperty("errors", out _).Should().BeFalse("Production writes no provider id, attempts, or vendor code");
            problem.GetProperty("detail").GetString().Should().NotContain(Provider);
        }
    }

    [Theory]
    [InlineData(AiWebTestHost.Development)]
    [InlineData(AiWebTestHost.Production)]
    public async Task A_failure_classified_from_a_real_upstream_answer_keeps_every_request_credential_out_of_the_response(string environment)
    {
        // The upstream request carried the key in its headers and the error body echoes it in both the code and the
        // message, exactly as a careless provider might.
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.test/v1/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AiWebWire.FakeKey);
        request.Headers.TryAddWithoutValidation("x-api-key", AiWebWire.FakeKey);
        using var upstream = new HttpResponseMessage(HttpStatusCode.Unauthorized) { RequestMessage = request };
        var body = $$$"""{"error":{"message":"Incorrect API key provided: {{{AiWebWire.FakeKey}}}.","type":"invalid_request_error","code":"{{{AiWebWire.FakeKey}}}"}}""";
        upstream.Content = new StringContent(body, Encoding.UTF8, "application/json");
        var failure = AiProviderFailure.Create(upstream, Provider, SetupHint, body);
        failure.Kind.Should().Be(AiProviderFailureKind.Unauthenticated, "the 401 status classifies the failure");

        var alpha = new StubAiAdapter("alpha-ai") { OnChat = (_, _) => throw failure };
        await using var host = await StartHost(environment, alpha);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var response = await client.SendAsync(ChatRequest(), ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        var text = await response.Content.ReadAsStringAsync(ct);
        text.Should().NotContain(AiWebWire.FakeKey);
        text.Should().NotContain("Bearer");
        AiWebWire.HeaderLines(response).Should().NotContain(line => line.Contains(AiWebWire.FakeKey));

        using var document = JsonDocument.Parse(text);
        var problem = document.RootElement;
        problem.GetProperty("word").GetString().Should().Be("provider-unauthenticated");
        if (environment == AiWebTestHost.Development)
        {
            problem.GetProperty("detail").GetString().Should().Contain("OPENAI_API_KEY", "the corrective detail names what to set");
            problem.GetProperty("errors").GetProperty("provider")[0].GetString().Should().Be(Provider);
        }
        else
        {
            problem.GetProperty("detail").GetString().Should().Be(Misconfigured);
        }
    }

    [Fact]
    public async Task A_rate_limited_upstream_answer_carries_its_Retry_After_through_to_the_caller()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.test/v1/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AiWebWire.FakeKey);
        using var upstream = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { RequestMessage = request };
        upstream.Headers.TryAddWithoutValidation("Retry-After", "17");
        const string body = """{"error":{"message":"Rate limit reached for requests.","type":"requests","code":"rate_limit_exceeded"}}""";
        var failure = AiProviderFailure.Create(upstream, Provider, SetupHint, body);

        var alpha = new StubAiAdapter("alpha-ai") { OnChat = (_, _) => throw failure };
        await using var host = await StartHost(AiWebTestHost.Development, alpha);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var response = await client.SendAsync(ChatRequest(), ct);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        AiWebWire.Header(response, "Retry-After").Should().Be("17", "the provider's own hint wins over the configured fallback");
        var problem = await AiWebWire.ReadJson(response, ct);
        problem.GetProperty("word").GetString().Should().Be("provider-rate-limited");
        problem.GetProperty("errors").GetProperty("providerCode")[0].GetString().Should().Be("rate_limit_exceeded");
        problem.GetProperty("detail").GetString().Should().Contain("Koan:Ai:Retry:MaxAttempts");
    }

    [Fact]
    public async Task Embeddings_failures_map_through_the_same_Problem()
    {
        var failure = new AiProviderException(
            Provider,
            AiProviderFailureKind.Overloaded,
            HttpStatusCode.ServiceUnavailable,
            "AI provider 'openai' is overloaded (HTTP 503).",
            TimeSpan.FromSeconds(9),
            "server_overloaded",
            $"busy; key {AiWebWire.FakeKey}",
            2);
        var alpha = new StubAiAdapter("alpha-ai") { OnEmbed = (_, _) => throw failure };
        await using var host = await StartHost(AiWebTestHost.Production, alpha);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var response = await client.SendAsync(AiWebWire.Post("/ai/embeddings", """{ "input": ["hello"] }"""), ct);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
        AiWebWire.Header(response, "Retry-After").Should().Be("9");
        var text = await response.Content.ReadAsStringAsync(ct);
        text.Should().NotContain(AiWebWire.FakeKey);
        using var document = JsonDocument.Parse(text);
        document.RootElement.GetProperty("word").GetString().Should().Be("provider-overloaded");
        document.RootElement.GetProperty("detail").GetString().Should().Be(Overloaded);
        alpha.EmbedRequests.Should().ContainSingle();
    }

    private static async Task<AiWebTestHost> StartHost(string environment, StubAiAdapter adapter)
    {
        var host = await AiWebTestHost.Start(
            environment,
            [adapter],
            configureServices: null,
            settings: new Dictionary<string, string?>
            {
                ["Koan:AI:Web:AllowAnonymousInProduction"] = "true",
                ["Koan:Ai:Retry:MaxDelaySeconds"] = ConfiguredMaxDelaySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
        host.AddSource(AiWebTestSources.Create("alpha", adapter.Id, 60, AiWebTestSources.Chat, AiWebTestSources.Embedding));
        return host;
    }

    private static HttpRequestMessage ChatRequest()
        => AiWebWire.Post("/ai/chat", """{ "messages": [ { "role": "user", "content": "hello" } ] }""");

    private static AiProviderException Throwing(FailureCase failureCase, string providerErrorCode, string providerMessage)
        => new(
            Provider,
            failureCase.Kind,
            failureCase.Upstream,
            $"AI provider '{Provider}' failed as {failureCase.Kind} (HTTP {(int)failureCase.Upstream}). {SetupHint}",
            failureCase.RetryAfter,
            providerErrorCode,
            providerMessage,
            attempts: 3);

    private static async Task<JsonElement> AssertProblem(HttpResponseMessage response, FailureCase failureCase, CancellationToken ct)
    {
        ((int)response.StatusCode).Should().Be(failureCase.ExpectedStatus, "{0} maps to {1}", failureCase.Name, failureCase.ExpectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
        AiWebWire.Header(response, "Retry-After").Should().Be(failureCase.ExpectedRetryAfter, "Retry-After for {0}", failureCase.Name);

        var text = await response.Content.ReadAsStringAsync(ct);
        text.Should().NotContain(AiWebWire.FakeKey, "no upstream text reaches the body for {0}", failureCase.Name);
        text.Should().NotContain("upstream said");
        AiWebWire.HeaderLines(response).Should().NotContain(line => line.Contains(AiWebWire.FakeKey));

        using var document = JsonDocument.Parse(text);
        var problem = document.RootElement.Clone();
        problem.GetProperty("status").GetInt32().Should().Be(failureCase.ExpectedStatus);
        problem.GetProperty("word").GetString().Should().Be(failureCase.ExpectedWord, "word for {0}", failureCase.Name);
        problem.GetProperty("kind").GetString().Should().Be(failureCase.ExpectedKind);
        problem.GetProperty("title").GetString().Should().Be(failureCase.ExpectedKind == "invalid" ? "Invalid" : "Failed");
        return problem;
    }

    private sealed record FailureCase(
        string Name,
        AiProviderFailureKind Kind,
        HttpStatusCode Upstream,
        TimeSpan? RetryAfter,
        int ExpectedStatus,
        string ExpectedWord,
        string ExpectedKind,
        string? ExpectedRetryAfter,
        string GenericDetail);
}
