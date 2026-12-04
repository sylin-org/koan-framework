using Koan.Core.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Koan.Core.Tests.Specs.Nodes;

/// <summary>
/// "May this host create things" (core layer 7) is decided by the environment of the host whose graph asks, never by
/// the process: two hosts in one process, one in Development and one in Production, each get their own answer,
/// whichever was built last.
/// </summary>
[Collection(nameof(Hosting.AppHostScopeTests))]
public sealed class ProvisioningGateSpec
{
    [Fact]
    public void Two_hosts_in_one_process_each_decide_by_their_own_environment()
    {
        using var development = Build(Environments.Development);
        using var production = Build(Environments.Production);
        var developmentGraph = development.GetRequiredService<AdapterGraph>();
        var productionGraph = production.GetRequiredService<AdapterGraph>();

        ProvisioningGate.Allows(developmentGraph, consent: false).Should().BeTrue();
        ProvisioningGate.Allows(productionGraph, consent: false).Should().BeFalse();
        ProvisioningGate.Allows(productionGraph, consent: true).Should().BeTrue();

        // Asked again in the other order: the answer is still each host's own.
        ProvisioningGate.Allows(productionGraph, consent: false).Should().BeFalse();
        ProvisioningGate.Allows(developmentGraph, consent: false).Should().BeTrue();
    }

    [Fact]
    public void A_hosts_own_AllowMagicInProduction_consents_for_that_host_only()
    {
        using var consenting = Build(Environments.Production, allowMagicInProduction: true);
        using var strict = Build(Environments.Production);

        ProvisioningGate.Allows(consenting.GetRequiredService<AdapterGraph>(), consent: false).Should().BeTrue();
        ProvisioningGate.Allows(strict.GetRequiredService<AdapterGraph>(), consent: false).Should().BeFalse();
    }

    [Fact]
    public void A_graph_composed_without_a_host_is_judged_as_Production()
    {
        using var graph = new AdapterGraph(TimeProvider.System);

        ProvisioningGate.Allows(graph, consent: false).Should().BeFalse();
        ProvisioningGate.Allows(graph, consent: true).Should().BeTrue();
    }

    [Fact]
    public void Process_environment_variable_does_not_override_an_isolated_hosts_configuration()
    {
        const string varName = "Koan__AllowMagicInProduction";
        var previous = Environment.GetEnvironmentVariable(varName);
        try
        {
            Environment.SetEnvironmentVariable(varName, "true");
            using var strict = Build(Environments.Production, allowMagicInProduction: false);
            ProvisioningGate.Allows(strict.GetRequiredService<AdapterGraph>(), consent: false).Should().BeFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable(varName, previous);
        }
    }

    private static ServiceProvider Build(string environment, bool allowMagicInProduction = false)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Koan:AllowMagicInProduction"] = allowMagicInProduction ? "true" : "false" })
            .Build());
        services.AddSingleton<IHostEnvironment>(new StubHostEnvironment(environment));
        services.AddKoanCore();
        return services.BuildServiceProvider();
    }

    private sealed class StubHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = nameof(ProvisioningGateSpec);
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
