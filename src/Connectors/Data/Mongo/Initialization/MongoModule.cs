using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Abstractions;
using Koan.Data.Connector.Mongo.Infrastructure;
using Koan.Data.Connector.Mongo.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.Mongo.Initialization;

public sealed class MongoModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<MongoOptions>();
        services.AddSingleton<IConfigureOptions<MongoOptions>, MongoOptionsConfigurator>();
        services.AddSingleton<MongoAdapterFactory>();
        services.AddSingleton<IDataAdapterFactory>(static provider => provider.GetRequiredService<MongoAdapterFactory>());
        services.AddSingleton<IDataSourceIntegrationFactory>(static provider => provider.GetRequiredService<MongoAdapterFactory>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<Koan.Data.Abstractions.Failures.IDataFailureClassifier, MongoFailureClassifier>());
    }

    public override void Report(
        ProvenanceModuleWriter module,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        module.Describe(Version);
        module.AddNote("MongoDB uses the shared Koan.Mongo host client pool and source node.");
        var connection = Koan.Core.Configuration.ReadWithSource<string?>(
            configuration,
            Constants.Configuration.ConnectionString,
            null);
        var database = Koan.Core.Configuration.ReadWithSource<string?>(
            configuration,
            Constants.Configuration.Database,
            new MongoOptions().Database);
        module.PublishConfigValue(
            MongoProvenanceItems.ConnectionString,
            connection,
            displayOverride: connection.Value ?? "auto",
            modeOverride: string.IsNullOrWhiteSpace(connection.Value) ||
                          string.Equals(connection.Value, "auto", StringComparison.OrdinalIgnoreCase)
                ? ProvenancePublicationModeExtensions.FromBootSource(BootSettingSource.Auto, usedDefault: true)
                : ProvenancePublicationModeExtensions.FromConfigurationValue(connection),
            sanitizeOverride: true);
        module.PublishConfigValue(MongoProvenanceItems.Database, database, database.Value ?? new MongoOptions().Database);
    }
}
