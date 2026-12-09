using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Mcp.Hosting;
using Koan.Testing.Integration;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Mcp.Explorer.IntegrationTests;

/// <summary>
/// WEB-0072 — boots a REAL Kestrel host (Development, loopback) through <c>AddKoan()</c> reflective discovery
/// (ARCH-0079): the Koan.Mcp.Explorer leaf auto-registers, its endpoint contributor mounts the console via the
/// WEB-0069 single-<c>UseEndpoints</c> pipeline (empty <c>web.Configure</c>), and three test entities exercise the
/// Verb / Door / Wall states. The HTTP/SSE transport is intentionally OFF — proving the console works standalone
/// off the in-process executor.
/// </summary>
public class ExplorerFixture : IAsyncLifetime, IKoanHostFixture
{
    private IHost? _host;

    public const string TestInstructions = "Use the trinket tools to manage trinkets.";

    public int Port { get; private set; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host not started");
    IServiceProvider? IKoanHostFixture.Services => _host?.Services;

    public async ValueTask InitializeAsync()
    {
        _host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(b => b.AddInMemoryCollection(Configuration()))
            .ConfigureWebHostDefaults(web =>
            {
                web.UseUrls("http://127.0.0.1:0"); // Kestrel picks the port; it is read back after start
                web.UseEnvironment("Development");
                web.ConfigureServices(s =>
                {
                    _ = typeof(McpExplorerOptions); // force the leaf assembly to load for reflective discovery

                    s.AddKoan();
                    s.AddKoanWeb();
                    s.AddKoanControllersFrom<ExplorerFixture>();

                    // The default authenticate scheme: an X-Test-Auth header becomes the request principal.
                    s.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

                    // StdioTransport reads stdin (dead in the test host) — drop it (mirrors the MCP fixtures).
                    var stdio = s.FirstOrDefault(d =>
                        d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(StdioTransport));
                    if (stdio is not null) s.Remove(stdio);
                });
                web.Configure(_ => { });
            })
            .Build();

        await _host.StartAsync();
        Port = new Uri(_host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
    }

    /// <summary>The host configuration; a variant fixture adds keys.</summary>
    protected virtual Dictionary<string, string?> Configuration() => new()
    {
        ["Koan:Mcp:Explorer:Enabled"] = "true",
        ["Koan:Mcp:Instructions"] = TestInstructions,
    };

    public HttpClient NewClient() => new() { BaseAddress = new Uri(BaseUrl) };

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }
}

/// <summary>SEC-0014: the same host under <c>Koan:Mcp:Exposure = None</c>.</summary>
public sealed class NoneExposureExplorerFixture : ExplorerFixture
{
    protected override Dictionary<string, string?> Configuration()
    {
        var configuration = base.Configuration();
        configuration["Koan:Mcp:Exposure"] = "None";
        return configuration;
    }
}
