---
type: REFERENCE
domain: data
title: "Entity state machines and commit-safe lifecycle"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: not-yet-tested
  scope: docs/capabilities/data/state-machines.md - authored against Wave 12 EntityStateMachine, EntityLifecycleBuilder, EntityStateTransitionConvention, DescriptorMapper, EntityEventGatewayExtensions, EntityLifecycleJobExtensions, and EntityScheduleAccessor sources
---

# Entity state machines and commit-safe lifecycle

Declare an `Entity`'s valid states, named transition verbs, guards, access gates, recurring schedules, and post-commit events or jobs once in `Configure()` — and let Data, REST, and MCP enforce and project the exact same state machine.

## You need

| Piece | Package | Note |
|---|---|---|
| `IConfiguredEntity`, `Lifecycle.Rule`, `Lifecycle.States`, `TEntity.States`, `Transition` | `Sylin.Koan.Data.Core` (built-in via `Sylin.Koan.App`) | validates initial states, edges, guards, and stamps on every write path |
| Commit-safe lifecycle events (optional) | `Sylin.Koan.Communication` | adds `.Emits(...)` and `.EmitsOnRemove(...)` on `Lifecycle` and transition rules |
| Commit-safe job enqueue & recurring entity schedules (optional) | `Sylin.Koan.Jobs` | adds `.Enqueue<TJob>(...)` and `TEntity.Schedule.Every(...)` |
| Auto-projected `POST /api/{entities}/{id}/{verb}` routes (optional) | `Sylin.Koan.Web` | skips `[Declared]` controllers unless an explicit action is written |
| Auto-projected `{entity}_{verb}` MCP tools (optional) | `Sylin.Koan.Mcp` | honors `[Mcp]`, transition `access:`, `EntityAccess<T>`, and `[Privileged]` redaction |
| Durable persistence | one Data connector, e.g. `Sylin.Koan.Data.Connector.Sqlite` | required for persisted entity and job state |

## The constraint box

> **The constraint:** `Lifecycle.States(...)` enforces initial states on insert, `(from, to)`
> transitions, `guard` predicates, and `access` gates across `Save()`, `Insert()`, `Patch()`,
> `UpsertMany()`, `Batch()`, `Transition()`, REST, and MCP — rejecting illegal moves with `409` /
> `422` `Refusal`s. Inside an active durable DB transaction (`EntityContext.Atomic` / `Hold`), `.Emits(...)`,
> `.EmitsOnRemove(...)`, and `.Enqueue<TJob>(...)` enlist `KoanOutboxEntry` rows into the same
> transaction (`OutboxOptions` `Koan:Data:Outbox`) for crash-recoverable post-commit dispatch via
> `IKoanOutboxProcessor.FlushPending` (falling back to `AfterCommitWithContext` on non-durable
> stores), without inventing distributed two-phase commit across external brokers. `EntityModerationController` is
> retired; use `EntityController<T>` + `Lifecycle.States(...)`.

## Declare a state machine, rules, and bridges

