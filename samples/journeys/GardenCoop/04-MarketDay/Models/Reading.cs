using System.ComponentModel.DataAnnotations;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Analytics;
using Koan.Data.Core;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Data.Core.Sorting;
using Koan.Mcp;
using Koan.Web.Authorization;

namespace GardenCoop.Models;

[Access(read: Access.Authenticated, write: Access.Authenticated)]
[Mcp("Sensor soil humidity and temperature readings", Name = "reading")]
public sealed class Reading : Entity, IConfiguredEntity
{
    public const int WindowSize = 8;
    public const double DrySoilThreshold = 20.0;
    public const string MoistureByPlotQuestion = "garden.reading.moisture-by-plot";

    public string? SensorSerial { get; set; }

    [Parent(typeof(Sensor))]
    public string SensorId { get; set; } = "";

    [Parent(typeof(Plot))]
    public string? PlotId { get; set; }

    [Range(0, 100)]
    public double SoilHumidity { get; set; }

    public double? TemperatureC { get; set; }

    public DateTimeOffset SampledAt { get; set; } = DateTimeOffset.UtcNow;

    public static async Task<Reading[]> Recent(string plotId, int take = WindowSize, CancellationToken ct = default)
    {
        var boundedTake = Math.Clamp(take, 1, 100);
        var query = QueryDefinition.All
            .WithSort<Reading>("-SampledAt")
            .WithPagination(1, boundedTake);
        var items = await Reading.Query(r => r.PlotId == plotId, query, ct);
        return items.ToArray();
    }

    public static void Configure()
    {
        if (!Analytics.Of<Reading>().Questions.Contains(MoistureByPlotQuestion))
        {
            Analytics.Question<Reading>(
                MoistureByPlotQuestion,
                q => q.By(r => r.PlotId).Average(r => r.SoilHumidity));
        }

        Reading.Lifecycle
            .BeforeUpsert(async ctx =>
            {
                ctx.ProtectAll();
                ctx.AllowMutation(nameof(Reading.SensorId));
                ctx.AllowMutation(nameof(Reading.PlotId));
                var reading = ctx.Current;
                var ct = ctx.CancellationToken;

                if (!string.IsNullOrWhiteSpace(reading.SensorSerial))
                {
                    var sensor = await Sensor.Ensure(reading.SensorSerial, ct);

                    sensor.LastSeenAt = reading.SampledAt;
                    sensor.Capabilities |= SensorCapabilities.SoilHumidity;
                    if (reading.TemperatureC.HasValue)
                    {
                        sensor.Capabilities |= SensorCapabilities.Temperature;
                    }
                    await sensor.Save(ct);

                    reading.SensorId = sensor.Id;
                    reading.PlotId = sensor.PlotId;
                }

                return EntityLifecycleResult.Proceed();
            })
            .AfterUpsert(async ctx =>
            {
                var reading = ctx.Current;
                var ct = ctx.CancellationToken;

                var plotId = reading.PlotId;
                if (string.IsNullOrWhiteSpace(plotId))
                {
                    var sensor = await Sensor.Get(reading.SensorId, ct);
                    var serial = sensor?.Id ?? "unknown";
                    Console.WriteLine($"[Journal] Reading {reading.Id} arrived for sensor {serial}, but no plot binding exists yet.");
                    return;
                }

                var recent = await Reading.Recent(plotId, WindowSize, ct);
                if (recent.Length == 0)
                {
                    return;
                }

                var average = recent.Average(r => r.SoilHumidity);
                var active = await Reminder.ActiveForPlot(plotId, ct);

                if (average < DrySoilThreshold)
                {
                    if (active is null)
                    {
                        var plot = await Plot.Get(plotId, ct);
                        if (plot is null)
                        {
                            return;
                        }

                        await new Reminder
                        {
                            PlotId = plotId,
                            MemberId = plot.MemberId
                        }.Activate($"Low soil humidity (avg={average:F1}) – consider watering today.", ct);
                    }
                }
                else if (active is not null)
                {
                    await active.Acknowledge("Soil humidity back above threshold.", ct);
                }
            });
    }
}
