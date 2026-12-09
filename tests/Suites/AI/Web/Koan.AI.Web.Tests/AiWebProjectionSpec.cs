using Koan.AI.Contracts;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using AwesomeAssertions;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Web.Options;
using Koan.AI.Web.Tests.Support;
using Koan.Core;
using Koan.Core.Hosting.App;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.AI.Web.Tests;

public sealed class AiWebProjectionSpec
{
    [Fact]
    public async Task Package_reference_and_AddKoan_expose_an_inspectable_inactive_projection()
    {
        using var host = await Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(AiWebTestHost.HeldWorkers))
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment("Test");
                web.ConfigureServices(services => services.AddKoan());
                web.Configure(_ => { });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        using var client = host.GetTestClient();
        using var healthResponse = await client.GetAsync("/ai/health", TestContext.Current.CancellationToken);
        using var capabilityResponse = await client.GetAsync("/ai/capabilities", TestContext.Current.CancellationToken);

        healthResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var health = await healthResponse.Content.ReadFromJsonAsync<HealthEnvelope>(TestContext.Current.CancellationToken);
        health.Should().NotBeNull();
        health!.State.Should().Be("Inactive");
        health.Adapters.Should().Be(0);
        health.Message.Should().Contain("no provider adapter");

        capabilityResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var capabilities = await capabilityResponse.Content.ReadFromJsonAsync<object[]>(TestContext.Current.CancellationToken);
        capabilities.Should().BeEmpty();

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Production_without_auth_keeps_health_open_and_fails_closed_on_ai_and_model_management_routes()
    {
        using var host = await Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(AiWebTestHost.HeldWorkers))
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment("Production");
                web.ConfigureServices(services => services.AddKoan());
                web.Configure(_ => { });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        using var client = host.GetTestClient();

        using var healthResponse = await client.GetAsync("/ai/health", TestContext.Current.CancellationToken);
        healthResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        using var modelsResponse = await client.GetAsync("/ai/models", TestContext.Current.CancellationToken);
        modelsResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        modelsResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var modelsProblem = await modelsResponse.Content.ReadFromJsonAsync<ProblemEnvelope>(TestContext.Current.CancellationToken);
        modelsProblem.Should().NotBeNull();
        modelsProblem!.Status.Should().Be(401);
        modelsProblem.Kind.Should().Be("gated");

        using var chatResponse = await client.PostAsJsonAsync(
            "/ai/chat",
            new { messages = new[] { new { role = "user", content = "hello" } } },
            TestContext.Current.CancellationToken);
        chatResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        chatResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var chatProblem = await chatResponse.Content.ReadFromJsonAsync<ProblemEnvelope>(TestContext.Current.CancellationToken);
        chatProblem.Should().NotBeNull();
        chatProblem!.Status.Should().Be(401);

        using var installResponse = await client.PostAsJsonAsync(
            "/ai/adapters/x/models/install",
            new { model = "llama3" },
            TestContext.Current.CancellationToken);
        installResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        installResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var installProblem = await installResponse.Content.ReadFromJsonAsync<ProblemEnvelope>(TestContext.Current.CancellationToken);
        installProblem.Should().NotBeNull();
        installProblem!.Status.Should().Be(403);
        installProblem.Kind.Should().Be("gated");

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Production_model_management_requires_both_explicit_enable_and_authentication()
    {
        using var host = await Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(AiWebTestHost.HeldWorkers))
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment("Production");
                web.ConfigureServices(services =>
                {
                    services.AddAuthentication("Test")
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
                    services.AddKoan();
                    services.Configure<AiWebOptions>(opts =>
                    {
                        opts.AllowAnonymousInProduction = true;
                        opts.EnableModelManagement = true;
                    });
                });
                web.Configure(_ => { });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        using var anonClient = host.GetTestClient();
        using var capsResponse = await anonClient.GetAsync("/ai/capabilities", TestContext.Current.CancellationToken);
        capsResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Even with AllowAnonymousInProduction=true and EnableModelManagement=true, Production model management requires auth.
        using var anonInstall = await anonClient.PostAsJsonAsync(
            "/ai/adapters/x/models/install",
            new { model = "llama3" },
            TestContext.Current.CancellationToken);
        anonInstall.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Authenticated request passes the auth/model-management gate and reaches the controller (404 for unknown adapter 'x').
        using var authedClient = host.GetTestClient();
        authedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test", "operator-1");
        using var authedInstall = await authedClient.PostAsJsonAsync(
            "/ai/adapters/x/models/install",
            new { model = "llama3" },
            TestContext.Current.CancellationToken);
        authedInstall.StatusCode.Should().Be(HttpStatusCode.NotFound);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Models_redacts_exception_messages_outside_development_and_Ocr_enforces_size_limit()
    {
        using var host = await Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(AiWebTestHost.HeldWorkers))
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment("Test");
                web.ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddAiProvider(static _ => new FailingAdapter());
                    services.Configure<AiWebOptions>(opts => opts.MaxOcrFileBytes = 16);
                });
                web.Configure(_ => { });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        using var client = host.GetTestClient();

        using var modelsResponse = await client.GetAsync("/ai/models", TestContext.Current.CancellationToken);
        modelsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await modelsResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using (var doc = JsonDocument.Parse(json))
        {
            var failures = doc.RootElement.GetProperty("failures");
            failures.GetArrayLength().Should().Be(1);
            var error = failures[0].GetProperty("error").GetString();
            error.Should().Be("Adapter model listing failed.");
            error.Should().NotContain("SECRET_INTERNAL_CONNECTION_STRING");
        }

        using var form = new MultipartFormDataContent();
        var oversized = new ByteArrayContent(new byte[32]);
        oversized.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(oversized, "file", "oversized.png");

        using var ocrResponse = await client.PostAsync("/ai/ocr", form, TestContext.Current.CancellationToken);
        ocrResponse.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        var ocrProblem = await ocrResponse.Content.ReadFromJsonAsync<ProblemEnvelope>(TestContext.Current.CancellationToken);
        ocrProblem.Should().NotBeNull();
        ocrProblem!.Status.Should().Be(413);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private sealed record HealthEnvelope(string State, int Adapters, string Message);

    private sealed record ProblemEnvelope(int Status, string? Detail, string? Kind);

    private sealed class FailingAdapter : IAiModelCatalog
    {
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local };
        public string Id => "failing-adapter";
        public string Name => "Failing Adapter";
        public string Type => "test";

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromException<IReadOnlyList<AiModelDescriptor>>(
                new InvalidOperationException("SECRET_INTERNAL_CONNECTION_STRING leaked"));
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Test ", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var subject = header["Test ".Length..].Trim();
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, subject) };
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
