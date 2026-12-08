using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Runtime.ExceptionServices;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Testing.Integration;
using Koan.Web.Extensions;
using Xunit;

namespace Koan.Web.AdapterSurface.TestKit;

/// <summary>
/// ARCH-0091: shared base for the per-adapter test factories. xUnit v3 runs the test assembly
/// out-of-process and must own the assembly entry point, which rules out
/// <c>WebApplicationFactory&lt;Program&gt;</c> (its <c>HostFactoryResolver</c> needs the minimal-API
/// <c>Program</c> to BE the entry point). Instead this base boots an in-memory TestServer host directly
/// — <c>AddKoan()</c> for reflective discovery + <c>AddKoanControllersFrom&lt;WidgetController&gt;()</c>
/// for the surface controller, with the empty <c>Configure</c> delegating the pipeline to
/// <c>KoanWebStartupFilter</c>. Subclasses supply only the adapter config, backing-store lifecycle,
/// availability, and reset.
/// </summary>
public abstract class AdapterTestFactoryBase : IAdapterTestFactory, IKoanHostFixture
{
    private IHost? _host;
    private HttpClient? _client;

    /// <summary>True when the backing infrastructure (Docker, local instance, env var) is reachable.</summary>
    public abstract bool IsAvailable { get; }

    /// <summary>Human-readable reason when <see cref="IsAvailable"/> is false.</summary>
    public virtual string? UnavailableReason => null;

    public HttpClient Client => _client ?? throw new InvalidOperationException("Adapter Web host not started");
    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Adapter host not started");

    /// <summary>T4: each test runs inside this host; none while the backing store is unavailable.</summary>
    IServiceProvider? IKoanHostFixture.Services => _host?.Services;

    /// <summary>ASP.NET host environment. Non-production so the relational DDL guard allows AutoCreate.</summary>
    protected virtual string HostEnvironment => "Development";

    /// <summary>Adapter-specific Koan/data configuration (connection string, ddl policy, etc.).</summary>
    protected abstract IEnumerable<KeyValuePair<string, string?>> AdapterConfiguration();

    /// <summary>Start the backing store (container/dir) before the host boots. No-op by default.</summary>
    protected virtual ValueTask StartBackingStore() => ValueTask.CompletedTask;

    /// <summary>Tear down the backing store after the host stops. No-op by default.</summary>
    protected virtual ValueTask StopBackingStore() => ValueTask.CompletedTask;

    /// <summary>
    /// Adapter-specific service registrations layered on top of the shared host (e.g. extra controllers
    /// declared in the concrete test assembly). The old WebApplicationFactory model auto-discovered the
    /// entry assembly's controllers; with a direct host these must be added explicitly. No-op by default.
    /// </summary>
    protected virtual void ConfigureAdditionalServices(IServiceCollection services) { }

    /// <summary>Wipes the backing store. Called by tests between scenarios for isolation.</summary>
    public abstract Task Reset();

    public async ValueTask InitializeAsync()
    {
        await StartBackingStore();
        if (!IsAvailable) return;

        try
        {
            var builder = Host.CreateDefaultBuilder()
                .ConfigureWebHost(web =>
                {
                    web.UseTestServer();
                    web.UseContentRoot(AppContext.BaseDirectory);
                    web.UseEnvironment(HostEnvironment);
                    web.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(AdapterConfiguration()));
                    web.ConfigureServices(services =>
                    {
                        services.AddKoan(EntityWrites.LedgerRules.Declare);
                        services.AddKoanControllersFrom<WidgetController>();
                        // WEB-0086: the ledger's hook writes beside each write, so EntityWriteSpecsBase can see what stands.
                        services.AddScoped<Koan.Web.Hooks.IModelHook<EntityWrites.Ledger>, EntityWrites.LedgerHook>();
                        services.AddScoped<Koan.Web.Hooks.IEmitHook<EntityWrites.Ledger>, EntityWrites.LedgerHook>();
                        services.AddScoped<Koan.Web.Authorization.EntityAccess<EntityWrites.Ledger>, EntityWrites.LedgerAccess>();
                        ConfigureAdditionalServices(services);
                    });
                    web.Configure(_ => { });
                });

            _host = await builder.StartAsync(TestContext.Current.CancellationToken);
            _client = _host.GetTestClient();
            _client.BaseAddress = new Uri("http://localhost");
        }
        catch (Exception startFailure)
        {
            try
            {
                await StopBackingStore();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(
                    "Adapter Web host startup and backing-store cleanup both failed.",
                    startFailure,
                    cleanupFailure);
            }

            ExceptionDispatchInfo.Capture(startFailure).Throw();
        }
    }

    public virtual async ValueTask DisposeAsync()
    {
        var failures = new List<Exception>();
        try
        {
            _client?.Dispose();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        if (_host is not null)
        {
            try
            {
                await _host.StopAsync();
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }

            try
            {
                if (_host is IAsyncDisposable asyncHost) await asyncHost.DisposeAsync();
                else _host.Dispose();
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }

        try
        {
            await StopBackingStore();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Adapter Web host teardown failed.", failures);
    }
}
