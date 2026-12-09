---
type: RECIPE
recipe: model-workflows-and-states
title: "Model workflows, state machines, and idempotent commands"
domain: data
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  status: source-verified
  scope: docs/recipes/model-workflows-and-states.md - aligned with Koan 2.0 Lifecycle.States, Entity.Mutate, EntityContext.Atomic, and [Command] endpoints
gets_you: "An Entity with declared state transitions, automatic HTTP and MCP transition verbs, commit-safe side effects, and idempotent write commands."
works_if: "Your domain objects move through named states (draft, submitted, approved, archived) or need multi-step atomic writes."
costs: "Nothing extra to operate. State rules, transitions, and idempotency live inside the application."
ingredients:
  - "one | state machines, EntityContext.Atomic, and Entity.Mutate | Sylin.Koan.Data.Core"
  - "one | automatic POST /api/{entities}/{id}/{verb} and [Command] endpoints | Sylin.Koan.Web"
  - "optional | automatic {entity}_{verb} and command MCP tools | Sylin.Koan.Mcp"
  - "optional | commit-safe .Emits(...) and .EmitsOnRemove(...) domain events | Sylin.Koan.Communication"
  - "optional | commit-safe .Enqueue<TJob>(...) background work | Sylin.Koan.Jobs"
---

# Model workflows, state machines, and idempotent commands

Declare the states and named verbs once on the Entity (`Lifecycle.States`), and Koan enforces valid
transitions everywhere — in code, over HTTP (`POST /api/{entities}/{id}/{verb}`), and in MCP
(`{entity}_{verb}`).

## When this is the answer

"Tickets move from open to resolved to archived, and only stewards can resolve." "Refunds must be
idempotent and update two Entities together." "Notify billing only after the approval actually commits."

Two boundaries separate a clean workflow from ad-hoc `if` statements scattered across controllers:

- **State transitions belong to the Entity (`Lifecycle.States`).** Putting status checks only in a
  controller lets background jobs, commands, or MCP tools bypass them.
- **Side effects wait for commit via the transactional Outbox.** Raising an event or enqueueing a
  job before a held or deferred transaction commits emits work for state that later rolls back.
  `.Emits(...)`, `.EmitsOnRemove(...)`, and `.Enqueue<TJob>(...)` enlist `KoanOutboxEntry` rows inside
  an active durable DB transaction (`EntityContext.Atomic` / `Hold`, configured via `OutboxOptions`
  `Koan:Data:Outbox`, dispatched post-commit and recoverable via `IKoanOutboxProcessor.FlushPending`),
  falling back to `AfterCommitWithContext` on non-durable stores.

## Assembly

Declare the Entity with `IConfiguredEntity` so its state machine lives beside the model (or register
inside `AddKoan(() => ...)`):

```csharp
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

public enum TicketStage { Open, Resolved, Archived }

[Mcp("Support tickets")]
public class CaseTicket : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";
    public TicketStage Stage { get; set; } = TicketStage.Open;
    public string? Resolution { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }

    [Version]
    public long Version { get; set; }

    public static void Configure()
    {
        CaseTicket.Lifecycle.Rule(t => !string.IsNullOrWhiteSpace(t.Title), "Title is required.");

        CaseTicket.Lifecycle.States(t => t.Stage, sm => sm
            .Initial(TicketStage.Open)
            .Word(stage => stage.ToString().ToLowerInvariant())
            .On("resolve", TicketStage.Open, TicketStage.Resolved,
                access: "is:steward",
                guard: t => !string.IsNullOrWhiteSpace(t.Resolution),
                guardMessage: "Provide a resolution before resolving.",
                stamp: t => t.ResolvedAt = DateTimeOffset.UtcNow)
                .Emits(ctx => new TicketResolved(ctx.Current.Id, ctx.Prior!.Stage, ctx.Current.Stage))
                .Enqueue(ctx => new NotifyTicketJob { TicketId = ctx.Current.Id })
            .On("archive", TicketStage.Resolved, TicketStage.Archived))
            .EmitsOnRemove(ticket => new TicketRemoved(ticket.Id));
    }
}
```

Inspect and invoke transitions directly in code:

```csharp
var available = await CaseTicket.States.AllowedFor(ticket, User, ct);
await ticket.Transition("resolve", t => t.Resolution = "Replaced faulty valve.", ct);
await CaseTicket.Transition(ticket.Id, "archive", ct);
```

When `Sylin.Koan.Web` is referenced, an `EntityController<CaseTicket>` (or `EntityWriteController<CaseTicket>`)
automatically projects `POST /api/casetickets/{id}/{verb}` (honoring `access`, `guard`, `stamp`, and
`If-Match` / `[Version]`). When `Sylin.Koan.Mcp` is referenced, the same rules project `{entity}_{verb}`
tools (`caseticket_resolve`, `caseticket_archive`) with the exact same `access` gate. `CaseTicket.Transition(id, verb, User)` and `AllowedFor(ticket, User)` ask
that gate too, so agent grants, `EntityAccess<T>` constraints and `owner` decide them as they decide the route.

