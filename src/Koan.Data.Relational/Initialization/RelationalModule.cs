using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.Data.Relational.Infrastructure;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koan.Data.Relational.Initialization;

public sealed class RelationalModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<RelationalOptions>(ConfigurationConstants.Section);
        services.TryAddSingleton<IRelationalSchemaOrchestrator, RelationalSchemaOrchestrator>();
        services.TryAddSingleton<RelationalTransactionManager>();
    }

    public override void Report(Koan.Core.Provenance.ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        module.AddNote("Relational schema policy and translation mechanics are compiled once; providers supply route-specific decisions.");
        foreach (var source in cfg.GetSection(ConfigurationConstants.Sources.Section).GetChildren())
        {
            var layout = source[ConfigurationConstants.Sources.Layout];
            if (string.IsNullOrWhiteSpace(layout)) continue;
            module.AddNote(
                $"Source '{source.Key}' sets Layout={layout.Trim()}: every application Entity routed to it is stored in that " +
                "layout on a relational adapter; [FrameworkEntity] types keep their own declaration (DATA-0183).");
        }
    }
}
