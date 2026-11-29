using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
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
        services.TryAddSingleton<IStorageNameResolver, DefaultStorageNameResolver>();
        services.TryAddSingleton<DynamoDbEmulatorAdoption>();
        services.TryAddSingleton<DynamoDbClientManager>();
        services.AddSingleton<DynamoDbAdapterFactory>();
        services.AddSingleton<IDataAdapterFactory>(static provider => provider.GetRequiredService<DynamoDbAdapterFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthContributor, DynamoDbHealthContributor>());
    }

    /// <summary>
    /// Observation only: reports the table prefix and the AWS Emulator adoption decision, redacted to endpoint
    /// and port. It reads the emulator's local files and never contacts an endpoint.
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

        var decision = DynamoDbEmulatorAdoption.Observe(configuration, environment, Environment.GetEnvironmentVariable);
        module.AddSetting(
            Constants.Provenance.EmulatorAdoption,
            decision.Describe(),
            source: BootSettingSource.Auto,
            consumers: [Constants.Provenance.Consumer]);
    }
}
