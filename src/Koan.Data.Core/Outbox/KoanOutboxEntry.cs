using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Outbox;

/// <summary>
/// Durable transactional outbox record enlisted atomically alongside entity mutations.
/// </summary>
[FrameworkEntity]
public class KoanOutboxEntry : Entity, IAmbientExempt
{
    public string Kind { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public Dictionary<string, string>? CapturedCarriers { get; set; }
    public string? RouteSource { get; set; }
    public string? RouteAdapter { get; set; }
    public string? RoutePartition { get; set; }

    [Index(Group = "ix_outbox_pending", Order = 0)]
    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;

    [Index(Group = "ix_outbox_pending", Order = 1)]
    public DateTimeOffset VisibleAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public string? Owner { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public Guid Revision { get; set; }
}
