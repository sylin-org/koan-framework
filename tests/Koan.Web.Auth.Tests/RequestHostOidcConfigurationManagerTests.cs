using AwesomeAssertions;
using Koan.Web.Auth.Hosting;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Web.Auth.Tests;

public sealed class RequestHostOidcConfigurationManagerTests
{
    [Theory]
    [InlineData("http", "localhost:80", "http://localhost/.testoauth")]
    [InlineData("https", "app.example.test:443", "https://app.example.test/.testoauth")]
    [InlineData("https", "app.example.test:8443", "https://app.example.test:8443/.testoauth")]
    [InlineData("http", "[::1]:80", "http://[::1]/.testoauth")]
    public async Task Local_issuer_preserves_nondefault_ports_and_normalizes_default_ports(
        string scheme, string host, string expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = scheme;
        context.Request.Host = new HostString(host);
        using var client = new HttpClient(new DiscoveryHandler());
        var manager = new RequestHostOidcConfigurationManager("/.testoauth",
            new HttpContextAccessor { HttpContext = context },
            new OpenIdConnectOptions { Backchannel = client, RequireHttpsMetadata = false },
            BaseUrl());

        var configuration = await manager.GetConfigurationAsync(TestContext.Current.CancellationToken);
        configuration.Issuer.Should().Be(expected);
        configuration.TokenEndpoint.Should().Be("http://localhost:8080/.testoauth/token");
    }

    [Fact]
    public async Task Discovery_is_fetched_once_per_path_base_until_it_expires_or_a_refresh_is_asked()
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        var discovery = new DiscoveryHandler();
        using var client = new HttpClient(discovery);
        var time = new FakeTimeProvider();
        var manager = new RequestHostOidcConfigurationManager("/.testoauth",
            new HttpContextAccessor { HttpContext = context },
            new OpenIdConnectOptions { Backchannel = client, RequireHttpsMetadata = false },
            BaseUrl(), time);
        var ct = TestContext.Current.CancellationToken;

        await manager.GetConfigurationAsync(ct);
        await manager.GetConfigurationAsync(ct);
        discovery.Fetches.Should().Be(1);
        discovery.Seen.Should().Be("http://koan-selfhosted.invalid/.testoauth/.well-known/openid-configuration",
            "the back-channel, not the manager, sends it to the bound address under the request's path base");

        time.Advance(RequestHostOidcConfigurationManager.DocumentLifetime);
        await manager.GetConfigurationAsync(ct);
        discovery.Fetches.Should().Be(2);

        manager.RequestRefresh();
        await manager.GetConfigurationAsync(ct);
        discovery.Fetches.Should().Be(3);
    }

    private static KoanWebBaseUrl BaseUrl() => new(null, new HostingEnvironment { EnvironmentName = "Development" });

    private sealed class DiscoveryHandler : HttpMessageHandler
    {
        public int Fetches;
        public string? Seen;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Fetches);
            Seen = request.RequestUri!.AbsoluteUri;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"issuer":"http://localhost:8080/.testoauth",
                     "authorization_endpoint":"http://localhost:8080/.testoauth/authorize",
                     "token_endpoint":"http://localhost:8080/.testoauth/token"}
                    """, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
