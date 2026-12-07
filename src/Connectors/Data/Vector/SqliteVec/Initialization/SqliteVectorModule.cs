using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Data.Vector.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Vector.Connector.SqliteVec.Initialization;

/// <summary>Registers the embedded stable sqlite-vec provider over the SQLite adapter's connector.</summary>
public sealed class SqliteVectorModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<SqliteVecOptions>(SqliteVecOptions.Section);
        services.AddSingleton<SqliteVecAdapterFactory>();
        services.AddSingleton<IVectorAdapterFactory>(provider =>
            provider.GetRequiredService<SqliteVecAdapterFactory>());
    }

    public override void Report(Koan.Core.Provenance.ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        var configured = cfg[Infrastructure.Constants.Configuration.ConnectionString];
        var paired = string.IsNullOrWhiteSpace(configured) ||
                     string.Equals(configured.Trim(), Infrastructure.Constants.Configuration.Automatic, StringComparison.OrdinalIgnoreCase);
        module.AddSetting("Vector", $"sqlite-vec {Infrastructure.Constants.Native.ReportedVersion} exact");
        module.AddSetting("Store", paired ? Infrastructure.Constants.Configuration.Automatic : Redactor.DeIdentify(configured!));
        module.AddSetting("Placement", paired ? "paired SQLite source" : "SqliteVec");
        module.AddNote("Durable embedded exact vectors over the SQLite adapter's connector; the native payload is pinned and verified before use.");
    }
}
