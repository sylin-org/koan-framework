using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Mcp.Explorer;
using Koan.Mcp.Options;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using Koan.Testing.Integration;

namespace Koan.Mcp.Streamable.IntegrationTests;

/// <summary>
/// AI-0037 D-C atomicity (review finding 6) — boots the Streamable HTTP transport AND the WEB-0072 Explorer
/// console TOGETHER (the configuration no existing fixture exercised, and the one that would have thrown
/// <c>AmbiguousMatchException</c> if both still mapped <c>GET /mcp</c>). Proves the seam: exactly one
/// <c>GET /mcp</c> resolves, routing a browser to the console and an MCP client to the stream.
/// </summary>
public sealed class StreamableWithExplorerFixture : IAsyncLifetime, IKoanHostFixture
{
    private IHost? _host;

    IServiceProvider? IKoanHostFixture.Services => _host?.Services;

    public int Port { get; private set; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public async ValueTask InitializeAsync()
    {
        _host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(b => b.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:BackgroundServices:Enabled"] = "false",
                ["ConnectionStrings:Redis"] = "localhost:0",
            }))
            .ConfigureWebHostDefaults(web =>
            {
                web.UseUrls("http://127.0.0.1:0");
                web.UseEnvironment("Development");
                web.ConfigureServices(s =>
                {
                    s.AddKoan();
                    s.AddKoanWeb();
                    // Streamable HTTP is an explicit host edge.
                    s.Configure<McpServerOptions>(o =>
                    {
                        o.EnableStreamableHttpTransport = true;
                        o.RequireAuthentication = false;
                    });
                    s.Configure<McpExplorerOptions>(o => o.Enabled = true); // the console, co-enabled
                });
                web.Configure(_ => { });
            })
            .Build();

        await _host.StartAsync();
        // Port 0: the operating system picks a free port at bind time, so concurrent hosts never collide.
        Port = new Uri(_host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
    }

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
