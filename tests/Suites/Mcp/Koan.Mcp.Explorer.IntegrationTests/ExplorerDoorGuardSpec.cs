using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Web.Endpoints;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Mcp.Explorer.IntegrationTests;

/// <summary>The same host with the Explorer switched off.</summary>
public sealed class DisabledExplorerFixture : ExplorerFixture
{
    protected override Dictionary<string, string?> Configuration()
    {
        var configuration = base.Configuration();
        configuration["Koan:Mcp:Explorer:Enabled"] = "false";
        return configuration;
    }
}

/// <summary>Try-it holds the transport's Host/Origin guard, and the console honours Explorer enablement.</summary>
public sealed class ExplorerTryItOriginSpec : IClassFixture<ExplorerFixture>, IDisposable
{
    private readonly ExplorerFixture _fx;
    private readonly HttpClient _client;

    public ExplorerTryItOriginSpec(ExplorerFixture fx)
    {
        _fx = fx;
        _client = fx.NewClient();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task Try_it_refuses_a_foreign_origin()
    {
        var res = await Post(origin: "http://rebound.example");

        res.StatusCode.Should().Be(HttpStatusCode.Forbidden, await res.Content.ReadAsStringAsync(Ct));
        JsonNode.Parse(await res.Content.ReadAsStringAsync(Ct))!["error"]!.GetValue<string>().Should().Be("origin_not_allowed");
    }

    [Fact]
    public async Task Try_it_accepts_the_applications_own_origin()
    {
        var res = await Post(origin: _fx.BaseUrl);

        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync(Ct));
    }

    private Task<HttpResponseMessage> Post(string origin)
    {
        var registry = _fx.Services.GetRequiredService<McpEntityRegistry>();
        var name = registry.Registrations.First(r => r.DisplayName == "trinket").Tools
            .First(t => t.Operation == EntityEndpointOperationKind.Collection).Name;
        var req = new HttpRequestMessage(HttpMethod.Post, "/mcp/explorer/call")
        {
            Content = new StringContent(new JsonObject { ["name"] = name, ["arguments"] = new JsonObject() }.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation(TestAuthHandler.HeaderName, "role=user");
        req.Headers.TryAddWithoutValidation("Origin", origin);
        return _client.SendAsync(req, Ct);
    }
}

public sealed class DisabledExplorerConsoleSpec : IClassFixture<DisabledExplorerFixture>, IDisposable
{
    private readonly HttpClient _client;

    public DisabledExplorerConsoleSpec(DisabledExplorerFixture fx) => _client = fx.NewClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task The_console_html_answers_404_when_the_explorer_is_disabled()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/mcp");
        req.Headers.TryAddWithoutValidation("Accept", "text/html");

        var res = await _client.SendAsync(req, Ct);

        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
