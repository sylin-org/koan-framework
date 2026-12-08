using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Runtime;
using Koan.Core.Diagnostics;
using Koan.Testing.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Tests.Data.Core.Specs.Hosting;

public sealed class StartKoanHostOwnershipSpec : IDisposable
{
    private readonly IServiceProvider? _initialHost = AppHost.Current;

    public StartKoanHostOwnershipSpec()
    {
        AppHost.Current = null;
    }

    public void Dispose()
    {
        AppHost.Current = _initialHost;
    }

    [Fact]
    public void Disposing_started_provider_releases_ambient_owner()
    {
        var services = Services();
        services.AddSingleton<OwnedDisposable>();
        var provider = services.StartKoan();
        var providerServices = provider.Services;
        var owned = providerServices.GetRequiredService<OwnedDisposable>();

        try
        {
            AppHost.Current.Should().BeSameAs(providerServices);

            Dispose(provider);

            AppHost.Current.Should().BeNull();
            owned.IsDisposed.Should().BeTrue();
            owned.SawReleasedHost.Should().BeTrue();
        }
        finally
        {
            Dispose(provider);
            if (ReferenceEquals(AppHost.Current, providerServices))
            {
                AppHost.Current = null;
            }
        }
    }

    [Fact]
    public void Disposing_older_provider_cannot_clear_newer_owner()
    {
        var older = Start("older");
        var newer = Start("newer");

        try
        {
            AppHost.Current.Should().BeSameAs(newer.Services);

            Dispose(older);

            AppHost.Current.Should().BeSameAs(newer.Services);

            Dispose(newer);

            AppHost.Current.Should().BeNull();
        }
        finally
        {
            Dispose(newer);
            Dispose(older);
            AppHost.Current = null;
        }
    }

    [Fact]
    public async Task Parallel_flow_scopes_use_their_provider_and_concurrent_disposal_releases_global_owner()
    {
        var first = Start("first");
        var second = Start("second");

        try
        {
            static async Task<string> ResolveOwner(IHost host)
            {
                using var scope = AppHost.PushScope(host.Services);
                await Task.Yield();
                return AppHost.Current!.GetRequiredService<HostMarker>().Owner;
            }

            var owners = await Task.WhenAll(ResolveOwner(first), ResolveOwner(second));
            owners.Should().BeEquivalentTo(["first", "second"]);

            await Task.WhenAll(
                Task.Run(() => Dispose(first)),
                Task.Run(() => Dispose(second)));

            AppHost.Current.Should().BeNull();
        }
        finally
        {
            Dispose(second);
            Dispose(first);
            AppHost.Current = null;
        }
    }

    [Fact]
    public void Failed_runtime_start_releases_provider_and_owned_services()
    {
        IServiceProvider? capturedProvider = null;
        OwnedDisposable? owned = null;
        var services = Services();
        services.AddSingleton<OwnedDisposable>();
        services.AddSingleton<IAppRuntime>(provider =>
        {
            capturedProvider = provider;
            owned = provider.GetRequiredService<OwnedDisposable>();
            return new ThrowingRuntime();
        });

        try
        {
            Action start = () => services.StartKoan();

            start.Should().Throw<InvalidOperationException>().WithMessage("start-koan-probe");
            AppHost.Current.Should().BeNull();
            owned.Should().NotBeNull();
            owned!.IsDisposed.Should().BeTrue();
            owned.SawReleasedHost.Should().BeTrue();
        }
        finally
        {
            if (capturedProvider is IDisposable disposable)
            {
                disposable.Dispose();
            }

            AppHost.Current = null;
        }
    }

    [Fact]
    public async Task Console_bootstrap_uses_the_standard_host_lifecycle_without_false_health_diagnostics()
    {
        var services = Services();
        var lifecycle = new LifecycleProbe();
        services.AddSingleton(lifecycle);
        services.AddSingleton<IHostedService>(lifecycle);
        var provider = services.StartKoan();

        try
        {
            provider.Services.GetRequiredService<IHostEnvironment>().Should().NotBeNull();
            provider.Services.GetRequiredService<IHostApplicationLifetime>().Should().NotBeNull();
            lifecycle.Started.Should().BeTrue();
            provider.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts.Should().NotContain(fact =>
                fact.State == KoanFactState.CollectionFailed
                && fact.Subject == "health-registry");
        }
        finally
        {
            await ((IAsyncDisposable)provider).DisposeAsync();
        }

        lifecycle.Stopped.Should().BeTrue();
    }

    private static IHost Start(string owner)
    {
        var services = Services();
        services.AddSingleton(new HostMarker(owner));
        return services.StartKoan();
    }

    /// <summary>
    /// A console process's collection, on the test hosts' memory posture: the specs prove host ownership, and an
    /// in-memory default keeps each boot from readying tables in a shared file.
    /// </summary>
    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [KoanTestStores.ResidencyKey] = KoanTestStores.Memory,
                [KoanTestDiscovery.Key] = KoanTestDiscovery.Off,
            })
            .Build());
        return services;
    }

    private static void Dispose(IHost provider)
    {
        provider.Dispose();
    }

    private sealed record HostMarker(string Owner);

    private sealed class OwnedDisposable : IDisposable
    {
        public bool IsDisposed { get; private set; }
        public bool SawReleasedHost { get; private set; }

        public void Dispose()
        {
            SawReleasedHost = AppHost.Current is null;
            IsDisposed = true;
        }
    }

    private sealed class ThrowingRuntime : IAppRuntime
    {
        public void Discover()
        {
            throw new InvalidOperationException("start-koan-probe");
        }

        public void Start()
        {
        }
    }

    private sealed class LifecycleProbe : IHostedService
    {
        public bool Started { get; private set; }
        public bool Stopped { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Stopped = true;
            return Task.CompletedTask;
        }
    }
}
