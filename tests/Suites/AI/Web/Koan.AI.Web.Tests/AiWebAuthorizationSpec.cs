using System.Net;
using AwesomeAssertions;
using Koan.AI.Web.Tests.Support;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.AI.Web.Tests;

/// <summary>
/// The projection's caller boundary on every operation route (<c>chat</c>, <c>chat/stream</c>, <c>embeddings</c>,
/// <c>sources</c>, <c>sources/select</c>): fail-closed in Production, anonymous in Test and Development,
/// <c>RequireAuthentication</c> and <c>Policy</c> enforced; <c>/ai/health</c> always open.
/// </summary>
public sealed class AiWebAuthorizationSpec
{
    private const string PolicyName = "ai-callers";
    private const string RequiredScope = "ai";

    private static readonly (string Name, string Method, string Path, string? Body)[] Routes =
    [
        ("chat", "POST", "/ai/chat", """{ "messages": [ { "role": "user", "content": "hi" } ] }"""),
        ("chat/stream", "POST", "/ai/chat/stream", """{ "messages": [ { "role": "user", "content": "hi" } ] }"""),
        ("embeddings", "POST", "/ai/embeddings", """{ "input": ["hi"] }"""),
        ("sources", "GET", "/ai/sources", null),
        ("sources/select", "POST", "/ai/sources/select", """{ "reset": true }""")
    ];

