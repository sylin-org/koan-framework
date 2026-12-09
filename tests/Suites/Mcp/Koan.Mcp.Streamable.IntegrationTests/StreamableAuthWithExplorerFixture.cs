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
/// AI-0037 D-C / review finding 2 — Streamable + Explorer with <c>RequireAuthentication = true</c>. Proves the
/// console (the WEB-0072 anonymous-discoverable human face) is NOT bearer-gated even when auth is required, while
/// the SSE-stream branch of the same route IS — the reason the bare GET is mapped outside the auth group with
/// inline per-branch auth.
/// </summary>
public sealed class StreamableAuthWithExplorerFixture : IAsyncLifetime, IKoanHostFixture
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
                    s.Configure<McpServerOptions>(o =>
                    {
                        o.EnableStreamableHttpTransport = true;
                        o.RequireAuthentication = true; // the deployment posture the review flagged
                    });
                    s.Configure<McpExplorerOptions>(o => o.Enabled = true);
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
