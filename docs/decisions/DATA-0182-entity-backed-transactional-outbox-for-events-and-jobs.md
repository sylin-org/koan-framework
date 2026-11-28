---
id: DATA-0182
slug: entity-backed-transactional-outbox-for-events-and-jobs
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: current
date: 2026-11-28
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: KoanOutboxEntry, IKoanOutboxHandler, OutboxOptions, KoanOutboxSweeper, and atomic enlistment of .Emits, .EmitsOnRemove, and .Enqueue<TJob>
title: Introduce an entity-backed transactional outbox for .Emits, .EmitsOnRemove, and .Enqueue<TJob> across held database transactions
related:
  - DATA-0178
  - DATA-0177
  - DATA-0166
  - DATA-0167
  - JOBS-0010
  - DATA-0019
---

# DATA-0182: Introduce an entity-backed transactional outbox for .Emits, .EmitsOnRemove, and .Enqueue<TJob> across held database transactions

## Context

`DATA-0178` introduced commit-safe `.Emits(...)`, `.EmitsOnRemove(...)`, and `.Enqueue<TJob>(...)` lifecycle bridges that defer dispatch via `UncommittedScope.AfterCommitWithContext`. While `AfterCommitWithContext` prevents phantom events or jobs when a transaction rolls back, it still carries a **dual-write crash window**: if the database transaction commits and the process crashes (or the message broker / job enqueue throws) before the post-commit callback completes, the entity change is durable on disk while the emitted event or enqueued job is permanently lost.

**The business sentence:** `.Emits(...)`, `.EmitsOnRemove(...)`, and `.Enqueue<TJob>(...)` enlist an entity-backed `KoanOutboxEntry` inside the exact same held database transaction as the entity write, flush immediately after commit, and recover any stranded entries automatically after a crash.

```csharp
builder.Services.Configure<OutboxOptions>(o => o.Mode = OutboxMode.Auto);

// Inside any EntityContext.Atomic / Hold / UncommittedScope write:
await ticket.Transition("resolve", t => t.Resolution = "Fixed", ct);
// Ticket update + KoanOutboxEntry insert commit atomically on SQL stores,
// dispatch immediately post-commit, and survive process crashes via KoanOutboxSweeper.
```

## Decision

1. **Introduce `KoanOutboxEntry : Entity, IAmbientExempt`, `IKoanOutboxHandler`, and `OutboxOptions` (`Koan.Data.Core.Outbox`).**
   - **`KoanOutboxEntry`:** Persists outbox envelope metadata (`Kind`, `PayloadType`, `PayloadJson`, `ContextCarrierJson`, `Status`, `Attempts`, `VisibleAt`, `LeaseOwner`, `LeaseUntil`, `CreatedAt`, `DispatchedAt`, `LastError`) as a plain Koan `Entity` (`IAmbientExempt`), riding the active data layer with zero per-database outbox adapters.
   - **`IKoanOutboxHandler`:** Pluggable handler contract resolved by `Kind` (implemented by `Koan.Communication` for domain events and `Koan.Jobs` for job enqueues), restoring the captured `KoanContextCarrierRegistry` tenant/principal context on dispatch.
   - **`OutboxOptions`:** Configures `OutboxMode` (`Auto` | `Enabled` | `Disabled`), sweep interval, lease duration, batch size, and retry backoff. Under `OutboxMode.Auto` (default), outbox enlistment activates automatically whenever the entity's write participates in a native held transaction (`IHeldTransactionProvider`) or explicit durable scope.

2. **Enlist `.Emits(...)`, `.EmitsOnRemove(...)`, and `.Enqueue<TJob>(...)` inside the active `UncommittedScope` / `Hold` transaction.**
   - When an entity mutation triggers `.Emits(...)`, `.EmitsOnRemove(...)`, or `.Enqueue<TJob>(...)` inside an active `UncommittedScope` / `Hold` on a durable adapter, Koan writes the corresponding `KoanOutboxEntry` within the **same held transaction** before commit.
   - Immediately upon successful transaction commit, `AfterCommitWithContext` marks and dispatches the committed `KoanOutboxEntry`s in-process (deleting or settling them upon handler completion), avoiding sweep latency on the happy path.

3. **Add `KoanOutboxSweeper` (`TimeProvider` + `ConditionalReplaceAsync` lease CAS) for crash recovery.**
   - Runs as a background service on startup and configured `TimeProvider` intervals (deterministic under `FakeTimeProvider`).
   - Claims stranded due entries (`VisibleAt <= now` and expired or null `LeaseUntil`) using `ConditionalReplaceAsync` lease compare-and-swap so concurrent workers never double-claim an entry.
   - Retries failed dispatches with bounded exponential backoff up to a configurable max-attempt dead-letter state without losing context or tenant isolation.

## Consequences

- **Positive:** Eliminates the post-commit crash window between entity mutations and emitted events or background jobs across SQLite, PostgreSQL, SQL Server, MySQL, and other held-transaction stores.
- **Positive:** Happy-path dispatch remains immediate after commit, while crash recovery requires no external queue or separate outbox database schema.
- **Neutral:** Non-held stores (`InMemory`, `Json`, or standalone `MongoDB` without held transactions) continue executing post-commit dispatch in `AfterCommitWithContext` under `OutboxMode.Auto` unless `OutboxMode.Enabled` is explicitly configured.

## Coalescence

- **Owners:** `Koan.Data.Core` (`Koan.Data.Core.Outbox`: `KoanOutboxEntry`, `IKoanOutboxHandler`, `OutboxOptions`, `KoanOutboxSweeper`), `Koan.Communication` (event outbox handler & `.Emits` / `.EmitsOnRemove` enlistment), and `Koan.Jobs` (job outbox handler & `.Enqueue<TJob>` enlistment).
