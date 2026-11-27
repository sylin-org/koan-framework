using GardenCoop.Models;
using Koan.Data.Core;
using Microsoft.Extensions.Logging;

namespace GardenCoop.Infrastructure;

public static class GardenSeeder
{
    public static async Task EnsureSampleData(ILogger logger, CancellationToken ct = default)
    {
        if (await Plot.Count > 0) return;

        logger.LogInformation("Planting starter plots for the Garden Cooperative sample.");

        var riley = await new Member { DisplayName = "Riley" }.Save(ct);
        var mara = await new Member { DisplayName = "Mara" }.Save(ct);
        var devon = await new Member { DisplayName = "Devon" }.Save(ct);

        var bed1 = await new Plot { Name = "Bed 1", MemberId = riley.Id, Notes = "Morning sun—herbs and lettuces." }.Save(ct);
        var bed2 = await new Plot { Name = "Bed 2", MemberId = mara.Id, Notes = "Shade tolerant greens; rotate weekly." }.Save(ct);
        var bed3 = await new Plot { Name = "Bed 3", MemberId = devon.Id, Notes = "Tomatoes + peppers; dries out fastest." }.Save(ct);

        var now = DateTimeOffset.UtcNow;
        var caps = SensorCapabilities.SoilHumidity | SensorCapabilities.Temperature;
        var s1 = await new Sensor { Id = "sensor-bed-1", DisplayName = "Bed 1 Sensor", PlotId = bed1.Id, Capabilities = caps, LastSeenAt = now.AddHours(-4) }.Save(ct);
        await new Sensor { Id = "sensor-bed-2", DisplayName = "Bed 2 Sensor", PlotId = bed2.Id, Capabilities = caps, LastSeenAt = now.AddHours(-3) }.Save(ct);
        var s3 = await new Sensor { Id = "sensor-bed-3", DisplayName = "Bed 3 Sensor", PlotId = bed3.Id, Capabilities = caps, LastSeenAt = now.AddHours(-1) }.Save(ct);

        await new Reading { SensorId = s1.Id, PlotId = bed1.Id, SoilHumidity = 28.5, TemperatureC = 23.8, SampledAt = now.AddHours(-4) }.Save(ct);
        await new Reading { SensorId = s3.Id, PlotId = bed3.Id, SoilHumidity = 18.0, TemperatureC = 26.1, SampledAt = now.AddHours(-2) }.Save(ct);
        await new Reading { SensorId = s3.Id, PlotId = bed3.Id, SoilHumidity = 17.2, TemperatureC = 25.7, SampledAt = now.AddHours(-1) }.Save(ct);

        logger.LogInformation("Starter sensors and readings inserted – Bed 3 will nudge the team right away.");
    }
}