### Atomic multi-step writes and `Entity.Mutate`

For single-row read-modify-write updates with concurrency safety (held transaction or bounded `[Version]`
CAS retries), use `Entity.Mutate`:

```csharp
await CaseTicket.Mutate(ticketId, m => m
    .Set(t => t.Resolution, "Verified fix")
    .Inc(t => t.RetryCount, 1), ct);
```

For multi-Entity operations that should use a native held transaction when the route supports
`IHeldTransactionProvider` (such as SQLite or PostgreSQL) and fall back cleanly to a coordinated
deferred transaction on other stores, use `EntityContext.Atomic`:

```csharp
await EntityContext.Atomic(async token =>
{
    var ticket = await CaseTicket.Get(ticketId, token);
    await ticket!.Transition("resolve", t => t.Resolution = "Credited", token);
    await new AuditEntry { TargetId = ticket.Id, Action = "resolve" }.Save(token);
}, ct);
```

### Idempotent write commands

When a workflow action crosses Entities or takes its own request payload, model it as an
`ICommand<TResult>` (or `IPortableCommand<TResult>` when it must run on stores without held
transactions) decorated with `[Command("POST /api/...")]`:

```csharp
using Koan.Data.Core.Commands;
using Koan.Web.Attributes;

[Command("POST /api/tickets/{TicketId}/escalate")]
[Mcp("Escalate a ticket to an on-call steward")]
public class EscalateTicket : IPortableCommand<string>
{
    public string TicketId { get; set; } = "";
    public string Note { get; set; } = "";

    public async Task<Outcome<string>> Run(CancellationToken ct)
    {
        var ticket = await CaseTicket.Get(TicketId, ct);
        if (ticket is null) return new Outcome<string>.Refused(Reason.Absent("Ticket not found."));
        await ticket.Transition("escalate", t => t.Resolution = Note, ct);
        return new Outcome<string>.Done(ticket.Id);
    }
}

// Execute in-process via SendPortable(ct) (or strict Send(ct) when StrictHold = true is required):
var outcome = await new EscalateTicket { TicketId = ticket.Id, Note = "Paged steward" }
    .SendPortable(ct);

// Set StrictHold = true on [Command(..., StrictHold = true)] or call .Send(ct) directly on an
// ICommand<T> when the store must guarantee a held transaction (writes refuse without Hold support).
```

Configure the transactional outbox behavior (`Auto` | `Enabled` | `Disabled`) under `Koan:Data:Outbox`:

```json
{
  "Koan": {
    "Data": {
      "Outbox": {
        "Mode": "Auto",
        "SweepInterval": "00:00:15",
        "MaxAttempts": 8
      }
    }
  }
}
```

Clients can send an `Idempotency-Key` header on `[Command]` endpoints (`IdempotencyTtlSeconds`
defaults to 86400 / 24 hours). Replaying the same key with the same payload returns the cached
response; reusing it with a different payload or while in flight returns a conflict.

Depth: [Entity Lifecycle reference](../reference/data/entity-lifecycle.md) ·
[Data reference](../reference/data/index.md).

## Prove it

1. **Behavior** — walk a record through its valid transitions via `POST /api/.../{id}/{verb}` and
   through MCP `{entity}_{verb}`, verifying `stamp` fields and `AllowedFor` match.
2. **Composition** — assert `.Emits(...)` / `.Enqueue<TJob>(...)` fire after commit, do **not**
   fire when an enclosing `EntityContext.Atomic(...)` rolls back, and recover pending
   `KoanOutboxEntry` rows via `await outboxProcessor.FlushPending(ct)` after a simulated crash;
   replay a `[Command]` request with the same `Idempotency-Key` and assert single execution.
3. **Correction** — attempt an invalid transition (wrong source state), a failed `guard`, and a
   caller missing the `access` gate; assert each refuses at the owning boundary (HTTP `409`/`403` and
   MCP structured refusal) with the stored state untouched.

## Boundaries

- Inside a held database transaction (`EntityContext.Hold` / `Atomic` on durable stores), `.Emits(...)`,
  `.EmitsOnRemove(...)`, and `.Enqueue<TJob>(...)` enlist `KoanOutboxEntry` rows in the same DB
  transaction so side effects survive process crashes after commit; on non-held floors (or
  `OutboxMode.Disabled`), Koan defers dispatch via `AfterCommitWithContext` in memory, so external
  consumers should still remain idempotent.
- Auto-projected `POST {id}/{verb}` routes appear on non-`[Declared]` / non-`[ExplicitEndpoints]`
  write controllers; `[Declared]` controllers explicitly control every action they expose.

## Interacts with

**Security and access.** Transition `access:` gates evaluate alongside Entity `[Access]` and
`EntityAccess<T>` — see [control who can do what](control-who-can-do-what.md).

**Background work.** `.Enqueue<TJob>(...)` on a transition triggers durable jobs only after the state
change commits — see [run work in background](run-work-in-background.md).
