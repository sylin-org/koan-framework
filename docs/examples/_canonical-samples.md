---
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
type: GUIDE
domain: framework
audience: [developers, architects, maintainers]
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: front matter normalized against the docs lint; prose not re-verified
---

# Canonical Code Samples

Use these snippets across docs to keep examples consistent and drift-free.

## Minimal Program.cs

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();
```

## Entity model and CRUD

```csharp
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Completed { get; set; }
}

// Create
var todo = await new Todo { Title = "Buy milk" }.Save();

// Read by id
var loaded = await Todo.Get(todo.Id);

// Update
loaded.Completed = true;
await loaded.Save();

// Remove
await loaded.Remove();
```

## Controller (EntityController)

```csharp
[Route("api/[controller]")]
public class TodosController : EntityController<Todo>;
```

## Streaming, composable scopes, and paging (`DATA-0174`)

```csharp
await foreach (var item in Todo.Where(t => !t.Completed).Sort("Title").Stream(batchSize: 250, ct))
{
    // process
}

var urgent = await Todo.Where(t => !t.Completed).Sort("-Priority").First(ct);
var page   = await Todo.Where(t => !t.Completed).Page(1, 50, ct);
var purged = await Todo.Where(t => t.Completed).Remove(ct);
```

## Model annotations, state machines, and atomic mutations (`DATA-0173`–`0178`, `SEC-0041`)

```csharp
[Searchable]
public class Ticket : Entity, IConfiguredEntity
{
    [Trim, Required]
    public string Title { get; set; } = "";

    [Unique]
    public string Code { get; set; } = "";

    [Parent<Project>(OnDelete = DeleteBehavior.Restrict)]
    public int ProjectId { get; set; }

    [Ttl, ExpiresAfter("30d")]
    public DateTimeOffset ExpiresAt { get; set; }

    [Secret]
    public string? WebhookSecret { get; set; }

    public TicketStatus Status { get; set; } = TicketStatus.Open;

    public static void Configure() => Lifecycle.States(t => t.Status, s => s
        .Initial(TicketStatus.Open)
        .On("close", from: TicketStatus.Open, to: TicketStatus.Closed, access: "is:agent"));
}

await EntityContext.Atomic(async token =>
{
    await Ticket.Mutate(ticketId, m => m.Set(t => t.Title, "Updated"), token);
}, ct: ct);
```

## Portable `[Command]` endpoint and `MediaRef` (`DATA-0177`, `STOR-0012`)

```csharp
[Command("POST /api/tickets/{TicketId}/escalate"), Mcp("Escalate a ticket")]
public sealed record EscalateTicket(string TicketId) : ICommand<Ticket>
{
    public async Task<Outcome<Ticket>> Run(CancellationToken ct)
    {
        if (await Ticket.Get(TicketId, ct) is not { } ticket)
            return new Outcome<Ticket>.Refused(Reason.Absent("Ticket not found."));
        await ticket.Save(ct);
        return new Outcome<Ticket>.Done(ticket);
    }
}

var avatar = await MediaRef.Upload(stream, "avatar.jpg", "image/jpeg", ct: ct);
Uri url    = await avatar.Url("card", ct: ct);
```

## Integration test host (`TEST-0003`)

```csharp
await using var host = await KoanWebTestHost.Start();
var client = host.AsUser("alice", roles: ["agent"], tenantId: "acme");
host.AdvanceTime(TimeSpan.FromHours(1));
```

## AI usage (Ai facade)

```csharp
using Koan.AI;

[ApiController]
[Route("api/chat")]
public class ChatController : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Chat([FromBody] string input, CancellationToken ct)
    {
        var reply = await Ai.Chat(input, ct);
        return Ok(reply);
    }
}
```