    [Fact]
    public async Task Production_requires_authentication_on_every_operation_route_while_health_stays_open()
    {
        var alpha = new StubAiAdapter("alpha-ai");
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Production, alpha);
        AddRoutableSource(host);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        foreach (var route in Routes)
        {
            using var response = await client.SendAsync(Build(route, authorization: null), ct);
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "{0} is closed to anonymous Production callers", route.Name);
            response.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
            var problem = await AiWebWire.ReadJson(response, ct);
            problem.GetProperty("status").GetInt32().Should().Be(401);
            problem.GetProperty("kind").GetString().Should().Be("gated");
        }

        alpha.ChatRequests.Should().BeEmpty();
        alpha.StreamRequests.Should().BeEmpty();
        alpha.EmbedRequests.Should().BeEmpty();

        using var health = await client.GetAsync("/ai/health", ct);
        health.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Production_admits_an_authenticated_caller_and_challenges_an_anonymous_one_through_the_scheme()
    {
        var alpha = new StubAiAdapter("alpha-ai");
        await using var host = await AiWebTestHost.Start(
            AiWebTestHost.Production,
            [alpha],
            services => services
                .AddAuthentication(AiWebTestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, AiWebTestAuthHandler>(AiWebTestAuthHandler.SchemeName, _ => { }),
            settings: null);
        AddRoutableSource(host);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        foreach (var route in Routes)
        {
            using var anonymous = await client.SendAsync(Build(route, authorization: null), ct);
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "{0} challenges an anonymous caller", route.Name);

            using var authenticated = await client.SendAsync(Build(route, "Test operator-1"), ct);
            authenticated.StatusCode.Should().Be(HttpStatusCode.OK, "{0} admits an authenticated caller", route.Name);
        }

        alpha.ChatRequests.Should().ContainSingle();
        alpha.StreamRequests.Should().ContainSingle();
        alpha.EmbedRequests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(AiWebTestHost.Test)]
    [InlineData(AiWebTestHost.Development)]
    public async Task Test_and_Development_admit_anonymous_callers_on_every_route(string environment)
    {
        var alpha = new StubAiAdapter("alpha-ai");
        await using var host = await AiWebTestHost.Start(environment, alpha);
        AddRoutableSource(host);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        foreach (var route in Routes)
        {
            using var response = await client.SendAsync(Build(route, authorization: null), ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, "{0} is anonymous in {1}", route.Name, environment);
        }

        alpha.ChatRequests.Should().ContainSingle();
        alpha.StreamRequests.Should().ContainSingle();
        alpha.EmbedRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task RequireAuthentication_true_closes_the_routes_outside_Production_and_Production_consent_opens_them()
    {
        var ct = TestContext.Current.CancellationToken;

        var closed = new StubAiAdapter("alpha-ai");
        await using (var host = await AiWebTestHost.Start(
                         AiWebTestHost.Test,
                         [closed],
                         configureServices: null,
                         settings: new Dictionary<string, string?> { ["Koan:AI:Web:RequireAuthentication"] = "true" }))
        {
            AddRoutableSource(host);
            using var client = host.CreateClient();
            foreach (var route in Routes)
            {
                using var response = await client.SendAsync(Build(route, authorization: null), ct);
                response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "RequireAuthentication=true closes {0} in Test", route.Name);
            }

            using var health = await client.GetAsync("/ai/health", ct);
            health.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        closed.ChatRequests.Should().BeEmpty();

        var consented = new StubAiAdapter("alpha-ai");
        await using (var host = await AiWebTestHost.Start(
                         AiWebTestHost.Production,
                         [consented],
                         configureServices: null,
                         settings: new Dictionary<string, string?> { ["Koan:AI:Web:AllowAnonymousInProduction"] = "true" }))
        {
            AddRoutableSource(host);
            using var client = host.CreateClient();
            foreach (var route in Routes)
            {
                using var response = await client.SendAsync(Build(route, authorization: null), ct);
                response.StatusCode.Should().Be(HttpStatusCode.OK, "AllowAnonymousInProduction=true opens {0}", route.Name);
            }
        }

        consented.ChatRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task Policy_option_is_enforced_on_every_operation_route()
    {
        var alpha = new StubAiAdapter("alpha-ai");
        await using var host = await AiWebTestHost.Start(
            AiWebTestHost.Test,
            [alpha],
            services =>
            {
                services
                    .AddAuthentication(AiWebTestAuthHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, AiWebTestAuthHandler>(AiWebTestAuthHandler.SchemeName, _ => { });
                services.AddAuthorization(options =>
                    options.AddPolicy(PolicyName, policy => policy.RequireClaim(AiWebTestAuthHandler.ScopeClaim, RequiredScope)));
            },
            new Dictionary<string, string?> { ["Koan:AI:Web:Policy"] = PolicyName });
        AddRoutableSource(host);
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        foreach (var route in Routes)
        {
            using var anonymous = await client.SendAsync(Build(route, authorization: null), ct);
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "{0} challenges a caller the policy cannot evaluate", route.Name);

            using var unscoped = await client.SendAsync(Build(route, "Test operator-1"), ct);
            unscoped.StatusCode.Should().Be(HttpStatusCode.Forbidden, "{0} forbids a caller without the policy's claim", route.Name);

            using var scoped = await client.SendAsync(Build(route, $"Test operator-1 {RequiredScope}"), ct);
            scoped.StatusCode.Should().Be(HttpStatusCode.OK, "{0} admits a caller that satisfies the policy", route.Name);
        }

        alpha.ChatRequests.Should().ContainSingle("only the policy-satisfying chat call reached the adapter");
        alpha.StreamRequests.Should().ContainSingle();
        alpha.EmbedRequests.Should().ContainSingle();

        using var health = await client.GetAsync("/ai/health", ct);
        health.StatusCode.Should().Be(HttpStatusCode.OK, "health is anonymous whatever the policy");
    }

    private static void AddRoutableSource(AiWebTestHost host)
        => host.AddSource(AiWebTestSources.Create("alpha", "alpha-ai", 60, AiWebTestSources.Chat, AiWebTestSources.Embedding));

    private static HttpRequestMessage Build((string Name, string Method, string Path, string? Body) route, string? authorization)
    {
        var request = route.Body is null
            ? new HttpRequestMessage(new HttpMethod(route.Method), route.Path)
            : AiWebWire.Post(route.Path, route.Body);
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        return request;
    }
}
