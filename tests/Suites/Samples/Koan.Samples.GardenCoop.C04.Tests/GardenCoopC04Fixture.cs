using System.Net;
using System.Net.Http.Json;
using GardenCoop.Controllers;
using GardenCoop.Initialization;
using GardenCoop.Models;
using Koan.AI;
using Koan.AI.Contracts.Models;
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

namespace Koan.Samples.GardenCoop.C04.Tests;

public sealed class GardenCoopC04Fixture : IAsyncLifetime
{
    private static readonly byte[] SamplePngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    private readonly string _dataDirectory = Path.Combine(
        Path.GetTempPath(),
        "koan-gardencoop-c04-tests",
        Guid.NewGuid().ToString("N"));
    private IHost? _host;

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

        var database = Path.Combine(_dataDirectory, "gardencoop-c04.db");
        var keyringPath = Path.Combine(_dataDirectory, "classification.json");
        var storageRoot = Path.Combine(_dataDirectory, "storage");
        var analyticsDb = Path.Combine(_dataDirectory, "analytics.duckdb");

        _host = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .UseEnvironment("Development")
                .UseContentRoot(AppContext.BaseDirectory)
                .ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Koan:Environment"] = "Development",
                    ["Koan:BackgroundServices:Enabled"] = "false",
                    ["Koan:Data:Sqlite:ConnectionString"] = $"Data Source={database}",
                    ["Koan:Data:Analytics:MaterializationConnectionString"] = $"Data Source={analyticsDb}",
                    ["Koan:Data:Analytics:RefreshLoopEnabled"] = "false",
                    ["Koan:Storage:Providers:Local:BasePath"] = storageRoot,
                    ["Koan:Storage:DefaultProfile"] = "default",
                    ["Koan:Storage:Profiles:default:Provider"] = "local",
                    ["Koan:Storage:Profiles:default:Container"] = "posters",
                    ["Koan:Ai:Onnx:ModelPath"] = "models/model_quantized.onnx",
                    ["Koan:Ai:Onnx:ModelName"] = "all-MiniLM-L6-v2",
                    ["Koan:Mcp:EnableStreamableHttpTransport"] = "true",
                    ["Koan:Mcp:Exposure"] = "Tools",
                    ["Koan:Tenancy:Resolution:ClaimType"] = "tenant_id",
                    ["Logging:LogLevel:Default"] = "Warning"
                }))
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IClassificationKeyProvider>(new LocalFileClassificationKeyProvider(keyringPath));
                    services.AddInMemoryAi(ai => ai
                        .Stub(new MarketListing(
                            Headline: "Sun-Warmed Heirloom Tomatoes",
                            Story: "Ripe red beefsteak tomatoes, vine-grown and sun-warmed at Riverside Co-op.",
                            SuggestedPriceUsd: 4.50m,
                            PairingIdeas: ["Genovese Basil", "Fresh Mozzarella"]))
                        .StubJudge(0.94, "Listing story is grounded in the harvest description.")
                        .StubImage(SamplePngBytes)
                        .StubChatResponse(req =>
                        {
                            var hasToolReply = req.Messages.Any(m => string.Equals(m.Role, "tool", StringComparison.OrdinalIgnoreCase));
                            if (!hasToolReply && req.Tools is { Count: > 0 })
                            {
                                var targetTool = req.Tools.FirstOrDefault(t => t.Name == "produce_collection")?.Name
                                    ?? req.Tools[0].Name;
                                return new AiChatResponse
                                {
                                    Text = "",
                                    FinishReason = "tool_calls",
                                    TokensIn = 20,
                                    TokensOut = 10,
                                    Model = "inmemory-chat",
                                    ToolCalls =
                                    [
                                        new AiToolCall
                                        {
                                            Id = "steward-call-1",
                                            Name = targetTool,
                                            ArgumentsJson = "{}"
                                        }
                                    ]
                                };
                            }

                            return new AiChatResponse
                            {
                                Text = "Market Day brief: Heirloom Tomatoes are ready for harvest and Bed 3 needs watering.",
                                FinishReason = "stop",
                                TokensIn = 32,
                                TokensOut = 22,
                                Model = "inmemory-chat"
                            };
                        }));
                    services.AddKoan();
                    services.AddKoanControllersFrom<MarketDayController>();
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
