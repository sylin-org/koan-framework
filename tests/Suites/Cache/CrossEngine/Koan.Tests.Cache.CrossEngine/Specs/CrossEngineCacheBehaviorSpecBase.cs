using Koan.Cache.Abstractions;
using Koan.Cache.AdapterSurface.TestKit;
using Koan.Core;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Cache.CrossEngine.Specs;

/// <summary>
/// Binds the reusable Cache adapter contract to a real reference-driven Koan host. Concrete
/// subclasses change only provider identity and provider-owned configuration.
/// </summary>
public abstract class CrossEngineCacheBehaviorSpecBase : CacheAdapterConformanceSpecs
{
    protected abstract string LocalProvider { get; }
    protected override string Provider => LocalProvider;

    protected virtual IEnumerable<(string Key, string Value)> ExtraSettings() => [];

    /// <summary>A local store reaches nothing: the port and the credential have nowhere to go.</summary>
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
    {
        host.WithSetting(CacheConstants.Configuration.LocalProvider, LocalProvider);
        foreach (var (key, value) in ExtraSettings()) host.WithSetting(key, value);
    }

    protected override async Task<(IServiceProvider Services, IAsyncDisposable Lifetime)> StartHost(
        string application, CancellationToken cancellationToken)
    {
        var builder = KoanIntegrationHost.Configure()
            .WithSetting("Koan:Application:Code", application)
            .WithSetting(CacheConstants.Configuration.LocalProvider, LocalProvider);
        foreach (var (key, value) in ExtraSettings()) builder.WithSetting(key, value);

        var host = await builder
            .ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(Clock);
                services.AddKoan();
            })
            .Start(cancellationToken)
            .ConfigureAwait(false);
        return (host.Services, host);
    }
}
