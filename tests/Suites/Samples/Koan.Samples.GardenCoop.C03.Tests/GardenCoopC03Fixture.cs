using System.Net;
using System.Net.Http.Json;
using GardenCoop.Controllers;
using GardenCoop.Initialization;
using Koan.Classification;
using Koan.Classification.Crypto;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Samples.GardenCoop.C03.Tests;

public sealed class GardenCoopC03Fixture : IAsyncLifetime
{
    private readonly string _dataDirectory = Path.Combine(
        Path.GetTempPath(),
        "koan-gardencoop-c03-tests",
        Guid.NewGuid().ToString("N"));
    private IHost? _host;

    public string DatabasePath => Path.Combine(_dataDirectory, "gardencoop-c03.db");
    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host not started.");

    public HttpClient CreateClient()
    {
        var handler = new CookieTrackingHandler(_host!.GetTestServer().CreateHandler());
        return new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost")
        };
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(string subject, string tenantId, string[]? roles = null, CancellationToken ct = default)
    {
        var client = CreateClient();
        var login = await client.PostAsJsonAsync("/auth/dev/login", new
        {
            subject,
            name = subject,
            roles = roles ?? [],
            tenantId
        }, ct);
        login.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Add("X-Koan-Tenant", tenantId);
        return client;
    }

    public async ValueTask InitializeAsync()
    {
        _ = typeof(GardenCoopModule);
        Directory.CreateDirectory(_dataDirectory);
        AppHost.Current = null;

        var keyringPath = Path.Combine(_dataDirectory, "classification.json");

        _host = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .UseEnvironment("Development")
                .UseContentRoot(AppContext.BaseDirectory)
                .ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Koan:Environment"] = "Development",
                    ["Koan:BackgroundServices:Enabled"] = "false",
                    ["Koan:Data:Sqlite:ConnectionString"] = $"Data Source={DatabasePath}",
                    ["Koan:Ai:Onnx:ModelPath"] = "models/model_quantized.onnx",
                    ["Koan:Ai:Onnx:ModelName"] = "all-MiniLM-L6-v2",
                    ["Koan:Mcp:EnableStreamableHttpTransport"] = "true",
                    ["Koan:Tenancy:Resolution:ClaimType"] = "tenant_id",
                    ["Logging:LogLevel:Default"] = "Warning"
                }))
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IClassificationKeyProvider>(new LocalFileClassificationKeyProvider(keyringPath));
                    services.AddKoan();
                    services.AddKoanControllersFrom<ProduceController>();
                })
                .Configure(_ => { }))
            .Build();
        try
        {
            await _host.StartAsync(TestContext.Current.CancellationToken);
        }
        catch
        {
            _host.Dispose();
            _host = null;
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
            AppHost.Current = null;
        }

        if (Directory.Exists(_dataDirectory))
            Directory.Delete(_dataDirectory, recursive: true);
    }

    private sealed class CookieTrackingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly CookieContainer _cookies = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var header = _cookies.GetCookieHeader(request.RequestUri!);
            if (!string.IsNullOrEmpty(header))
            {
                request.Headers.TryAddWithoutValidation("Cookie", header);
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var cookie in setCookies)
                {
                    _cookies.SetCookies(request.RequestUri!, cookie);
                }
            }

            return response;
        }
    }
}
