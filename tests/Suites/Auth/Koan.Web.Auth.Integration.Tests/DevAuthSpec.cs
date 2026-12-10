using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Net.Sockets;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
using Koan.Web.Context;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.Auth.Integration.Tests;

public sealed class DevAuthSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Development_allows_dev_persona_login_with_zero_external_providers_and_authenticates_me()
    {
        await using var app = await App.Start("Development", new()
        {
            ["Koan:Web:Auth:Providers:test:Enabled"] = "false",
            ["Koan:Web:Auth:Providers:test-oidc:Enabled"] = "false",
        });
        using var client = app.NewClient();

        using var discovery = await client.GetAsync("/.well-known/auth/providers", Ct);
        discovery.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await discovery.Content.ReadAsStringAsync(Ct)))
            doc.RootElement.EnumerateArray().Should().BeEmpty("zero external OAuth providers are enabled");

        using var personas = await client.GetAsync("/auth/dev", Ct);
        personas.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await personas.Content.ReadAsStringAsync(Ct)))
        {
            (doc.RootElement.TryGetProperty("currentSubject", out var currentSubject)
                ? currentSubject.ValueKind
                : JsonValueKind.Null).Should().Be(JsonValueKind.Null);
            doc.RootElement.GetProperty("personas").EnumerateArray()
                .Select(p => p.GetProperty("subject").GetString())
                .Should().Contain(["admin", "alice", "bob"]);
        }

        using var login = await client.PostAsJsonAsync("/auth/dev/login", new
        {
            subject = "ada",
            name = "Ada Lovelace",
            email = "ada@example.test",
            roles = new[] { "analyst", "editor" },
            tenantId = "acme"
        }, Ct);
        login.StatusCode.Should().Be(HttpStatusCode.OK);

        using var me = await client.GetAsync("/me", Ct);
        me.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await me.Content.ReadAsStringAsync(Ct)))
        {
            doc.RootElement.GetProperty("id").GetString().Should().Be("ada");
            doc.RootElement.GetProperty("displayName").GetString().Should().Be("Ada Lovelace");
            doc.RootElement.GetProperty("email").GetString().Should().Be("ada@example.test");
            doc.RootElement.GetProperty("roles").EnumerateArray().Select(r => r.GetString())
                .Should().BeEquivalentTo(["analyst", "editor"]);
        }

        using var logout = await client.PostAsync("/auth/dev/logout", content: null, Ct);
        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var afterLogout = await client.GetAsync("/me", Ct);
        afterLogout.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Production_returns_404_even_when_dev_enabled_is_configured()
    {
        await using var app = await App.Start("Production", new()
        {
            ["Koan:Web:Auth:Dev:Enabled"] = "true",
            ["Koan:AllowMagicInProduction"] = "true",
        });
        using var client = app.NewClient();

        (await client.GetAsync("/auth/dev", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync("/auth/dev/login", new { subject = "admin", roles = new[] { "admin" } }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsync("/auth/dev/logout", content: null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Test")]
    public async Task Non_development_environments_return_404_by_default(string environment)
    {
        await using var app = await App.Start(environment, []);
        using var client = app.NewClient();

        (await client.GetAsync("/auth/dev", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync("/auth/dev/login", new { subject = "alice" }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Test")]
    [InlineData("UAT")]
    public async Task No_configuration_unlocks_dev_persona_login_outside_development(string environment)
    {
        await using var app = await App.Start(environment, new()
        {
            ["Koan:Web:Auth:Dev:Enabled"] = "true",
            ["Koan:AllowMagicInProduction"] = "true",
        });
        using var client = app.NewClient();

        (await client.GetAsync("/auth/dev", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync("/auth/dev/login", new { subject = "admin", roles = new[] { "admin" } }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync("/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Development_dev_identity_query_yields_a_principal()
    {
        var probe = new PrincipalProbe();
        await using var app = await App.Start("Development", [], s => s.AddSingleton<IWebContextContributor>(probe));
        using var client = app.NewClient();

        (await client.GetAsync("/.well-known/auth/providers?_as=alice&_roles=admin", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        probe.Seen.Should().ContainSingle().Which.Should().Be("alice:admin");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Test")]
    public async Task Dev_identity_query_yields_no_principal_outside_development(string environment)
    {
        var probe = new PrincipalProbe();
        await using var app = await App.Start(environment, new() { ["Koan:AllowMagicInProduction"] = "true" },
            s => s.AddSingleton<IWebContextContributor>(probe));
        using var client = app.NewClient();

        using var response = await client.GetAsync("/.well-known/auth/providers?_as=alice&_roles=admin", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        probe.Seen.Should().ContainSingle().Which.Should().Be("anonymous");
    }

    /// <summary>Runs after the dev identity contributor and records who the request is by then.</summary>
    private sealed class PrincipalProbe : IWebContextContributor
    {
        public int Order => 1;
        public ConcurrentQueue<string> Seen { get; } = new();

        public ValueTask Contribute(WebContext context)
        {
            var user = context.HttpContext.User;
            Seen.Enqueue(user.Identity?.IsAuthenticated == true
                ? $"{user.Identity.Name}:{string.Join(',', user.FindAll(ClaimTypes.Role).Select(c => c.Value))}"
                : "anonymous");
            return ValueTask.CompletedTask;
        }
    }

    internal sealed class App(IHost host, string listen) : IAsyncDisposable
    {
        public static async Task<App> Start(string environment, Dictionary<string, string?> settings,
            Action<IServiceCollection>? configure = null)
        {

            var config = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = "localhost:0",
                ["Koan:BackgroundServices:Enabled"] = "false",
                ["Logging:LogLevel:Default"] = "Warning",
            };
            foreach (var (key, value) in settings) config[key] = value;

            var host = Host.CreateDefaultBuilder()
                .ConfigureAppConfiguration(b => b.AddInMemoryCollection(config))
                .ConfigureWebHostDefaults(web =>
                {
                    web.UseUrls(Loopback.AnyPort);
                    web.UseEnvironment(environment);
                    web.ConfigureServices(s =>
                    {
                        s.AddDataProtection().UseEphemeralDataProtectionProvider();
                        s.AddKoan();
                        s.AddKoanWeb();
                        configure?.Invoke(s);
                    });
                    web.Configure(_ => { });
                })
                .Build();

            try { await host.StartAsync(Ct); }
            catch { host.Dispose(); throw; }
            return new App(host, Loopback.Address(host));
        }

        public IServiceProvider Services => host.Services;

        public HttpClient NewClient()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = true,
                CookieContainer = new CookieContainer()
            };
            return new HttpClient(handler) { BaseAddress = new Uri(listen) };
        }

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            host.Dispose();
        }
    }
}
