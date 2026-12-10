using System.Collections.Concurrent;
using Koan.Core;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Orchestration.Composition;
using Koan.Core.Logging;
using Koan.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Koan.Tests.Core.Unit.Specs.Health;

namespace Koan.Tests.Core.Unit.Specs.Redaction;

[Collection(HealthProbeSchedulerOwnershipCollection.Name)]
public sealed class RedactorSpec
{
    [Fact]
    public void Structured_Koan_log_context_is_deidentified_at_the_shared_sink()
    {
        const string action = "redaction.structured-sink";
        const string connectionSecret = "SinkConnectionSecret";
        const string uriSecret = "SinkUriSecret";
        const string exceptionSecret = "SinkExceptionSecret";
        (string Key, object? Value)[]? captured = null;

        KoanLog.TestSink = (_, _, candidateAction, _, context) =>
        {
            if (candidateAction == action) captured = context;
        };

        try
        {
            KoanLog.ConfigInfo(
                logger: null,
                action,
                "probe",
                ("connection", $"Server=db;Password={connectionSecret};Database=app"),
                ("endpoint", new Uri($"https://agent:{uriSecret}@example.test/path?view=full")),
                ("failure", new InvalidOperationException($"Request failed (Password={exceptionSecret})")),
                ("count", 7));
        }
        finally
        {
            KoanLog.TestSink = null;
        }

        captured.Should().NotBeNull();
        var rendered = string.Join(" | ", captured!.Select(item => $"{item.Key}={item.Value}"));
        rendered.Should().NotContain(connectionSecret);
        rendered.Should().NotContain(uriSecret);
        rendered.Should().NotContain(exceptionSecret);
        rendered.ToLowerInvariant().Should().Contain("password=***");
        rendered.Should().Contain("https://***@example.test/path?view=full");
        captured.Single(item => item.Key == "count").Value.Should().Be(7,
            "non-string structured values must retain their type and value");
    }

    [Theory]
    [InlineData("Server=db;Password=plain-secret;Database=app", "plain-secret")]
    [InlineData("Server=db;Password=\"Super Secret\";Database=app", "Super Secret")]
    [InlineData("Server=db;Password=\"Super;Secret\";Database=app", "Super;Secret")]
    [InlineData("Server=db;User Id=\"Jane Doe\";Password=secret;Database=app", "Jane Doe")]
    public void Connection_string_credentials_are_masked(string input, string sensitiveValue)
    {
        var result = Koan.Core.Redactor.DeIdentify(input);

        result.Should().NotContain(sensitiveValue);
        result.Should().Contain("***");
        result.ToLowerInvariant().Should().Contain("database=app");
    }

    [Theory]
    [InlineData("Server=db;Password=\"Super Secret")]
    [InlineData("Server=db;Password=secret;Broken")]
    [InlineData("localhost:6379,password=secret,ssl=true")]
    [InlineData("Connection failed (Password=secret)")]
    [InlineData("Connection failed (Password)=secret")]
    public void Malformed_or_nonstandard_sensitive_strings_fail_closed(string input)
    {
        Koan.Core.Redactor.DeIdentify(input).Should().Be("(masked)");
    }

    [Fact]
    public void Quoted_sensitive_keys_are_masked_when_the_connection_grammar_accepts_them()
    {
        var result = Koan.Core.Redactor.DeIdentify("Server=db;'Password'=QuotedKeySecret");

        result.Should().NotContain("QuotedKeySecret");
        result.Should().Contain("***");
    }

    [Fact]
    public void Uri_user_information_and_sensitive_query_parameters_are_masked()
    {
        const string input =
            "mongodb+srv://agent:UserInfoSecret@cluster.example/app?view=full&api_key=QuerySecret&password=\"Query;With&Delimiters\"&sig=SignedSecret#access_token=FragmentSecret&status=ok";

        var result = Koan.Core.Redactor.DeIdentify(input);

        result.Should().Be(
            "mongodb+srv://***@cluster.example/app?view=full&api_key=***&password=***&sig=***#access_token=***&status=ok");
    }

    [Fact]
    public void Nonstandard_uri_path_credentials_fail_closed()
    {
        Koan.Core.Redactor.DeIdentify("https://example.test/app;password=PathSecret")
            .Should().Be("(masked)");
    }

