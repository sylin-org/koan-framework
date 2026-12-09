using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class WebStartupHostOwnershipSpec
{
    [Fact]
    public async Task Pipeline_construction_preserves_a_newer_bound_owner()
    {
        using var markerServices = new ServiceCollection().BuildServiceProvider();
        using var filter = new NewerOwnerStartupFilter(markerServices);
        using var host = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseSetting("Koan:BackgroundServices:Enabled", "false");
                web.UseEnvironment("Test");
                web.ConfigureServices(services =>
                {
                    // Startup filters wrap in registration order. Register this first so it binds
                    // a newer owner immediately before Koan's filter constructs the inner pipeline.
                    services.AddSingleton<IStartupFilter>(filter);
                    services.AddKoan();
                });
                web.Configure(_ => { });
            })
            .Build();

        try
        {
            await host.StartAsync(TestContext.Current.CancellationToken);

            filter.ObservedAfterNext.Should().BeSameAs(markerServices);
            AppHost.Current.Should().BeSameAs(markerServices);
        }
        finally
        {
            try
            {
                await host.StopAsync(CancellationToken.None);
            }
            finally
            {
                filter.Dispose();
            }
        }

        // A released binding is transparent, and a stopped host has released its own: once the newer owner
        // lets go too, the test's flow holds no host.
        AppHost.Current.Should().BeNull();
    }

    [Fact]
    public async Task Disposing_a_started_host_without_stopping_it_releases_the_ambient_host()
    {
        using (var host = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseSetting("Koan:BackgroundServices:Enabled", "false");
                web.UseEnvironment("Test");
                web.ConfigureServices(services => services.AddKoan());
                web.Configure(_ => { });
            })
            .Build())
        {
            await host.StartAsync(TestContext.Current.CancellationToken);
            AppHost.Current.Should().NotBeNull();
        }

        AppHost.Current.Should().BeNull();
    }

    private sealed class NewerOwnerStartupFilter(IServiceProvider services) : IStartupFilter, IDisposable
    {
        private IDisposable? _lease;

        public IServiceProvider? ObservedAfterNext { get; private set; }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                Interlocked.Exchange(ref _lease, null)?.Dispose();
                _lease = AppHost.Bind(services);

                next(app);

                ObservedAfterNext = AppHost.Current;
            };
        }

        public void Dispose() => Interlocked.Exchange(ref _lease, null)?.Dispose();
    }
}
