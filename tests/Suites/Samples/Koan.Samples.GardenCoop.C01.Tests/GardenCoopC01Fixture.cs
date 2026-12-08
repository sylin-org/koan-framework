using GardenCoop.Controllers;
using GardenCoop.Initialization;
using Koan.Core;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Koan.Testing.Integration;

namespace Koan.Samples.GardenCoop.C01.Tests;

public sealed class GardenCoopC01Fixture : IAsyncLifetime, IKoanHostFixture
{
    private IHost? _host;

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host not started.");
    IServiceProvider? IKoanHostFixture.Services => _host?.Services;

    public HttpClient CreateClient()
    {
        var client = _host!.GetTestClient();
        client.BaseAddress = new Uri("http://localhost");
        return client;
    }

    public async ValueTask InitializeAsync()
    {
        _ = typeof(GardenCoopModule);

        _host = await Host.CreateDefaultBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .UseEnvironment("Development")
                .UseContentRoot(AppContext.BaseDirectory)
                .ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Koan:Environment"] = "Development",
                    ["Koan:Data:Sqlite:ConnectionString"] = "Data Source=:memory:",
                    ["Koan:BackgroundServices:Enabled"] = "false",
                    ["Koan:Web:ExposeObservabilitySnapshot"] = "true",
                    ["Logging:LogLevel:Default"] = "Warning",
                }))
                .ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddKoanControllersFrom<PlotsController>();
                })
                .Configure(_ => { }))
            .StartAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is null) return;
        await _host.StopAsync();
        _host.Dispose();
    }
}
