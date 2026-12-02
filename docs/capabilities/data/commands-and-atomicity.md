---
type: REFERENCE
domain: data
title: "Commands, mutations, and atomic scopes"
audience: [ai-agents, developers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: not-yet-tested
  scope: docs/capabilities/data/commands-and-atomicity.md - authored against Wave 11 EntityContext.Atomic, ICommand, IPortableCommand, Entity.Mutate, CommandAttribute, and CommandEndpointController sources; v2.2 MutateOrInsert and conditional EntityMutator (DATA-0185) checked against Data.cs and EntityMutator.cs
---

# Commands, mutations, and atomic scopes

Coordinate multi-step Entity mutations with `EntityContext.Atomic(...)`, update counters or collections safely with `Entity.Mutate(...)`, and project `ICommand<TResult>` / `IPortableCommand<TResult>` directly to REST and MCP with `Idempotency-Key` replay protection.

## You need

| Piece | Package | Note |
|---|---|---|
| `EntityContext.Atomic`, `Hold`, `Transaction`, `Entity.Mutate`, `ICommand<T>`, `IPortableCommand<T>` | `Sylin.Koan.Data.Core` (built-in via `Sylin.Koan.App`) | owns held and coordinated transaction scopes, `EntityMutator<T>`, and `Outcome<T>` |
| One Entity store | `Sylin.Koan.Data.Connector.Sqlite` (supports `write.heldTransaction`) or any Data connector | `Atomic`, `SendPortable()`, and `Mutate()` work on both held and non-held stores |
| Auto-projected `[Command]` REST endpoints & `Idempotency-Key` (optional) | `Sylin.Koan.Web` | binds route + JSON body, enforces `[Access]`, and maps `Outcome<T>` to HTTP status/`Problem` |
| Auto-projected `[Command]` MCP tools (optional) | `Sylin.Koan.Mcp` | projects commands carrying `[Mcp]` or `[Tool]` with matching authorization |

## The constraint box

> **The constraint:** `EntityContext.Hold(...)` and strict `ICommand<T>.Send()` require a single
> route advertising `write.heldTransaction` (`SQLite`) and reject routes without holds; use
> `EntityContext.Atomic(...)`, `IPortableCommand<T>`, or `SendPortable()` when a command must run
> portably across MongoDB, Redis, `InMemory`, JSON, or SQLite. No Koan transaction scope creates
> distributed atomicity across two different providers or named sources. `Idempotency-Key` replay
> defaults to a 24-hour TTL in `ICommandIdempotencyStore` (process-local memory unless a remote
> `Sylin.Koan.Cache` tier is active).

## Choose the right concurrency primitive

| Primitive | Underlying mechanism | When to use |
|---|---|---|
| `await EntityContext.Atomic(async ct => ...)` | Native `Hold` on held-transaction stores; `TransactionGuarantee.Coordinated` deferred scope elsewhere; auto-commits on return and rolls back on throw | Multi-entity writes that should commit or roll back together across SQLite, Postgres, Mongo, or `InMemory` |
| `using (await EntityContext.Hold("name", ct))` | Native held transaction (`write.heldTransaction` required); reads see uncommitted writes; manual `await EntityContext.Commit(ct)` | Single held store when you need read-your-writes serializability under explicit commit control |
| `using (EntityContext.Transaction("name"))` | Deferred write queue (`Commit()` flushes `Save`/`Patch`/`Remove` together) | Batching writes cleanly when native holds are absent or unnecessary |
| `await Entity.Mutate(id, m => ...)` | Held transaction on held stores; bounded `[Version]` CAS retry loop (up to 16 attempts) elsewhere; no write at all when no operation changed the row | Atomic counter increments (`Inc`), property updates (`Set`, `SetIfDifferent`), conditional steps (`When`), or list mutations (`Append`, `RemoveItem`) |
| `await Entity.MutateOrInsert(id, seed, m => ...)` | Held transaction on held stores; elsewhere a conflict-aware `Insert` of `seed(id)` with the mutations applied when absent, and a bounded `[Version]` CAS retry (up to 32 attempts) when present or when a concurrent insert wins; plain `Upsert` where the adapter lacks insert-only | Counters, watermarks, and projections created on first touch, without a `Get` + `Insert` + `Mutate` retry loop |
| `ICommand<TResult>.Send(ct)` | Runs inside a strict `Hold` (unless `IPortableCommand<TResult>` or `[PortableCommand]`) | Single-store serialized commands with typed `Outcome<TResult>` (`Done` / `Refused` / `Failed`) |
| `ICommand<TResult>.SendPortable(ct)` | Native `Hold` when supported; coordinated deferred scope otherwise | Commands tested in `InMemory` or running on MongoDB/Redis/SQLite alike |

## Mutate counters, run atomic blocks, and project `[Command]`

```csharp
using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Annotations; // [Version]
using Koan.Data.Core;                     // EntityContext, Mutate, Get, Save
using Koan.Data.Core.Commands;            // ICommand<T>, IPortableCommand<T>, Outcome<T>, Reason
using Koan.Data.Core.Model;               // Entity
using Koan.Mcp;                           // [Mcp]
using Koan.Web.Attributes;                // [Command]
using Koan.Web.Authorization;             // [Access]

public class Order : Entity
{
    public string CustomerId { get; set; } = "";
    public decimal Balance { get; set; }
    public bool Refunded { get; set; }
    public List<string> Notes { get; set; } = [];

    [Version]
    public long Version { get; set; }
}

// 1. Typed CAS/held mutation without manual Get/Save retry loops:
var updated = await Order.Mutate("ord-1", m => m
    .Set(o => o.Refunded, true)
    .Inc(o => o.Balance, -25m)
    .Append(o => o.Notes, "Partial refund"), ct);

// 1b. Create on first touch, then mutate; conditional steps write nothing when nothing changed:
var counter = await Order.MutateOrInsert("ord-2",
    id => new Order { Id = id, CustomerId = "c-9" },
    m => m.Inc(o => o.Balance, 10m), ct);

await Order.Mutate("ord-2", m => m
    .SetIfDifferent(o => o.CustomerId, "c-9")                       // equal: no-op
    .When(o => !o.Refunded, w => w.Append(o => o.Notes, "Seen")), ct);

// 2. Multi-step atomic scope (uses native Hold on SQLite, coordinated scope elsewhere):
await EntityContext.Atomic(async token =>
{
    var order = await Order.Get("ord-1", token);
    if (order is not null)
    {
        order.Notes.Add("Settled");
        await order.Save(token);
    }
}, ct);

// 3. Portable command projected simultaneously to POST /api/orders/{OrderId}/refund and MCP:
[Command("POST /api/orders/{OrderId}/refund", IdempotencyTtlSeconds = 3600)]
[Access(write: "role:support")]
[Mcp("Issue a refund against a settled order")]
public sealed record RefundOrder(
    string OrderId,
    [Range(0.01, 100000)] decimal Amount,
    [Required] string Note) : IPortableCommand<Order>
{
    public async Task<Outcome<Order>> Run(CancellationToken ct)
    {
        var order = await Order.Get(OrderId, ct);
        if (order is null)
            return new Outcome<Order>.Refused(Reason.Absent($"Order '{OrderId}' was not found."));

        if (order.Refunded)
            return new Outcome<Order>.Refused(Reason.Conflict("already-refunded", "Order was already refunded."));

        order.Refunded = true;
        order.Balance -= Amount;
        order.Notes.Add(Note);
        var saved = await order.Save(ct);
        return new Outcome<Order>.Done(saved);
    }
}

// In-process invocation uses the same transaction and Refusal semantics:
var outcome = await new RefundOrder("ord-1", 10m, "Damaged box").SendPortable(ct);
```

## HTTP `[Command]` contract and `Idempotency-Key`

- `[Command("POST /api/...")]` (supports `POST`, `PUT`, `PATCH`, `DELETE`, defaulting to `POST`) projects a controller automatically without hand-written controller classes or DTOs.
- Route parameters (`{OrderId}`) bind automatically alongside JSON body fields; DataAnnotations and `FieldAccess` rules apply before `Run(ct)` executes.
- Sending an `Idempotency-Key` header caches completed responses scoped to `(command, subject, key)` and replays identical requests with `Idempotent-Replayed: true`, returning `409 Conflict` (`idempotency-in-progress` or `idempotency-conflict`) on concurrent in-flight duplicates or payload mismatches.
- Set `StrictHold = true` on `[Command(...)]` when the command must refuse execution unless the active route supports native `write.heldTransaction`.
- MVC filter attributes on the command record (`ActionFilterAttribute`, `[ServiceFilter]`, `[ResponseCache]`, any `IFilterMetadata`) run on its projected endpoint, after `[Authorize]` and the access gate ([WEB-0097](../../decisions/WEB-0097-conditional-get-markdown-syndication-svg-cards-and-command-filters.md)).
- A value-type `TResult` (`ICommand<bool>`) projects under the JIT; under NativeAOT the route refuses with a `NotSupportedException` asking for a reference-type result.

## `Mutate` and `MutateOrInsert` details

- `Mutate` returns `null` when the row does not exist (and inside a deferred `EntityContext.Transaction`, where the
  change is queued). When every operation reports no change (`SetIfDifferent` with an equal value, a `When` whose
  predicate is false), it returns the loaded row and performs no store write, so `[Timestamp]` and `[Version]` do not
  move.
- `MutateOrInsert(id, seed, configure)` builds `seed(id)`, applies `configure` to it, and inserts it. Both verbs have
  a `partition` overload: `null` inherits the ambient partition and `""` targets the base container
  ([DATA-0185](../../decisions/DATA-0185-version-fenced-moves-subpartitions-and-exact-bootstrap-import.md)).
- An entity without `[Version]` on a store without `write.heldTransaction` has no compare-and-set to retry on, so
  concurrent writers can still lose updates there. Koan logs one data warning per entity type when that happens.
  Add `[Version]` when concurrent `Mutate` calls on such a store must not lose updates.

## Do not, at this level

- Do not call `EntityContext.Commit()` inside `EntityContext.Atomic(...)` or inside `ICommand<T>.Run(...)` — returning cleanly commits, and throwing or returning `Outcome.Refused` rolls back.
- When `Lifecycle.Emits(...)`, `Lifecycle.EmitsOnRemove(...)`, or `Lifecycle.Enqueue<TJob>(...)` runs inside an uncommitted durable DB transaction (`EntityContext.Atomic` / `Hold`), Koan enlists `KoanOutboxEntry` rows in the same transaction (`Koan:Data:Outbox` / `OutboxOptions`) and dispatches them post-commit (with `IKoanOutboxProcessor.FlushPendingAsync` and background recovery).
- Do not write an MVC controller that manually parses bodies and calls `await cmd.Send(ct)` when `[Command(...)]` projects the route, validation, OpenAPI schema, MCP tool, and `Idempotency-Key` replay automatically.
- Do not wrap operations across two different providers or named sources in `Atomic(...)` expecting distributed two-phase commit.

## Read next

- [Entity capability hooks](entities.md) — `EntityContext` routing and transaction summary
- [Entity state machines](state-machines.md) — declarative `Lifecycle.States(...)` transitions
- [Truthful OpenAPI 3.1 contracts](../web/openapi.md) — how `[Command]` and `Idempotency-Key` project into `/openapi/v1.json`
- [Entity HTTP API](../web/entity-api.md) — `Refusal` to `Problem` mapping on REST routes
