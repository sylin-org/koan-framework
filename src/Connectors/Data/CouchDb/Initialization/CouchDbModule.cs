using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.CouchDb.Initialization;

public sealed class CouchDbModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<CouchDbOptions>(Infrastructure.Constants.Configuration.Section);
        services.AddSingleton<IConfigureOptions<CouchDbOptions>, CouchDbOptionsConfigurator>();
        services.AddSingleton<CouchDbAdapterFactory>();
        services.AddSingleton<IDataStoreFactory>(static provider => provider.GetRequiredService<CouchDbAdapterFactory>());
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration configuration, IHostEnvironment environment)
    {
        module.Describe(Version);
        module.AddNote("CouchDB provides an IDataStore path over AdapterHttp with Mango filter pushdown and _rev optimistic concurrency.");
    }
}
