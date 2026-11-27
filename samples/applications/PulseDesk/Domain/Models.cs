using System.ComponentModel.DataAnnotations;
using Koan.Canon;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.AI.Attributes;
using Koan.Data.Analytics;
using Koan.Data.Core.Model;
using Koan.Mcp;

namespace PulseDesk.Domain;

public enum TicketPriority
{
    Low,
    Normal,
    High,
    Critical
}

public enum TicketStatus
{
    Open,
    Triaged,
    NeedsHumanReview,
    Quarantined,
    Resolved
}

public sealed record TriageResolution(
    string Summary,
    string SuggestedReply,
    string RootCause,
    string ActionPlan,
    double GroundingScore,
    bool Quarantined);

[Mcp("Customer profile", Name = "customer")]
public sealed class Customer : CanonEntity
{
    [MatchKey, Trim, Lowercase]
    public string Email { get; set; } = "";

    [Trim]
    public string Name { get; set; } = "";

    [Pii]
    public string? Phone { get; set; }

    public string PlanTier { get; set; } = "Standard";

    public override void OnIntake()
    {
        Phone = string.IsNullOrWhiteSpace(Phone)
            ? null
            : new string(Phone.Where(c => c == '+' || char.IsDigit(c)).ToArray());
    }
}

[Embed("{Subject}\n{Body}", Model = "all-MiniLM-L6-v2", Dimensions = 384)]
[StreamChanges]
[Mcp("Customer support ticket", Name = "ticket")]
public sealed class Ticket : Entity, IConfiguredEntity
{
    [Required, MaxLength(180)]
    public string Subject { get; set; } = "";

    [Required, MaxLength(4000)]
    public string Body { get; set; } = "";

    public string CustomerEmail { get; set; } = "";
    public TicketPriority Priority { get; set; } = TicketPriority.Normal;
    public TicketStatus Status { get; set; } = TicketStatus.Open;
    public TriageResolution? Resolution { get; set; }

    [Version]
    public long Version { get; set; }

    public static void Configure()
    {
        Analytics.Question<Ticket>("tickets-by-status", q => q.By(t => t.Status).Count());
        Analytics.Question<Ticket>("tickets-by-priority", q => q.By(t => t.Priority).Count());
    }
}
