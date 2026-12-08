using AwesomeAssertions;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Core.Tests.Hosting;

/// <summary>
/// T4: a Koan host binds to the flow that builds it, through a real <see cref="HostApplicationBuilder"/>, with no
/// application code; its hosted services inherit that flow; and hosts built side by side never see each other.
/// </summary>
public sealed class HostFlowBindingSpec
{
    [Fact]
    public async Task Building_a_Koan_host_binds_it_to_the_building_flow_until_it_is_disposed()
    {
        var probe = new HostedProbe();
        var host = Build(probe);

        AppHost.Current.Should().BeSameAs(host.Services, "code between Build() and RunAsync() runs in the host");

        await host.StartAsync(TestContext.Current.CancellationToken);
        (await probe.ExecuteSaw.Task).Should().BeSameAs(host.Services, "hosted services inherit the host's flow");
        probe.StartSaw.Should().BeSameAs(host.Services);

        await host.StopAsync(TestContext.Current.CancellationToken);
        host.Dispose();

        AppHost.Current.Should().BeNull("a disposed host releases its flow");
    }

    [Fact]
    public async Task A_host_built_by_an_async_helper_joins_the_flow_the_entry_opened()
    {
        using var entry = AppHost.OpenFlow();

        using var host = await BuildLater();

        AppHost.Current.Should().BeSameAs(host.Services);

        static async Task<IHost> BuildLater()
        {
            await Task.Yield();
            return Build(new HostedProbe());
        }
    }

    [Fact]
    public async Task Hosts_built_in_parallel_flows_each_see_their_own()
    {
        async Task<bool> Run()
        {
            using var entry = AppHost.OpenFlow();
            var probe = new HostedProbe();
            using var host = Build(probe);
            await host.StartAsync(TestContext.Current.CancellationToken);
            await Task.Delay(30, TestContext.Current.CancellationToken);
            var own = ReferenceEquals(AppHost.Current, host.Services)
                && ReferenceEquals(await probe.ExecuteSaw.Task, host.Services);
            await host.StopAsync(TestContext.Current.CancellationToken);
            return own;
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(Run)));

        results.Should().AllBeEquivalentTo(true);
    }

    [Fact]
    public void A_host_that_does_not_compose_Koan_is_not_bound()
    {
        var builder = Host.CreateApplicationBuilder(Settings());
        using var host = builder.Build();

        AppHost.Current.Should().BeNull();
    }

    private static HostApplicationBuilderSettings Settings() => new()
    {
        EnvironmentName = "Test",
        Configuration = new ConfigurationManager(),
        DisableDefaults = true,
    };

    private static IHost Build(HostedProbe probe)
    {
        var builder = Host.CreateApplicationBuilder(Settings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [Koan.Core.Infrastructure.Constants.Configuration.Discovery.DisableAutomatic] = "true",
        });
        builder.Services.AddKoanCore();
        builder.Services.AddSingleton<IHostedService>(probe);
        return builder.Build();
    }

    private sealed class HostedProbe : BackgroundService
    {
        public IServiceProvider? StartSaw { get; private set; }

        public TaskCompletionSource<IServiceProvider?> ExecuteSaw { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            StartSaw = AppHost.Current;
            return base.StartAsync(cancellationToken);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield();
            ExecuteSaw.TrySetResult(AppHost.Current);
        }
    }
}
