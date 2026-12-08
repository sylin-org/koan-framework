using AwesomeAssertions;
using Koan.Core.Hosting.Bootstrap;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Koan.Core.Tests.Hosting;

/// <summary>
/// Koan reads deployment input only from a host's configuration (O12): the process environment reaches it through the
/// host's environment provider, at that provider's place in the chain, and the last source wins as everywhere in .NET.
/// Nothing here writes the process environment; PATH is read because every process has one.
/// </summary>
public sealed class ConfigurationSourceSpec
{
    [Fact]
    public void A_value_from_the_environment_provider_is_attributed_to_the_environment()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();

        var read = Configuration.ReadWithSource<string?>(configuration, "PATH", null);

        read.UsedDefault.Should().BeFalse();
        read.Source.Should().Be(BootSettingSource.Environment);
    }

    [Fact]
    public void A_source_added_after_the_environment_wins_and_is_attributed_to_configuration()
    {
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PATH"] = "from-the-host" })
            .Build();

        var read = Configuration.ReadWithSource<string?>(configuration, "PATH", null);

        read.Value.Should().Be("from-the-host");
        read.Source.Should().Be(BootSettingSource.AppSettings);
    }

    [Fact]
    public void Chained_host_configuration_is_attributed_to_its_own_provider()
    {
        var hostConfiguration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(hostConfiguration)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Koan:Sample"] = "1" })
            .Build();

        Configuration.ReadWithSource<string?>(configuration, "PATH", null).Source.Should().Be(BootSettingSource.Environment);
        Configuration.ReadWithSource<string?>(configuration, "Koan:Sample", null).Source.Should().Be(BootSettingSource.AppSettings);
    }

    [Fact]
    public void Without_a_host_there_is_no_input()
    {
        Koan.Core.Hosting.App.AppHost.Current.Should().BeNull();

        var read = Configuration.ReadWithSource<string?>(null, "PATH", "default");

        read.UsedDefault.Should().BeTrue();
        read.Value.Should().Be("default");
    }
}
