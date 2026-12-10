using AwesomeAssertions;
using Koan.Core.Hosting.App;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Core.Tests.Hosting;

[Collection(nameof(AppHostScopeTests))]
public sealed class MultiHostIsolationSpec
{
    [Fact]
    public void KoanEnv_and_ProvenanceRegistry_are_isolated_per_pushed_host_scope()
    {
        using var prodHost = BuildHost(
            environmentName: Environments.Production,
            allowMagicInProduction: true,
            moduleName: "HostProd.Module");
        using var stagingHost = BuildHost(
            environmentName: Environments.Staging,
            allowMagicInProduction: false,
            moduleName: "HostStaging.Module");

        var sampleMagic = new KoanMagic(
            Capability: "test convenience",
            Risk: "it could surprise operators",
            Remedy: "disable it");

        using (AppHost.PushScope(prodHost))
        {
            KoanEnv.EnvironmentName.Should().Be(Environments.Production);
            KoanEnv.IsProduction.Should().BeTrue();
            KoanEnv.AllowMagicInProduction.Should().BeTrue();
            KoanEnv.Gate.Evaluate(sampleMagic).Should().Be(MagicVerdict.AllowedByConsent);

            FlowProvenance().GetOrCreateModule("core", "HostProd.Module").Describe("1.0.0");
            FlowProvenance().CurrentSnapshot.Pillars.SelectMany(p => p.Modules).Select(m => m.Name)
                .Should().Contain("HostProd.Module");

            var innerScope = AppHost.PushScope(stagingHost);
            KoanEnv.EnvironmentName.Should().Be(Environments.Staging);
            KoanEnv.IsStaging.Should().BeTrue();
            KoanEnv.AllowMagicInProduction.Should().BeFalse();
            KoanEnv.Gate.Evaluate(sampleMagic).Should().Be(MagicVerdict.AllowedWithNotice);

            FlowProvenance().CurrentSnapshot.Pillars.SelectMany(p => p.Modules).Select(m => m.Name)
                .Should().NotContain("HostProd.Module");
            FlowProvenance().GetOrCreateModule("core", "HostStaging.Module").Describe("2.0.0");
            FlowProvenance().CurrentSnapshot.Pillars.SelectMany(p => p.Modules).Select(m => m.Name)
                .Should().Contain("HostStaging.Module");

            // Idempotent disposal of inner scope restores prodHost and subsequent Dispose() is a no-op.
            innerScope.Dispose();
            innerScope.Dispose();

            KoanEnv.EnvironmentName.Should().Be(Environments.Production);
            KoanEnv.AllowMagicInProduction.Should().BeTrue();
            FlowProvenance().CurrentSnapshot.Pillars.SelectMany(p => p.Modules).Select(m => m.Name)
                .Should().Contain("HostProd.Module")
                .And.NotContain("HostStaging.Module");
        }
    }

    [Fact]
    public void A_hostless_read_never_returns_a_hosts_posture()
    {
        using var prodHost = BuildHost(Environments.Production, allowMagicInProduction: true, "HostlessProbe.Module");
        using (AppHost.PushScope(prodHost))
        {
            KoanEnv.AllowMagicInProduction.Should().BeTrue();
        }

        // Out of every host: no deployment input, only process facts, and those stay put between reads.
        AppHost.Current.Should().BeNull();
        KoanEnv.EnvironmentName.Should().BeEmpty();
        KoanEnv.IsProduction.Should().BeTrue("an absent name is Production posture (ARCH-0154)");
        KoanEnv.AllowMagicInProduction.Should().BeFalse();
        KoanEnv.SessionId.Should().Be(KoanEnv.SessionId);
        KoanEnv.ProcessStart.Should().Be(KoanEnv.ProcessStart);
        KoanEnv.ProcessStart.Should().BeBefore(DateTimeOffset.UtcNow);
    }

    [Fact]
    public void Logging_filter_options_reflect_each_hosts_own_environment()
    {
        using var prodHost = BuildHost(Environments.Production, allowMagicInProduction: false, "ProdMod");
        using var devHost = BuildHost(Environments.Development, allowMagicInProduction: false, "DevMod");

        var prodFilter = prodHost.GetRequiredService<IOptions<LoggerFilterOptions>>().Value;
        var devFilter = devHost.GetRequiredService<IOptions<LoggerFilterOptions>>().Value;

        prodFilter.MinLevel.Should().Be(LogLevel.Information);
        devFilter.MinLevel.Should().Be(LogLevel.Debug);
    }

    // Each host's provenance registry, resolved through the flow the spec pushed.
    private static IProvenanceRegistry FlowProvenance()
        => AppHost.GetRequiredService<IProvenanceRegistry>("provenance");

    private static ServiceProvider BuildHost(
        string environmentName,
        bool allowMagicInProduction,
        string moduleName)
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:AllowMagicInProduction"] = allowMagicInProduction ? "true" : "false",
                ["Koan:AppName"] = moduleName
            })
            .Build();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<IHostEnvironment>(new StubHostEnvironment(moduleName, environmentName));
        services.AddKoanCore();
        return services.BuildServiceProvider();
    }

    private sealed class StubHostEnvironment(string applicationName, string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = applicationName;
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
