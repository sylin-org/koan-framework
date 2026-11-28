using System.ComponentModel.DataAnnotations;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Mcp;

namespace KoanAgentApp;

public enum TicketStatus { Open, Resolved }

[Mcp("Support ticket", Name = "ticket")]
[Searchable]
public class Ticket : Entity, IConfiguredEntity
{
    [Required, MaxLength(160), Searchable(Weight = 2.0)]
    public string Subject { get; set; } = "";

    [Searchable]
    public string Body { get; set; } = "";

    public TicketStatus Status { get; set; } = TicketStatus.Open;

    public string? Resolution { get; set; }

    public static void Configure() => Ticket.Lifecycle.States(t => t.Status, s => s
        .Initial(TicketStatus.Open)
        .On("resolve", TicketStatus.Open, TicketStatus.Resolved));
}
