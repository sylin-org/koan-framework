using Koan.Data.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Testing.Integration;
using Koan.Web.Authorization;
using Xunit;

namespace Koan.Web.Extensions.Tests;

// ARCH-0091: a single shared TestServer host for ALL [RestEntity]/floor specs. Each host sets the static
// AppHost.Current, so two host fixtures in one assembly race under xUnit's parallel class execution — sharing
// ONE host via a collection fixture serializes the specs and removes the collision.
[CollectionDefinition(RestEntityCollection.Name)]
public sealed class RestEntityCollection : ICollectionFixture<RestEntityWebFactory>
{
    public const string Name = "RestEntity";
}

/// <summary>
/// ARCH-0091 / ARCH-0092: boots a direct in-memory TestServer host (no WebApplicationFactory — xUnit v3
/// owns the entry point). <c>AddKoan()</c> runs reflective discovery (which fires
/// <c>KoanWebExtensionsAutoRegistrar</c> → <c>[RestEntity]</c> registration) and
/// <c>AddKoanControllersFrom&lt;CogController&gt;()</c> registers this assembly's ApplicationPart so the
/// explicit <see cref="CogController"/> is materialized by MVC; the empty <c>Configure</c> delegates the
/// pipeline to <c>KoanWebStartupFilter</c>.
/// </summary>
public sealed class RestEntityWebFactory : IAsyncLifetime, IKoanHostFixture
{
    private IHost? _host;
    private HttpClient? _client;

    public HttpClient Client => _client ?? throw new InvalidOperationException("Host not started.");

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host not started.");

    IServiceProvider? IKoanHostFixture.Services => _host?.Services;

    public async ValueTask InitializeAsync()
    {
        var builder = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment("Development");
                web.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Koan:Environment"] = "Development",
                    ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                    ["Koan:Data:Sources:Default:ConnectionString"] = "memory://rest-entity-tests",
                    ["Koan:BackgroundServices:Enabled"] = "false",
                    ["Logging:LogLevel:Default"] = "Warning",
                }));
                web.ConfigureServices(services =>
                {
                    services.AddKoan(() => LifecycleWidget.Lifecycle
                        .BeforeUpsert(ctx =>
                        {
                            ctx.Current.Name = ctx.Current.Name.ToUpperInvariant();
                            return ctx.Proceed();
                        })
                        .AfterLoad(ctx => ctx.Current.Name += "!"));
                    services.AddKoanControllersFrom<CogController>();
                    // ARCH-0151 §10: a required node whose route the readiness spec controls.
                    services.AddSingleton(GatedStore.Declaration);
                    // SEC-0004 Slice B/C: register the realizations (belt-and-suspenders vs discovery in the test assembly).
                    services.AddScoped<EntityAccess<Memo>, MemoAccess>();
                    services.AddScoped<EntityAccess<Sprocket>, SprocketAccess>();
                    services.AddScoped<EntityAccess<Order>, OrderAccess>();
                    services.AddScoped<EntityAccess<Journal>, JournalAccess>();
                    // NK-293: an owner change between the delete bound check and the delete (DeleteBoundRaceSpec).
                    services.AddScoped<EntityAccess<Dossier>, DossierAccess>();
                    services.AddSingleton<Koan.Data.Core.Stores.IStorePathDecorator, DossierRace>();
                    services.AddScoped<Koan.Web.Hooks.IModelHook<Locker>, LockerDeleteHook>();
                    // WEB-0074: the one supported meaning of ?q= - an application hook that turns it into a filter.
                    services.AddSingleton<Koan.Web.Hooks.IRequestOptionsHook<Gizmo>, GizmoLabelSearch>();
                    // ARCH-0092 Phase 3.2: a test auth scheme so the entity floor can be exercised end-to-end.
                    // ARCH-0146: an application's provider for the routes that declare a shelf need, and its challenge on a 401.
                    services.AddScoped<IAuthorizationProvider, ShelfAccess>();
                    services.AddSingleton<IChallenge, ShelfChallenge>();
                    services.AddAuthentication(TestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
                });
                web.Configure(_ => { });
            });

        _host = await builder.StartAsync(TestContext.Current.CancellationToken);
        _client = _host.GetTestClient();
        _client.BaseAddress = new Uri("http://localhost");
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }
}
