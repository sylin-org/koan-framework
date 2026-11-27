using GardenCoop.Infrastructure;
using GardenCoop.Models;
using Koan.AI.Initialization;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Ordering;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GardenCoop.Initialization;

/// <summary>Owns GardenCoop's multi-co-op starter data and startup explanation.</summary>
[After(typeof(AiModule))]
public class GardenCoopModule : KoanModule
{
    public override async Task Start(IServiceProvider services, CancellationToken ct)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<GardenCoopModule>();
        await GardenSeeder.EnsureSampleData(logger, ct);
        await ProduceCatalog.EnsureStarterListings(logger, ct);
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version, "Multi-co-op tenant isolation, development personas, and role-based [Access] gates across REST & MCP.");
        module.SetSetting("automation", setting => setting
            .Label("Garden automation")
            .Description("Recent soil readings create or acknowledge one watering reminder per plot.")
            .Value($"window={Reading.WindowSize}; dryBelow={Reading.DrySoilThreshold:F1}%")
            .Source(ProvenanceSettingSource.Custom)
            .State(ProvenanceSettingState.Configured));
        module.AddSetting("tenants", $"{GardenSeeder.RiversideTenantId}, {GardenSeeder.HilltopTenantId}");
        module.AddNote("Members, plots, sensors, reminders, produce, and MCP tools scope automatically to [CurrentTenant].");
    }
}
