using Koan.Aws.Shared;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.DynamoDb.Initialization;

public sealed class DynamoDbModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<DynamoDbOptions>(Constants.Configuration.Section);
        services.AddSingleton<IConfigureOptions<DynamoDbOptions>, DynamoDbOptionsConfigurator>();
        services.TryAddSingleton<DynamoDbEmulatorAdoption>();
        services.TryAddSingleton<DynamoDbClients>();
        services.AddSingleton<DynamoDbAdapterFactory>();
        services.AddSingleton<IDataStoreFactory>(static provider => provider.GetRequiredService<DynamoDbAdapterFactory>());
    }

    /// <summary>
    /// Observation only: reports the configured table prefix and whether emulator adoption is statically configured,
    /// disabled, or deferred to the source node. It never reads environment variables, filesystem emulator state, or
    /// opens connections.
    /// </summary>
    public override void Report(ProvenanceModuleWriter module, IConfiguration configuration, IHostEnvironment environment)
    {
        module.Describe(Version);
        module.AddNote("DynamoDB stores one item per Entity through the AWS SDK low-level client; queries are adapter-evaluated scans.");

        var prefix = Koan.Core.Configuration.ReadFirstWithSource(
            configuration,
            new DynamoDbOptions().TablePrefix,
            Constants.Configuration.TablePrefix);
        module.AddSetting(
            Constants.Provenance.TablePrefix,
            prefix.Value,
            source: prefix.Source,
            consumers: [Constants.Provenance.Consumer],
            sourceKey: prefix.ResolvedKey);

        var configured = DynamoDbEmulatorAdoption.FromConfiguration(configuration);
        var mode = !AwsRoute.IsAutomaticValue(configured.ConnectionString)
                   || !string.IsNullOrWhiteSpace(configured.Endpoint)
                   || !string.IsNullOrWhiteSpace(configured.AccessKey)
                   || !string.IsNullOrWhiteSpace(configured.SecretKey)
                   || !string.IsNullOrWhiteSpace(configured.Region)
                   || !string.IsNullOrWhiteSpace(configured.CaCertificatePath)
            ? Constants.EmulatorOutcomes.Configured
            : configured.DiscoverEmulator
                ? Constants.EmulatorOutcomes.DeferredToNode
                : Constants.EmulatorOutcomes.Disabled;
        module.AddSetting(
            Constants.Provenance.EmulatorAdoption,
            mode,
            source: BootSettingSource.Auto,
            consumers: [Constants.Provenance.Consumer]);
    }
}
