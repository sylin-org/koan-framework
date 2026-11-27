using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Mcp;
using Koan.Web.Authorization;

namespace GardenCoop.Models;

public enum ReminderStatus
{
    Idle,
    Active,
    Acknowledged
}

[Access(read: Access.Authenticated, write: Access.Authenticated)]
[Mcp("Garden bed watering reminder", Name = "reminder")]
[StreamChanges(Route = "api/garden/reminders/stream")]
public sealed class Reminder : Entity
{
    [Parent(typeof(Plot))]
    public string PlotId { get; set; } = "";

    [Parent(typeof(Member))]
    public string? MemberId { get; set; }

    public ReminderStatus Status { get; set; } = ReminderStatus.Idle;

    public string Notes { get; set; } = "";

    public static async Task<Reminder?> ActiveForPlot(string plotId, CancellationToken ct = default)
        => (await Reminder.Query(r => r.PlotId == plotId && r.Status == ReminderStatus.Active, ct)).FirstOrDefault();

    public Task<Reminder> Activate(string notes, CancellationToken ct = default)
    {
        Status = ReminderStatus.Active;
        Notes = notes;
        return this.Save(ct);
    }

    public Task<Reminder> Acknowledge(string notes, CancellationToken ct = default)
    {
        Status = ReminderStatus.Acknowledged;
        Notes = notes;
        return this.Save(ct);
    }

    [Mcp("Acknowledge a watering reminder once the plot has been watered")]
    public Task<Reminder> MarkWatered(string? notes = null, CancellationToken ct = default)
        => Acknowledge(string.IsNullOrWhiteSpace(notes) ? "Watered via Garden Steward." : notes.Trim(), ct);
}