    [Theory]
    [InlineData("Failed to connect to mongodb://agent:EmbeddedSecret@db.example/app", "EmbeddedSecret")]
    [InlineData("Endpoint=https://agent:NestedSecret@db.example;Database=app", "NestedSecret")]
    public void Credentialed_uris_are_masked_inside_prose_and_connection_values(
        string input,
        string sensitiveValue)
    {
        var result = Koan.Core.Redactor.DeIdentify(input);

        result.Should().NotContain(sensitiveValue);
        result.Should().Contain("***@", "the useful endpoint shape should remain when its grammar is unambiguous");
    }

    [Theory]
    [InlineData("x-amz-security-token")]
    [InlineData("session_token")]
    [InlineData("auth_token")]
    [InlineData("api_token")]
    [InlineData("x-goog-signature")]
    [InlineData("x-goog-credential")]
    public void Common_signed_endpoint_token_keys_are_masked(string key)
    {
        var result = Koan.Core.Redactor.DeIdentify($"https://example.test/object?view=full&{key}=CloudSecret");

        result.Should().NotContain("CloudSecret");
        result.Should().Contain($"{key}=***");
    }

    [Theory]
    [InlineData("Server=db;AdminPassword=CompoundSecret;Database=app")]
    [InlineData("Server=db;sslpassword=CompoundSecret;Database=app")]
    [InlineData("Server=db;ApiSecret=CompoundSecret;Database=app")]
    [InlineData("Server=db;clientSecretValue=CompoundSecret;Database=app")]
    [InlineData("Server=db;private_key=CompoundSecret;Database=app")]
    [InlineData("Server=db;Admin Password=CompoundSecret;Database=app")]
    [InlineData("Server=db;User Id=jane;DbPassword=CompoundSecret;Database=app")]
    public void Compound_credential_keys_are_masked_at_a_word_end(string input)
    {
        var result = Koan.Core.Redactor.DeIdentify(input);

        result.Should().NotContain("CompoundSecret");
        result.Should().NotContain("jane");
    }

    [Theory]
    [InlineData("https://example.test/object?view=full&key=GenericSecret")]
    [InlineData("https://example.test/cb?code=GenericSecret&state=ok")]
    [InlineData("https://example.test/cb?AdminToken=GenericSecret")]
    public void Generic_credential_query_names_are_masked(string input)
    {
        Koan.Core.Redactor.DeIdentify(input).Should().NotContain("GenericSecret");
    }

    [Theory]
    [InlineData("{\"password\": \"GenericSecret\"}")]
    [InlineData("{\"adminPassword\":\"GenericSecret\",\"host\":\"db\"}")]
    public void Json_shaped_credentials_fail_closed(string input)
    {
        Koan.Core.Redactor.DeIdentify(input).Should().Be("(masked)");
    }

    [Theory]
    [InlineData("upstream rejected sk-proj1234567890abcdef for this call", "sk-proj1234567890abcdef")]
    [InlineData("request to ?x=AIzaSyA1234567890abcdefghijkl failed", "AIzaSyA1234567890abcdefghijkl")]
    public void Key_shaped_tokens_are_scrubbed_from_free_text(string input, string token)
    {
        var result = Koan.Core.Redactor.DeIdentify(input);

        result.Should().NotContain(token).And.Contain(Koan.Core.Redactor.Replacement);
    }

    [Theory]
    [InlineData("sent Authorization: Bearer abc.def.ghi to upstream", "abc.def.ghi")]
    [InlineData("Authorization: Basic dXNlcjpwYXNz", "dXNlcjpwYXNz")]
    [InlineData("config password: hunter2 rejected", "hunter2")]
    [InlineData("x-api-key: FakeHeaderKey99 rejected", "FakeHeaderKey99")]
    [InlineData("client_secret: \"two words\" rejected", "two words")]
    [InlineData("call used Bearer fakeBearerValue123 and failed", "fakeBearerValue123")]
    [InlineData("rejected eyJhbGciOiJI.eyJzdWIiOiIx.SflKxwRJSMeKKF2QT4 today", "eyJhbGciOiJI")]
    public void Colon_header_bearer_and_jwt_forms_are_scrubbed_from_free_text(string input, string secret)
    {
        var result = Koan.Core.Redactor.DeIdentify(input);

        result.Should().NotContain(secret).And.Contain(Koan.Core.Redactor.Replacement);
    }

