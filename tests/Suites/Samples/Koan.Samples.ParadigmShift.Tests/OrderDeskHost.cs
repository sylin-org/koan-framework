using System.Security.Claims;
using System.Text.Encodings.Web;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Core;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ParadigmShift.Legacy;
using ParadigmShift.Web;

namespace Koan.Samples.ParadigmShift.Tests;

/// <summary>
/// The ParadigmShift application body on a test server, over temporary SQLite files: the legacy database the
/// simulated old system installs at boot, an empty "Next" target, and the durable route pointer.
/// </summary>
public sealed class OrderDeskHost : IAsyncDisposable
{
    public const string StudioUserHeader = "X-Showcase-User";

    private readonly string _root;
    private IHost? _host;

    private OrderDeskHost(string root)
    {
        _root = root;
        LegacyPath = Path.Combine(root, "legacy-orders.db");
        NextPath = Path.Combine(root, "orders-next.db");
    }

    public string LegacyPath { get; }

    public string NextPath { get; }

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host not started.");

    public static async Task<OrderDeskHost> Start(CancellationToken ct)
    {
        var root = Path.Combine(Path.GetTempPath(), "koan-paradigm-shift-tests", Guid.CreateVersion7().ToString("n"));
        Directory.CreateDirectory(root);
        var desk = new OrderDeskHost(root);

        // Cold start, as start.bat runs it on an empty .koan folder: nothing exists yet. The sample's OrderDeskModule
        // installs the other system's table before Data makes tables ready at boot, so Order binds it on first sight.
        _ = typeof(OrdersController);
        _ = typeof(OrderDeskModule);
        AppHost.Current = null;
        try
        {
            desk._host = Host.CreateDefaultBuilder()
                .ConfigureLogging(logging => logging.ClearProviders())
                .ConfigureWebHost(web => web
                    .UseTestServer()
                    .UseEnvironment("Development")
                    .UseContentRoot(AppContext.BaseDirectory)
                    .ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Koan:Environment"] = "Development",
                        ["Koan:BackgroundServices:Enabled"] = "false",
                        ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                        ["Koan:Data:Sources:Default:ConnectionString"] = Connection(desk.LegacyPath),
                        ["Koan:Data:Sources:Default:StorageLifecycle"] = "External",
                        ["Koan:Data:Sources:Default:Access"] = "ReadWrite",
                        ["Koan:Data:Sources:Next:Adapter"] = "sqlite",
                        ["Koan:Data:Sources:Next:ConnectionString"] = Connection(desk.NextPath),
                        ["Koan:Data:Sources:Next:StorageLifecycle"] = "Managed",
                        ["Koan:Data:Sources:Next:Access"] = "ReadWrite",
                        ["Koan:Data:Sources:Next:Layout"] = "Document",
                        ["Koan:Data:Route:StatePath"] = Path.Combine(root, "active-route.json"),
                        ["Koan:Data:Cutover:WriterOwnership"] = "HostExclusiveOrExternallyQuiesced",
                        ["Koan:Data:Outbox:Mode"] = "Disabled",
                        ["Koan:Mcp:EnableStreamableHttpTransport"] = "true",
                        ["Koan:Mcp:Exposure"] = "Tools",
                    }))
                    .ConfigureServices(services =>
                    {
                        services.AddKoan();
                        services.AddKoanControllersFrom<OrdersController>();

                        // Studio is Development-only and asks for a signed-in developer. In the browser the
                        // referenced test identity provider signs one in; here a header stands in for that sign-in.
                        services.AddAuthentication()
                            .AddScheme<AuthenticationSchemeOptions, StudioUserHandler>(StudioUserHandler.SchemeName, _ => { });
                        services.PostConfigure<AuthenticationOptions>(options =>
                        {
                            options.DefaultScheme = StudioUserHandler.SchemeName;
                            options.DefaultAuthenticateScheme = StudioUserHandler.SchemeName;
                            options.DefaultChallengeScheme = StudioUserHandler.SchemeName;
                            options.DefaultForbidScheme = StudioUserHandler.SchemeName;
                        });
                    })
                    .Configure(_ => { }))
                .Build();
            await desk._host.StartAsync(ct);
        }
        catch
        {
            // A failed boot still releases the host, the data configs, the pools, and the temporary files.
            await desk.DisposeAsync();
            throw;
        }

        AppHost.Current = desk._host.Services;
        return desk;
    }

    public HttpClient CreateClient()
    {
        var client = _host!.GetTestClient();
        client.BaseAddress = new Uri("http://localhost");
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_host is not null)
            {
                try { await _host.StopAsync(); }
                finally { _host.Dispose(); }
            }
        }
        finally
        {
            AppHost.Current = null;
            TestHooks.ResetDataConfigs();
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(_root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static string Connection(string path) => $"Data Source={path};Pooling=False";

    private sealed class StudioUserHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "ShowcaseStudio";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(StudioUserHeader, out var user))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, user.ToString()) };
            var identity = new ClaimsIdentity(claims, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
