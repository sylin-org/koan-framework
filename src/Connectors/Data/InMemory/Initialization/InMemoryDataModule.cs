using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.InMemory.Infrastructure;
using Koan.Data.Connector.InMemory.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Connector.InMemory.Initialization;

/// <summary>Makes one host-owned ephemeral Entity store available when the package is referenced.</summary>
public sealed class InMemoryDataModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddSingleton<InMemoryState>();
        services.AddSingleton<IDataStoreFactory, InMemoryAdapterFactory>();
    }

    public override void Report(
        Koan.Core.Provenance.ProvenanceModuleWriter module,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        module.Describe(Version);
        module.AddSetting(Constants.Bootstrap.Storage, "InMemory (host-owned, detached, ephemeral)");
        module.AddSetting(Constants.Bootstrap.Priority, Constants.Provider.Priority.ToString());
        module.AddNote("Direct provider; reference or select intentionally. JSON remains the automatic local floor.");
        module.AddNote("Isolation: RowScoped + ContainerScoped + DatabaseScoped.");
    }
}
