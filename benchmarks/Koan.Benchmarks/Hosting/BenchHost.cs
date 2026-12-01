using Koan.Benchmarks.Harness;
using Koan.Benchmarks.Model;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Benchmarks.Hosting;

/// <summary>
/// One in-process web host on <c>Microsoft.AspNetCore.TestHost</c>: no socket, no port, the full ASP.NET Core
/// pipeline. Koan hosts and the raw baseline host are built by the same code with the same configuration, so a pair
/// differs only in what the pair compares.
/// </summary>
internal sealed class BenchHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private bool _disposed;

    private BenchHost(WebApplication app) => _app = app;

    public IServiceProvider Services => _app.Services;

    /// <summary>Starts a Koan application the canonical way: <c>builder.Services.AddKoan()</c>.</summary>
    public static Task<BenchHost> StartKoan(BenchHostSettings settings, CancellationToken ct)
        => Start(settings, builder =>
        {
            builder.Services.AddKoan();
            builder.Services.AddKoanControllersFrom<BenchCustomersController>();
        }, configure: null, ct);

    /// <summary>Starts a Koan application whose composition declares host-owned schema (a vector space).</summary>
    public static Task<BenchHost> StartKoan(BenchHostSettings settings, Action<KoanApplicationBuilder> declare, CancellationToken ct)
        => Start(settings, builder => builder.Services.AddKoan(declare), configure: null, ct);

    /// <summary>Starts a plain ASP.NET Core application with no Koan composition at all.</summary>
    public static Task<BenchHost> StartRaw(BenchHostSettings settings, Action<WebApplication> map, CancellationToken ct)
        => Start(settings, compose: null, map, ct);

    /// <summary>A client whose requests run through the host's pipeline in process.</summary>
    public HttpClient CreateClient()
    {
        var client = _app.GetTestClient();
        client.BaseAddress ??= new Uri("http://localhost");
        return client;
    }

    /// <summary>Selects this host for Entity statics in the calling async flow until disposed.</summary>
    public IDisposable Enter() => AppHost.PushScope(_app.Services);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            await _app.StopAsync().ConfigureAwait(false);
        }
        finally
        {
            await _app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<BenchHost> Start(
        BenchHostSettings settings,
        Action<WebApplicationBuilder>? compose,
        Action<WebApplication>? configure,
        CancellationToken ct)
    {
        Directory.CreateDirectory(settings.ContentRoot);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = BenchmarkConstants.HostEnvironment,
            ApplicationName = typeof(BenchHost).Assembly.GetName().Name,
            ContentRootPath = settings.ContentRoot,
        });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(settings.ToConfiguration());
        compose?.Invoke(builder);

        var app = builder.Build();
        configure?.Invoke(app);
        try
        {
            await app.StartAsync(ct).ConfigureAwait(false);
            return new BenchHost(app);
        }
        catch
        {
            // A host that never started is disposed, not stopped, so the start failure is the one reported.
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
