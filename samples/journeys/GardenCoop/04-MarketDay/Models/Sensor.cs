using System.ComponentModel.DataAnnotations;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Web.Authorization;

namespace GardenCoop.Models;

[Flags]
public enum SensorCapabilities
{
    None = 0,
    SoilHumidity = 1,
    AirHumidity = 2,
    Temperature = 4,
    GpsLocation = 8
}

[Access(read: Access.Authenticated, write: "is:steward,is:admin", remove: "is:admin")]
public class Sensor : Entity<string>, IConfiguredEntity
{
    public string Serial => Id;

    public string DisplayName { get; set; } = "";

    [Parent<Plot>]
    public string? PlotId { get; set; }

    public SensorCapabilities Capabilities { get; set; } = SensorCapabilities.SoilHumidity | SensorCapabilities.Temperature;

    public DateTimeOffset? LastSeenAt { get; set; }

    public static async Task<Sensor> Ensure(string serial, CancellationToken ct = default)
    {
        var normalized = (serial ?? "").Trim();
        if (string.IsNullOrEmpty(normalized))
            throw new ValidationException("Sensor serial is required.");

        return await Sensor.Get(normalized, ct)
            ?? await new Sensor { Id = normalized, DisplayName = normalized }.Save(ct);
    }

    public static void Configure()
    {
        Sensor.Lifecycle.AfterUpsert(async ctx =>
        {
            var current = ctx.Current;
            var ct = ctx.CancellationToken;
            if (string.IsNullOrWhiteSpace(current.PlotId) || ctx.Prior?.PlotId == current.PlotId) return;

            var orphanReadings = await Reading.Where(r => r.SensorId == current.Id && r.PlotId == null).ToList(ct);
            if (orphanReadings.Count == 0) return;

            foreach (var reading in orphanReadings)
                reading.PlotId = current.PlotId;

            await orphanReadings.Save(ct);
        });
    }
}
