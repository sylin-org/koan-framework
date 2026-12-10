using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Lifecycle;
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

[Access(read: Access.Authenticated, write: Access.Authenticated, remove: "is:admin")]
[Mcp("Garden bed watering reminder", Name = "reminder")]
[StreamChanges(Route = "api/garden/reminders/stream")]
public class Reminder : Entity, IConfiguredEntity
{
    [Parent<Plot>]
    public string PlotId { get; set; } = "";

    [Parent<Member>]
    public string? MemberId { get; set; }

    public ReminderStatus Status { get; set; } = ReminderStatus.Idle;

    public string Notes { get; set; } = "";

    public static void Configure() =>
        Reminder.Lifecycle.States(r => r.Status, s => s
            .On("activate", [ReminderStatus.Idle, ReminderStatus.Active, ReminderStatus.Acknowledged], ReminderStatus.Active)
            .On("acknowledge", [ReminderStatus.Active, ReminderStatus.Acknowledged], ReminderStatus.Acknowledged));

    public static Task<Reminder?> ActiveForPlot(string plotId, CancellationToken ct = default)
        => Reminder.Where(r => r.PlotId == plotId && r.Status == ReminderStatus.Active).First(ct);

    public Task<Reminder> Activate(string notes, CancellationToken ct = default)
    {
        if (Status == ReminderStatus.Idle)
        {
            Status = ReminderStatus.Active;
            Notes = notes;
            return this.Save(ct);
        }

        return this.Transition("activate", r => r.Notes = notes, ct);
    }

    public Task<Reminder> Acknowledge(string notes, CancellationToken ct = default)
        => this.Transition("acknowledge", r => r.Notes = notes, ct);

    [Mcp("Acknowledge a watering reminder once the plot has been watered")]
    public Task<Reminder> MarkWatered(string? notes = null, CancellationToken ct = default)
        => Acknowledge(string.IsNullOrWhiteSpace(notes) ? "Watered via Garden Steward." : notes.Trim(), ct);
}
