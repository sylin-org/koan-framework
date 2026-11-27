using GardenCoop.Infrastructure;
using GardenCoop.Models;
using Koan.Core;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GardenCoop.Initialization;

/// <summary>Owns GardenCoop's starter data and startup explanation.</summary>
public sealed class GardenCoopModule : KoanModule
{
    public override Task Start(IServiceProvider services, CancellationToken ct)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<GardenCoopModule>();
        return GardenSeeder.EnsureSampleData(logger, ct);
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version, "Garden sensor binding and watering-reminder lifecycle.");
        module.SetSetting("automation", setting => setting
            .Label("Garden automation")
            .Description("Recent soil readings create or acknowledge one watering reminder per plot.")
            .Value($"window={Reading.WindowSize}; dryBelow={Reading.DrySoilThreshold:F1}%")
            .Source(ProvenanceSettingSource.Custom)
            .State(ProvenanceSettingState.Configured));
    }
}
