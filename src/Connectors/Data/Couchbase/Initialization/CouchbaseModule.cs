using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Couchbase.Infrastructure;
using Koan.Data.Connector.Couchbase.Runtime;
using Koan.Data.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.Couchbase.Initialization;

public sealed class CouchbaseModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<CouchbaseOptions>(Constants.Configuration.Section);
        services.AddSingleton<IConfigureOptions<CouchbaseOptions>, CouchbaseOptionsConfigurator>();
        services.TryAddSingleton(sp => new CouchbaseClusters(sp.GetService<TimeProvider>()));
        services.AddSingleton<CouchbaseAdapterFactory>();
        services.AddSingleton<IDataStoreFactory>(static provider => provider.GetRequiredService<CouchbaseAdapterFactory>());
        services.AddSingleton<IDataSourceIntegrationFactory>(static provider => provider.GetRequiredService<CouchbaseAdapterFactory>());
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration configuration, IHostEnvironment environment)
    {
        module.Describe(Version);
        module.AddNote("Couchbase uses direct KV for identity operations and parameterized SQL++ for set operations.");
    }
}
