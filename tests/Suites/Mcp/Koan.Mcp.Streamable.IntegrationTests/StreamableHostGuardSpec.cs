using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static Koan.Mcp.Streamable.IntegrationTests.StreamableTestHelpers;

namespace Koan.Mcp.Streamable.IntegrationTests;

/// <summary>
/// AI-0042 — the transport's DNS-rebinding guard and body cap. A rebound name arrives as both <c>Host</c> and <c>Origin</c>, so the
/// request never vouches for itself: the Host must be the application's own name or a loopback one. The body is read once under
/// <c>Koan:Mcp:MaxRequestBodyBytes</c>.
/// </summary>
public sealed class StreamableHostGuardSpec : IClassFixture<StreamableNamedHostFixture>
{
    private const string Route = "/mcp";
    private readonly StreamableNamedHostFixture _fx;

    public StreamableHostGuardSpec(StreamableNamedHostFixture fx) => _fx = fx;

    private static CancellationToken Quick => new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token;

    private async Task<HttpStatusCode> Send(string? host, string? origin, string? body = null)
    {
        using var client = _fx.NewClient();
        using var req = PostRequest(Route, body ?? Rpc("tools/list", id: 1));
        if (host is not null) req.Headers.Host = host;
        if (origin is not null) req.Headers.TryAddWithoutValidation("Origin", origin);
        using var res = await client.SendAsync(req, Quick);
        return res.StatusCode;
    }

    [Fact]
    public async Task A_host_the_application_does_not_carry_is_refused_though_it_sends_no_origin()
        => (await Send("rebound.example", null)).Should().Be(HttpStatusCode.Forbidden);

    [Fact]
    public async Task A_rebound_name_sent_as_both_host_and_origin_is_refused()
        => (await Send("rebound.example", "http://rebound.example")).Should().Be(HttpStatusCode.Forbidden);

    [Fact]
    public async Task The_applications_own_host_and_a_loopback_one_are_answered()
    {
        (await Send(StreamableNamedHostFixture.ApplicationHost, null)).Should().Be(HttpStatusCode.OK);
        (await Send(null, null)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_host_of_an_allowed_origin_is_answered_for_a_caller_with_no_origin_and_for_that_origin()
    {
        (await Send(StreamableNamedHostFixture.AllowedOriginHost, null)).Should().Be(HttpStatusCode.OK);
        (await Send(StreamableNamedHostFixture.AllowedOriginHost, StreamableNamedHostFixture.AllowedOrigin)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_body_over_the_cap_is_refused_before_it_is_parsed()
    {
        var padding = new string('a', 2 * 1024 * 1024);
        var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"pad\":\"" + padding + "\"}";
        (await Send(null, null, body)).Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }
}