    [Theory]
    [InlineData("retry after: 30 seconds")]
    [InlineData("error code: 404 from upstream")]
    public void Colon_forms_without_a_credential_word_are_left_alone(string input)
    {
        Koan.Core.Redactor.DeIdentify(input).Should().Be(input);
    }

    [Fact]
    public void Words_that_merely_contain_a_key_prefix_are_not_scrubbed()
    {
        Koan.Core.Redactor.DeIdentify("queued task-dispatcher-one").Should().Be("queued task-dispatcher-one");
    }

    [Theory]
    [InlineData(null, "(null)")]
    [InlineData("", "(null)")]
    [InlineData("Server=db;Database=app", "Server=db;Database=app")]
    [InlineData("Server=db;Passages=visible", "Server=db;Passages=visible")]
    [InlineData("https://example.test/path?view=full", "https://example.test/path?view=full")]
    public void Inputs_without_sensitive_material_preserve_the_existing_contract(string? input, string expected)
    {
        Koan.Core.Redactor.DeIdentify(input).Should().Be(expected);
    }

    [Fact]
    public async Task Shared_discovery_logs_never_emit_raw_candidate_credentials()
    {
        var capture = new LogCapture();
        var adapter = new SensitiveCandidateAdapter(new CapturingLogger<SensitiveCandidateAdapter>(capture));
        using var services = new ServiceCollection().BuildServiceProvider();
        var coordinator = new ServiceDiscoveryCoordinator(
            [adapter],
            new ServiceDiscoveryRuntime(services, ServiceDiscoveryPlan.Empty),
            new CapturingLogger<ServiceDiscoveryCoordinator>(capture));

        var result = await coordinator.DiscoverService("redaction-test", new DiscoveryContext
        {
            Environment = new Koan.Tests.Core.Unit.Orchestration.ServiceDiscoveryPlanSpec.DevelopmentHost(),
            RequireHealthValidation = false
        });

        result.IsSuccessful.Should().BeTrue();
        result.ServiceUrl.Should().Contain("CandidateSecret", "discovery results remain application-facing values");
        capture.Messages.Should().NotContain(message => message.Contains("CandidateSecret", StringComparison.Ordinal));
        capture.Messages.Should().NotContain(message => message.Contains("QuerySecret", StringComparison.Ordinal));
        capture.Messages.Should().Contain(message => message.Contains("***@", StringComparison.Ordinal));
        capture.Messages.Should().Contain(message => message.Contains("api_key=***", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Shared_discovery_health_failures_never_emit_raw_exception_credentials()
    {
        var capture = new LogCapture();
        var adapter = new FailingSensitiveCandidateAdapter(
            new CapturingLogger<FailingSensitiveCandidateAdapter>(capture));
        using var services = new ServiceCollection().BuildServiceProvider();
        var coordinator = new ServiceDiscoveryCoordinator(
            [adapter],
            new ServiceDiscoveryRuntime(services, ServiceDiscoveryPlan.Empty),
            new CapturingLogger<ServiceDiscoveryCoordinator>(capture));

        var result = await coordinator.DiscoverService("redaction-test", new DiscoveryContext
        {
            Environment = new Koan.Tests.Core.Unit.Orchestration.ServiceDiscoveryPlanSpec.DevelopmentHost(),
            RequireHealthValidation = true
        });

        result.IsSuccessful.Should().BeFalse();
        capture.Messages.Should().NotContain(message => message.Contains("CandidateSecret", StringComparison.Ordinal));
        capture.Messages.Should().NotContain(message => message.Contains("QuerySecret", StringComparison.Ordinal));
        capture.Messages.Should().NotContain(message => message.Contains("HealthSecret", StringComparison.Ordinal));
        capture.Messages.Should().Contain(message => message.Contains("error=(masked)", StringComparison.OrdinalIgnoreCase));
    }

    [KoanService(ServiceKind.Database, shortCode: "redaction-test", name: "Redaction Test",
        Scheme = "tcp", Host = "redaction-test", EndpointPort = 1,
        LocalScheme = "tcp", LocalHost = "localhost", LocalPort = 1)]
    private sealed class SensitiveCandidateFactory { }

    private sealed class SensitiveCandidateAdapter(ILogger<SensitiveCandidateAdapter> logger)
        : ServiceDiscoveryAdapterBase(new ConfigurationBuilder().Build(), logger)
    {
        private const string SensitiveCandidate =
            "amqp://agent:CandidateSecret@broker.example:5672/app?api_key=QuerySecret";

        public override string ServiceName => "redaction-test";

        protected override Type GetFactoryType() => typeof(SensitiveCandidateFactory);

        protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates() =>
            [new DiscoveryCandidate(SensitiveCandidate, "environment", 0)];

        public override ValueTask<Koan.Core.Routes.ProbeResult> Probe(string route, CancellationToken ct) =>
            ValueTask.FromResult(Koan.Core.Routes.ProbeResult.Reached("answered"));
    }

    private sealed class FailingSensitiveCandidateAdapter(ILogger<FailingSensitiveCandidateAdapter> logger)
        : ServiceDiscoveryAdapterBase(new ConfigurationBuilder().Build(), logger)
    {
        private const string SensitiveCandidate =
            "amqp://agent:CandidateSecret@broker.example:5672/app?api_key=QuerySecret";

        public override string ServiceName => "redaction-test";

        protected override Type GetFactoryType() => typeof(SensitiveCandidateFactory);

        protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates() =>
            [new DiscoveryCandidate(SensitiveCandidate, "environment", 0)];

        // Breaks the probe contract on purpose: the layer's bound must still classify and redact what it throws.
        public override ValueTask<Koan.Core.Routes.ProbeResult> Probe(string route, CancellationToken ct) =>
            throw new InvalidOperationException("Health probe failed (Password=HealthSecret)");
    }

    [Theory]
    [InlineData("key sk-proj-FAKEfakeFAKEfake0123456789 refused", "sk-proj-FAKEfakeFAKEfake0123456789")]
    [InlineData("google AIzaFAKEfakeFAKEfakeFAKEfake0000000 refused", "AIzaFAKEfakeFAKEfakeFAKEfake0000000")]
    [InlineData("zhipu 0123456789abcdef0123456789abcdef.FakeSecretPart refused", "FakeSecretPart")]
    [InlineData("header Bearer fake-token-value-4411 refused", "fake-token-value-4411")]
    [InlineData("account org-FAKEfakeFAKEfake00001111 refused", "org-FAKEfakeFAKEfake00001111")]
    [InlineData("url https://h.test/x?api_key=fake-query-secret-77&page=2 refused", "fake-query-secret-77")]
    public void Redact_removes_every_key_shaped_token(string text, string secret)
    {
        var redacted = Redactor.Redact(text, [], 1_000);

        redacted.Should().NotContain(secret).And.Contain(Redactor.Replacement).And.EndWith("refused");
    }

    [Fact]
    public void Redact_removes_known_values_folds_lines_and_bounds_the_result()
    {
        const string known = "plain-fake-value-0099";

        var redacted = Redactor.Redact($"first {known}\r\nsecond {known} " + new string('x', 500), [known], 64);

        redacted.Should().NotContain(known).And.NotContain("\n");
        redacted!.Length.Should().BeLessThanOrEqualTo(64);
        Redactor.Redact(null, [known], 64).Should().BeNull();
        Redactor.Redact("   ", [known], 64).Should().BeNull();
    }

    [Fact]
    public void Secrets_of_a_request_are_its_secret_header_values_cookie_values_and_secret_query_values()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://h.test/x?sig=fake-sig-41&page=2");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer fake-bearer-71");
        request.Headers.TryAddWithoutValidation("Cookie", "session=fake-cookie-23; theme=dark");
        request.Headers.TryAddWithoutValidation("x-tenant", "fake-tenant-11");
        request.Headers.TryAddWithoutValidation("x-public", "visible-value");

        var secrets = Redactor.SecretsOf(request, ["Authorization", "Cookie", "x-tenant"], ["sig"]);

        secrets.Should().Contain(["fake-bearer-71", "fake-cookie-23", "fake-tenant-11", "fake-sig-41"]);
        secrets.Should().NotContain("visible-value").And.NotContain("2");
    }

    private sealed class LogCapture
    {
        public ConcurrentQueue<string> Messages { get; } = new();
    }

    private sealed class CapturingLogger<T>(LogCapture capture) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            capture.Messages.Enqueue(formatter(state, exception));
    }
}
