using Koan.AI.Catalog;
using Koan.AI.Contracts.Adapters;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.AI.Web.Tests.Support;

/// <summary>
/// A real <c>AddKoan()</c> web host on <c>TestServer</c>, the same shape <c>AiWebProjectionSpec</c> and
/// <c>AiSourcesWebSpec</c> boot, with stub adapters as the host's AI providers so compose gives each a node and elects
/// them, and the projection's own routing, binding, filters, and serialization are what the specs observe. Each stub
/// states its own route and default models, as a connector's profile does.
/// </summary>
internal sealed class AiWebTestHost : IAsyncDisposable
{
    public const string Test = "Test";
    public const string Development = "Development";
    public const string Production = "Production";

    /// <summary>A spec host holds its periodic workers, as Koan's test hosts do.</summary>
    public static readonly IReadOnlyDictionary<string, string?> HeldWorkers = new Dictionary<string, string?>
    {
        ["Koan:BackgroundServices:Enabled"] = "false"
    };

    private static readonly IReadOnlyDictionary<string, string?> Baseline = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["Koan:BackgroundServices:Enabled"] = "false",
        // No network discovery and no SSE heartbeat comments: the wire carries only what the specs assert.
        ["Koan:Ai:AutoDiscoveryEnabled"] = "false",
        ["Koan:Web:Sse:Heartbeat"] = "00:00:00"
    };

    private AiWebTestHost(IHost app) => App = app;

    public IHost App { get; }

    public IServiceProvider Services => App.Services;

    public static Task<AiWebTestHost> Start(string environment, params IAiProvider[] adapters)
        => Start(environment, adapters, configureServices: null, settings: null);

    public static async Task<AiWebTestHost> Start(
        string environment,
        IReadOnlyList<IAiProvider> adapters,
        Action<IServiceCollection>? configureServices,
        IReadOnlyDictionary<string, string?>? settings)
    {
        var merged = new Dictionary<string, string?>(Baseline, StringComparer.OrdinalIgnoreCase);

        if (settings is not null)
        {
            foreach (var pair in settings)
            {
                merged[pair.Key] = pair.Value;
            }
        }

        var app = await Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(merged))
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment(environment);
                web.ConfigureServices(services =>
                {
                    configureServices?.Invoke(services);
                    services.AddKoan();
                    foreach (var adapter in adapters)
                    {
                        services.AddSingleton(adapter);
                    }
                });
                web.Configure(_ => { });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        // The graph runs its nodes in the background once the host starts; the specs read them settled.
        foreach (var slot in AiSourceSlot.All(app.Services.GetRequiredService<AdapterGraph>()))
        {
            try
            {
                await slot.Node.Ready(TestContext.Current.CancellationToken);
            }
            catch (Exception) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                // A source that cannot serve keeps its node's status; specs read it.
            }
        }

        return new AiWebTestHost(app);
    }

    public HttpClient CreateClient() => App.GetTestClient();

    /// <summary>Pushes the ambient AppHost scope. Call synchronously in the spec body: an AsyncLocal set inside an awaited
    /// helper does not flow back to the caller.</summary>
    public IDisposable Enter() => AppHost.PushScope(Services);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await App.StopAsync(CancellationToken.None);
        }
        finally
        {
            App.Dispose();
        }
    }
}
