using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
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
    public async Task Production_always_returns_404_even_when_dev_enabled_is_true()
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

    internal sealed class App(IHost host, string listen) : IAsyncDisposable
    {
        public static async Task<App> Start(string environment, Dictionary<string, string?> settings,
            Action<IServiceCollection>? configure = null)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var listen = $"http://127.0.0.1:{port}";

            var config = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = "localhost:0",
                ["Logging:LogLevel:Default"] = "Warning",
            };
            foreach (var (key, value) in settings) config[key] = value;

            var host = Host.CreateDefaultBuilder()
                .ConfigureAppConfiguration(b => b.AddInMemoryCollection(config))
                .ConfigureWebHostDefaults(web =>
                {
                    web.UseUrls(listen);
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
            return new App(host, listen);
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
