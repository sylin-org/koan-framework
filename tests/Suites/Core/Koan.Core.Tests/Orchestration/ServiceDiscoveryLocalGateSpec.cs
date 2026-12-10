using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Services;
using Koan.Core.Routes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Tests.Core.Unit.Orchestration;

/// <summary>
/// Adopting a loopback or Docker-host address by automatic discovery is a KoanMagic: allowed in Development,
/// refused in Production unless the host consents.
/// </summary>
public sealed class ServiceDiscoveryLocalGateSpec
{
    [KoanService(ServiceKind.Database, shortCode: "localgate", name: "LocalGate",
        Scheme = "tcp", Host = "container-host", EndpointPort = 5556,
        LocalScheme = "tcp", LocalHost = "localhost", LocalPort = 5556)]
    private sealed class LocalGateFactory { }

    [Fact(DisplayName = "Development adopts a service answering on localhost")]
    public async Task Development_adopts_local()
    {
        var result = await new LocalAdapter().Discover(Context("Development"), TestContext.Current.CancellationToken);
        result.IsSuccessful.Should().BeTrue();
    }

    [Fact(DisplayName = "Production refuses a service answering only on localhost")]
    public async Task Production_refuses_local()
    {
        var result = await new LocalAdapter().Discover(Context("Production"), TestContext.Current.CancellationToken);
        result.IsSuccessful.Should().BeFalse();
    }

    [Fact(DisplayName = "Production adopts localhost with the discovery consent key")]
    public async Task Production_with_consent_adopts_local()
    {
        var result = await new LocalAdapter().Discover(
            Context("Production", ("Koan:Discovery:AllowLocalInProduction", "true")), TestContext.Current.CancellationToken);
        result.IsSuccessful.Should().BeTrue();
    }

    private static DiscoveryContext Context(string environment, params (string Key, string Value)[] settings) => new()
    {
        OrchestrationMode = OrchestrationMode.Standalone,
        Environment = new Host(environment),
        Configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build(),
        HealthCheckTimeout = TimeSpan.FromSeconds(5)
    };

    private sealed class Host(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "LocalGateSpec";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class LocalAdapter
        : ServiceDiscoveryAdapterBase
    {
        public LocalAdapter() : base(new ConfigurationBuilder().Build(), NullLogger<LocalAdapter>.Instance) { }

        public override string ServiceName => "localgate";
        protected override Type GetFactoryType() => typeof(LocalGateFactory);

        public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
            => ValueTask.FromResult(route.Contains("localhost", StringComparison.OrdinalIgnoreCase)
                || route.Contains("host.docker.internal", StringComparison.OrdinalIgnoreCase)
                ? ProbeResult.Reached("answered")
                : ProbeResult.Failed(AdapterReason.Unreachable, "nothing there", "start it"));
    }
}
