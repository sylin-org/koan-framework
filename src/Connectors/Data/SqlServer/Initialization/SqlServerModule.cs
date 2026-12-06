using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Provenance;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Configuration;
using Koan.Data.Connector.SqlServer.Discovery;
using Koan.Data.Relational;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Connector.SqlServer.Initialization;

public sealed class SqlServerModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<SqlServerOptions>();
        services.AddSingleton<IConfigureOptions<SqlServerOptions>, SqlServerOptionsConfigurator>();
        services.TryAddSingleton<SqlServerConnector>();
        services.TryAddSingleton<IRelationalConnector>(static sp => sp.GetRequiredService<SqlServerConnector>());
        services.AddSingleton<SqlServerProvider>();
        services.AddSingleton<IDataStoreFactory>(static provider => provider.GetRequiredService<SqlServerProvider>());
        services.AddSingleton<IDataSourceNodeFactory>(static provider => provider.GetRequiredService<SqlServerProvider>());
        services.AddSingleton<IDataSourceIntegrationFactory>(static provider => provider.GetRequiredService<SqlServerProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, SqlServerDiscoveryAdapter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDataProviderConnectionFactory, SqlServerConnectionFactory>());
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration configuration, IHostEnvironment environment)
    {
        module.Describe(Version);
        module.AddNote("SQL Server provides one relational execution path through SqlServerConnector, RelationalStore, and D9 source nodes.");
    }
}
