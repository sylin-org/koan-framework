using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Koan.Core;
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
/// AI-0042 — the streamable host of <see cref="StreamableHttpFixture"/> once the application has named itself
/// (<c>Koan:Web:ApplicationUrl</c>): the one Host a request may carry besides a loopback name is that application's.
/// AI-0037 — boots a REAL Kestrel host (Development, loopback) with the full Koan composition through
/// <c>AddKoan()</c> and the MCP Streamable HTTP transport enabled. Authentication is OFF (Development, anonymous) so
/// the suite isolates the transport mechanics — session lifecycle, content negotiation, streaming, resumption —
/// from the OAuth ingress (which the SEC-0006 ramp already proves e2e). Real Kestrel (not TestServer) is required
/// because the GET stream is a long-lived chunked SSE response.
/// </summary>
public sealed class StreamableNamedHostFixture : IAsyncLifetime, IKoanHostFixture
{
    public const string ApplicationUrl = "https://app.example.test";
    public const string ApplicationHost = "app.example.test";
    public const string AllowedOrigin = "https://partner.example.test";
    public const string AllowedOriginHost = "partner.example.test";

    private IHost? _host;

    IServiceProvider? IKoanHostFixture.Services => _host?.Services;

    public int Port { get; private set; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host not started");

    public async ValueTask InitializeAsync()
    {
        _host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(b => b.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:BackgroundServices:Enabled"] = "false",
                ["ConnectionStrings:Redis"] = "localhost:0", // offline-only, mirrors the bootstrap specs
                ["Koan:Web:ApplicationUrl"] = ApplicationUrl,
                ["Koan:Mcp:AllowedOrigins:0"] = AllowedOrigin,
            }))
            .ConfigureWebHostDefaults(web =>
            {
                web.UseUrls("http://127.0.0.1:0");
                web.UseEnvironment("Development");
                web.ConfigureServices(s =>
                {
                    s.AddKoan();
                    s.AddKoanWeb();
                    s.Configure<McpServerOptions>(o =>
                    {
                        o.EnableStreamableHttpTransport = true;
                        o.RequireAuthentication = false; // anonymous: this suite is about the transport, not auth
                    });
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
