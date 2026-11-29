using Koan.Core.Adapters;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// The zero-configuration contract, pinned: with nothing configured the adapter-level connection is
/// <c>auto</c> (the AWS SDK's own region and credential chain, or a gated AWS Emulator), the table prefix is
/// <c>koan</c>, emulator discovery is on but refused in Production without consent, and the scan bound is
/// finite. Explicit configuration always wins.
/// </summary>
public sealed class DynamoDbDefaultsSpec
{
    private static DynamoDbOptions Resolve(Action<Dictionary<string, string?>>? settings = null)
    {
        var values = new Dictionary<string, string?>();
        settings?.Invoke(values);
        var options = new DynamoDbOptions();
        new DynamoDbOptionsConfigurator(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            NullLogger<DynamoDbOptionsConfigurator>.Instance,
            Options.Create(new AdaptersReadinessOptions())
        ).Configure(options);
        return options;
    }

    [Fact]
    public void Nothing_configured_resolves_to_automatic_placement()
    {
        var options = Resolve();

        options.ConnectionString.Should().Be(Constants.Auto);
        options.Endpoint.Should().BeNull();
        options.AccessKey.Should().BeNull();
        options.SecretKey.Should().BeNull();
        options.Region.Should().BeNull();
        options.TablePrefix.Should().Be("koan");
        options.DiscoverEmulator.Should().BeTrue();
        options.AllowEmulatorDiscoveryInProduction.Should().BeFalse();
        options.MaxScanItems.Should().Be(Constants.Limits.MaximumScanItems);
    }

    [Fact]
    public void Adapter_connection_string_beats_the_standard_connection_string()
    {
        var options = Resolve(settings =>
        {
            settings["ConnectionStrings:DynamoDb"] = "Region=eu-west-1";
            settings["Koan:Data:DynamoDb:ConnectionString"] = "Region=us-west-2";
        });

        options.ConnectionString.Should().Be("Region=us-west-2");
    }

    [Fact]
    public void Standard_connection_string_is_honored_when_the_adapter_key_is_auto()
    {
        var options = Resolve(settings =>
        {
            settings["ConnectionStrings:DynamoDb"] = "Region=eu-west-1";
            settings["Koan:Data:DynamoDb:ConnectionString"] = "auto";
        });

        options.ConnectionString.Should().Be("Region=eu-west-1");
    }

    [Fact]
    public void A_blank_prefix_and_a_non_positive_scan_bound_fall_back_to_the_defaults()
    {
        var options = new DynamoDbOptions { TablePrefix = "  ", MaxScanItems = 0 };
        new DynamoDbOptionsConfigurator(
            new ConfigurationBuilder().Build(),
            NullLogger<DynamoDbOptionsConfigurator>.Instance,
            Options.Create(new AdaptersReadinessOptions())
        ).Configure(options);

        options.TablePrefix.Should().Be(Constants.DefaultTablePrefix);
        options.MaxScanItems.Should().Be(Constants.Limits.MaximumScanItems);
    }
}
