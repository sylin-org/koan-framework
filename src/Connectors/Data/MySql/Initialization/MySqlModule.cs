using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Provenance;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Configuration;
using Koan.Data.Connector.MySql.Discovery;
using Koan.Data.Relational;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.MySql.Initialization;

public sealed class MySqlModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<MySqlOptions>(Infrastructure.Constants.Configuration.Section);
        services.AddSingleton<IConfigureOptions<MySqlOptions>, MySqlOptionsConfigurator>();
        services.TryAddSingleton<MySqlRelationalConnector>();
        services.TryAddSingleton<IRelationalConnector>(static sp => sp.GetRequiredService<MySqlRelationalConnector>());
        services.AddSingleton<MySqlProvider>();
        services.AddSingleton<IDataStoreFactory>(static provider => provider.GetRequiredService<MySqlProvider>());
        services.AddSingleton<IDataSourceNodeFactory>(static provider => provider.GetRequiredService<MySqlProvider>());
        services.AddSingleton<IDataSourceIntegrationFactory>(static provider => provider.GetRequiredService<MySqlProvider>());
        services.AddSingleton<IDataAdapterSetup>(static provider => provider.GetRequiredService<MySqlProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, MySqlDiscoveryAdapter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDataProviderConnectionFactory, MySqlConnectionFactory>());
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration configuration, IHostEnvironment environment)
    {
        module.Describe(Version);
        module.AddNote("MySQL provides one relational execution path through RelationalStore and MySqlRelationalConnector.");
    }
}
