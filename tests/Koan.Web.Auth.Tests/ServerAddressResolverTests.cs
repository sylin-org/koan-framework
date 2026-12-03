using AwesomeAssertions;
using Koan.Web.Auth.Hosting;
using Xunit;

namespace Koan.Web.Auth.Tests;

/// <summary>
/// WEB-0071 regression. The OIDC back-channel could not resolve a relative authority (the dev Test IdP's
/// <c>/.testoauth</c> base) under the most common container bind <c>ASPNETCORE_URLS=http://+:8080</c>, because
/// <see cref="System.Uri"/> cannot parse the wildcard form — leaving the authority relative and the discovery fetch
/// throwing "request URI must be absolute". <see cref="ServerAddressResolver"/> must understand the wildcard /
/// any-address bind forms and produce an absolute in-network URL.
/// </summary>
public sealed class ServerAddressResolverTests
{
    [Theory]
    [InlineData("http://+:8080", "http://localhost:8080")]       // the failing Docker form
    [InlineData("http://*:8080", "http://localhost:8080")]
    [InlineData("http://0.0.0.0:8080", "http://localhost:8080")]
    [InlineData("http://[::]:8080", "http://localhost:8080")]
    [InlineData("https://+:8443", "https://localhost:8443")]
    [InlineData("http://127.0.0.1:5000", "http://127.0.0.1:5000")] // concrete host already worked
    [InlineData("http://localhost:5000", "http://localhost:5000")]
    [InlineData("http://+:8080;https://+:8443", "http://localhost:8080")] // first http(s) entry wins
    public void A_bind_resolves_to_its_in_network_base(string urls, string expected)
        => ServerAddressResolver.ResolveBase(urls, null, null).Should().Be(expected);

    [Theory]
    [InlineData(null, "8080", "http://localhost:8080")]  // chiseled images set *_PORTS, not ASPNETCORE_URLS
    [InlineData("8443", null, "https://localhost:8443")] // https port preferred when both present
    public void Falls_back_to_ASPNETCORE_PORTS_when_no_urls(string? httpsPorts, string? httpPorts, string expected)
        => ServerAddressResolver.ResolveBase(null, httpsPorts, httpPorts).Should().Be(expected);

    [Fact]
    public void No_bind_has_no_base()
        => ServerAddressResolver.ResolveBase(null, null, null).Should().BeNull();
}
