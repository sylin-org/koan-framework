---
id: DATA-0177
slug: entity-context-atomic-portable-commands-auto-command-endpoints-and-mutate
domain: Data
status: Accepted
date: 2026-11-27
title: Introduce EntityContext.Atomic, portable commands, auto-projected [Command] REST/MCP endpoints with Idempotency-Key, typed Entity.Mutate, and [SoftDelete]/[Version] hardening
related:
  - DATA-0166
  - DATA-0167
  - WEB-0086
  - ARCH-0141
---

# DATA-0177: Introduce EntityContext.Atomic, portable commands, auto-projected [Command] REST/MCP endpoints with Idempotency-Key, typed Entity.Mutate, and [SoftDelete]/[Version] hardening

## Context

Auditing Koan's multi-entity mutation, command, and concurrency primitives highlighted five developer friction points:

1. **Manual `Commit()` ceremony and non-SQL provider cliffs:** `EntityContext.Hold(...)` required manual `Commit()` calls and threw `NotSupportedException` on stores without `IHeldTransactionProvider` (`InMemory`, `MongoDB`, `Redis`, `Json`, `Couchbase`), while `EntityContext.Transaction(...)` (deferred) rejected `Patch`.
2. **Boilerplate around `ICommand<TResult>` exposure:** Exposing an `ICommand<TResult>` over HTTP and MCP required hand-writing a controller action, a duplicate input DTO, `this.Answer(await cmd.Send(ct))`, and custom idempotency checks.
3. **Last-writer-wins read-modify-write races on partial updates:** Incrementing counters or appending list items required manual `Get` + `Upsert` loops without a typed atomic/CAS helper.
4. **`[SoftDelete]` bypass in `DeleteIf` (`ConditionalDeleteAsync`):** Conditional deletes executed physical `DELETE` statements even when `[SoftDelete]` was active.
5. **`[Version]` bypass in `UpsertMany` and `Batch().Save()`:** Optimistic concurrency tokens were enforced on single `Upsert` calls but silently skipped during batch and multi-item saves.

**The business sentence:** run multi-step work inside `await EntityContext.Atomic(async ct => ...)`, decorate a command record with `[Command("POST /api/orders/{OrderId}/refund"), Mcp("...")]` to project it across REST and MCP with `Idempotency-Key` protection, mutate fields safely via `await Post.Mutate(id, m => m.Inc(p => p.Views))`, and trust `[SoftDelete]` and `[Version]` across every write path.

```csharp
[Command("POST /api/orders/{OrderId}/refund"), Access(write: "role:support"), Mcp("Issue an order refund")]
public record RefundOrder(string OrderId, decimal Amount, string Reason) : ICommand<Order>
{
    public async Task<Outcome<Order>> Run(CancellationToken ct) { ... }
}

await Post.Mutate(postId, m => m.Inc(p => p.Views, 1), ct);
```

## Decision

1. **Add `EntityContext.Atomic(...)`, `IPortableCommand<TResult>`, `SendPortable(...)`, and deferred `Patch` tracking.**
   - `EntityContext.Atomic` opens a native `Hold` when `IHeldTransactionProvider` is supported and falls back to a coordinated deferred `EntityContext.Transaction` on non-hold stores (`InMemory`, `Mongo`, `Redis`, `Json`, `Couchbase`), auto-committing on completion and rolling back on refusal or exception.
   - Plain `ICommand<T>.Send()` preserves its strict `write.heldTransaction` contract (`DATA-0167`), while `IPortableCommand<T>`, `SendPortable()`, and `[Command]` (`StrictHold = false` by default) execute portably across both held and non-held stores.
   - `Data.Patch` and `Data.PatchCopy` participate in deferred `EntityContext.Transaction` scopes (`TrackPatch` / `TrackPatchCopy`).
2. **Introduce `[Command(route)]` in `Koan.Web` with automatic REST, MCP, and `Idempotency-Key` support.** `CommandEndpointController<TCommand, TResult>` (registered via MVC `IApplicationFeatureProvider` and `IControllerModelConvention` — zero inline endpoints) binds route + body values into `TCommand`, enforces `[Access]` / `[Open]` / `[Tool]` / `[Mcp]` metadata across HTTP and `RouteTools`, replays duplicate `Idempotency-Key` requests via `ICommandIdempotencyStore` (`ICacheClient` + bounded memory), and maps `Outcome<TResult>` via `Answers.Answer`.
3. **Add typed `Entity.Mutate(id, Action<EntityMutator<TEntity>>)` (`Set`, `Inc`, `Append`, `RemoveItem`).** Executes inside a native `Hold` on held-transaction stores or a bounded `[Version]` CAS retry loop on non-held stores (and defers cleanly inside `EntityContext.Transaction`).
4. **Enforce `[SoftDelete]` in `ConditionalDeleteAsync` and `[Version]` in `UpsertMany` and `Batch().Save()`.** `ConditionalDeleteAsync` lowers non-bypassed `[SoftDelete]` deletes through `ConditionalReplaceAsync` with `_notYetDeleted` guards, while `PersistPreparedMany` and `BatchInterceptor` advance and CAS-verify `[Version]` tokens (restoring in-memory tokens on failure).

## Consequences

- **Positive:** Multi-step atomic scopes, commands, and counters work seamlessly across SQLite, Postgres, MongoDB, and `InMemory` unit tests without controller or DTO ceremony.
- **Positive:** `[SoftDelete]` and `[Version]` concurrency guarantees hold uniformly across single, conditional, multi-row, and batch mutations.

## Coalescence

- **Owners:** `Koan.Data.Core` (`EntityContext.Atomic`, `IPortableCommand<T>`, `SendPortable`, `TransactionCoordinator`, `EntityMutator<T>`, `EntityInterceptorPipeline`), `Koan.Web` (`CommandAttribute`, `CommandEndpointController`, `CommandIdempotencyStore`, `RouteAccess`, `AccessGateCache`), and `Koan.Mcp` (`RouteTools`, `McpCustomToolRegistry`).
