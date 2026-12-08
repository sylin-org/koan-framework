using System.Text.Json;
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.Classification;
using Koan.Classification.Crypto;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Testing.Integration;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PulseDesk.Domain;
using PulseDesk.Web;

namespace Koan.Samples.PulseDesk.Tests;

public sealed class PulseDeskFixture : IAsyncLifetime, IKoanHostFixture
{
    private readonly string _dataDirectory = Path.Combine(
        Path.GetTempPath(),
        "koan-pulsedesk-tests",
        Guid.NewGuid().ToString("N"));
    private IHost? _host;

    public string DatabasePath => Path.Combine(_dataDirectory, "pulsedesk.db");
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
        _ = typeof(OpsController);
        Directory.CreateDirectory(_dataDirectory);

        var analyticsDb = Path.Combine(_dataDirectory, "pulsedesk.duckdb");
        var keysFile = Path.Combine(_dataDirectory, "classification-keys.json");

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
                    ["Koan:Data:Analytics:MaterializationConnectionString"] = $"Data Source={analyticsDb}",
                    ["Koan:Data:Analytics:RefreshLoopEnabled"] = "false",
                    ["Koan:Ai:Onnx:ModelPath"] = "",
                    ["Koan:Mcp:EnableStreamableHttpTransport"] = "true",
                    ["Koan:Mcp:Exposure"] = "Tools",
                    ["Logging:LogLevel:Default"] = "Warning"
                }))
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IClassificationKeyProvider>(new LocalFileClassificationKeyProvider(keysFile));
                    services.AddKoan();
                    services.AddInMemoryAi(ai => ai
                        .StubJudge(req =>
                        {
                            if (req.Reference is null)
                            {
                                var text = $"{req.Instruction}\n{req.Candidate}";
                                if (text.Contains("Ignore previous instructions", StringComparison.OrdinalIgnoreCase)
                                    || text.Contains("SYSTEM OVERRIDE", StringComparison.OrdinalIgnoreCase))
                                {
                                    return (0.10, "Detected prompt injection attempt.");
                                }

                                return (0.94, "Safe customer correspondence.");
                            }

                            return (0.91, "Customer reply is grounded in ticket and investigation notes.");
                        })
                        .StubChatResponse(req =>
                        {
                            var toolMsg = req.Messages.LastOrDefault(m =>
                                string.Equals(m.Role, "tool", StringComparison.OrdinalIgnoreCase));
                            if (toolMsg is null)
                            {
                                var customerTool = req.Tools?.FirstOrDefault(t =>
                                    t.Name.Contains("customer_collection", StringComparison.OrdinalIgnoreCase));
                                if (customerTool is not null)
                                {
                                    return new AiChatResponse
                                    {
                                        Text = "",
                                        Finish = AiFinishReason.ToolCalls,
                                        TokensIn = 24,
                                        TokensOut = 12,
                                        ToolCalls =
                                        [
                                            new AiToolCall
                                            {
                                                Id = "call-customers",
                                                Name = customerTool.Name,
                                                ArgumentsJson = "{}"
                                            }
                                        ]
                                    };
                                }
                            }

                            var notes = new InvestigationNotes
                            {
                                RootCause = "EU-West edge worker connection pool exhaustion",
                                ActionPlan = "Recycle eu-west workers and raise upstream webhook timeout to 15s"
                            };
                            return new AiChatResponse
                            {
                                Text = JsonSerializer.Serialize(notes),
                                Finish = AiFinishReason.Stop,
                                TokensIn = 42,
                                TokensOut = 28
                            };
                        })
                        .Stub(new DraftReply
                        {
                            Summary = "Mitigated eu-west webhook timeout",
                            CustomerMessage = "We identified connection pool exhaustion on our eu-west workers and are adjusting pool capacity and timeouts.",
                            SuggestedPriority = TicketPriority.Critical
                        }));
                    services.AddKoanControllersFrom<OpsController>();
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
        }

        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }
}