```csharp
using System.ComponentModel.DataAnnotations;
using Koan.Core;                           // IConfiguredEntity
using Koan.Data.Abstractions.Annotations;  // [Version]
using Koan.Data.Core;                      // Lifecycle, Transition, States, EntityContext
using Koan.Data.Core.Model;                // Entity, Emits, EmitsOnRemove, Enqueue, Schedule
using Koan.Jobs;                           // IKoanJob<T>, JobContext

public enum TicketStatus
{
    Open,
    Triaged,
    Resolved,
    Closed
}

public sealed record TicketResolved(string TicketId, TicketStatus PriorStatus);
public sealed record TicketRemoved(string TicketId);

public sealed class TriageTicketJob : Entity, IKoanJob<TriageTicketJob>
{
    public string TicketId { get; set; } = "";

    public static Task Execute(TriageTicketJob job, JobContext ctx, CancellationToken ct)
        => ctx.Step("classify", async token =>
        {
            await Ticket.Transition(job.TicketId, "resolve", t => t.Resolution = "Auto-triaged", token);
        }, ct);
}

public class Ticket : Entity, IConfiguredEntity
{
    [Required]
    public string Title { get; set; } = "";
    public TicketStatus Status { get; set; } = TicketStatus.Open;
    public string? Resolution { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }

    [Version]
    public long Version { get; set; }

    public static void Configure()
    {
        Ticket.Lifecycle
            .Rule(t => t.Title, t => t.Title.Trim().Length >= 3, "Title must be at least 3 characters.")
            .EmitsOnRemove(ctx => new TicketRemoved(ctx.Current.Id))
            .States(t => t.Status, s => s
                .Initial(TicketStatus.Open)
                .Word(status => status.ToString().ToLowerInvariant())
                .On("triage", from: TicketStatus.Open, to: TicketStatus.Triaged)
                    .Enqueue(ctx => new TriageTicketJob { TicketId = ctx.Current.Id })
                .On("resolve",
                    from: [TicketStatus.Open, TicketStatus.Triaged],
                    to: TicketStatus.Resolved,
                    access: "role:agent",
                    guard: t => !string.IsNullOrWhiteSpace(t.Resolution),
                    guardMessage: "Resolution note is required before resolving.",
                    stamp: t => t.ResolvedAt = EntityContext.Clock.GetUtcNow())
                    .Emits(ctx => new TicketResolved(ctx.Current.Id, ctx.Prior!.Status))
                .On("close", from: TicketStatus.Resolved, to: TicketStatus.Closed));

        Ticket.Schedule.Every(
            "00:15:00",
            where: t => t.Status == TicketStatus.Open,
            action: (ticket, token) => ticket.Transition("triage", ct: token));
    }
}

// Create at an allowed initial state and transition by verb:
var ticket = await new Ticket { Title = "Printer offline" }.Save(ct);
var resolved = await ticket.Transition("resolve", t => t.Resolution = "Restarted spooler", ct);

// Or transition by id (executes inside a held transaction or [Version] CAS retry loop):
var closed = await Ticket.Transition(resolved.Id, "close", ct: ct);

// Inspect declared transitions or allowed next transitions for a caller:
var allTransitions = Ticket.States.All;
var nextForTicket = await Ticket.States.AllowedFor(ticket, ct: ct);
```

## REST and MCP auto-projection

- **REST (`Sylin.Koan.Web`):** Non-`[Declared]` `EntityWriteController<T>` / `EntityController<T>` controllers automatically expose `POST /api/{entities}/{id}/{verb}` for each verb declared in `Lifecycle.States(...)`. Requests honor `If-Match` concurrency, transition `access:` gates, `EntityAccess<T>` `Update` constraints, and optional JSON field updates, returning `200 OK` with the updated entity or `409` / `422` / `403` `Problem`. Any verb implemented explicitly on the controller overrides the auto-projected route.
- **MCP (`Sylin.Koan.Mcp`):** `[Mcp]` entities with `AllowMutations = true` project `{entity}_{verb}` tools governed by the same `access:` gate, `EntityAccess<T>` rules, and `[Privileged]` redaction.

## Do not, at this level

- Do not hand-write `BeforeUpsert` transition tables when `Lifecycle.States(...)` can declare initial states, guards, stamps, REST routes, and MCP tools together.
- Do not call `Events.Raise` or `Job.Submit` inside `BeforeUpsert` — use `.Emits(...)`, `.EmitsOnRemove(...)`, or `.Enqueue<TJob>(...)` so side effects wait for transaction commit.
- Do not inherit the retired `EntityModerationController` — use `EntityController<T>` + `Lifecycle.States(...)`.

## Read next

- [Entity capability hooks](entities.md) — lifecycle phases and context scopes
- [Commands and atomicity](commands-and-atomicity.md) — `EntityContext.Atomic(...)`, `Entity.Mutate(...)`, and `[Command]` endpoints
- [Background jobs](../work/background-jobs.md) — `IKoanJob<T>`, `JobContext.Step`, and `Entity.Schedule.Every(...)`
- [Entity events and transport](../work/events-and-transport.md) — event subscribers and channels
- [Entity lifecycle reference](../../reference/data/entity-lifecycle.md) — complete hook ordering and failure semantics
