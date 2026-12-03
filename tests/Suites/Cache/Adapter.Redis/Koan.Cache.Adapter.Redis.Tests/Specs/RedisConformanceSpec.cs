using Koan.Cache.AdapterSurface.TestKit;
using Koan.Core;
using Koan.Testing.Integration;

namespace Koan.Cache.Adapter.Redis.Tests.Specs;

/// <summary>
/// Runs the Cache adapter contract against Redis as the Remote tier, through the same reference-driven
/// <c>AddKoan()</c> host an application uses. Each host runs under the application code the kit chooses, which is also
/// its broadcast mesh, against the assembly's one Redis container.
/// </summary>
public sealed class RedisConformanceSpec(RedisFixture fixture) : CacheAdapterConformanceSpecs
{
    protected override string Provider => "redis";

    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("ConnectionStrings:Redis", $"127.0.0.1:{port},password={credential},abortConnect=false")
            .WithSetting("Koan:Redis:DisableAutoDetection", "true");

    protected override async Task<(IServiceProvider Services, IAsyncDisposable Lifetime)> StartHost(
        string application, CancellationToken cancellationToken)
    {
        Assert.SkipWhen(!fixture.IsAvailable, fixture.Reason ?? "Redis unavailable");
        var host = await KoanIntegrationHost.Configure()
            .WithSetting("ConnectionStrings:Redis", fixture.ConnectionString!)
            .WithSetting("Koan:Redis:DisableAutoDetection", "true")
            .WithSetting("Koan:Application:Code", application)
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
