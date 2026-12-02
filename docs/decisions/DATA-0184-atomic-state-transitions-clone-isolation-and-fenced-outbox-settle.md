---
id: DATA-0184
slug: atomic-state-transitions-clone-isolation-and-fenced-outbox-settle
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-01
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: accepted decision record from the v2.1 Principal Release Review (Decisions B, C and E, Frontier dogfood #5 and #6); anchors verified by reading the tree at 21cbb4980; implemented by WP-S2, WP-S3 and WP-S4 of the v2.1 Stabilization Wave
title: Make state transitions compare-and-set on every surface and isolate them on a clone, fence outbox settlement by owner and revision, release the write horizon before post-commit hooks, and make relational DDL replica-safe
related:
  - DATA-0177
  - DATA-0178
  - DATA-0182
  - DATA-0121
  - ARCH-0150
  - WEB-0096
---

# DATA-0184: Make state transitions compare-and-set on every surface and isolate them on a clone, fence outbox settlement by owner and revision, release the write horizon before post-commit hooks, and make relational DDL replica-safe

> **Status: accepted on 2026-12-01** as Decisions B, C and E of the v2.1 Principal Release Review,
> together with Frontier dogfood items #5 and #6. All parts are v2.1 release-blocking except the
> server-adapter half of the DDL rule, which is scheduled for v2.2 container certification.
> `WP-S2` (Koan.Data.Core, Koan.Jobs, InMemory and Json), `WP-S3` (Koan.Web, Koan.Mcp) and `WP-S4`
> (Sqlite, DuckDb, multi-node contention proofs) carry it out.

## Context

`DATA-0178` gave Entities declarative state machines with Entity, HTTP and MCP transition verbs.
`DATA-0182` gave `.Emits`, `.EmitsOnRemove` and `.Enqueue<TJob>` a transactional outbox with CAS
leases. T5 measured both under contention and narrowed its proofs to what it could honestly show:
lease-CAS dispatch rather than end-to-end exactly-once, and a single-host SQLite transition race.
The Principal review read the code behind each narrowing.

1. **HTTP and MCP transitions are not compare-and-set.** `EntityEndpointService.Transition`
   (`src/Koan.Web/Endpoints/EntityEndpointService.cs`) reads the row, checks the state, and writes
   with an unconditional `working.Upsert<TEntity, TKey>(...)`. It is serialized only where the adapter
   offers a held transaction (`Data.Hold`). On InMemory, Json and other adapters, concurrent
   `POST /{id}/{verb}` calls can all return `200`. The Entity verbs in `EntityStateTransitionExecutor`
   (`src/Koan.Data.Core/EntityModelExtensions.cs`) already use `ReplaceIf` with a from-state guard when
   `IEntityTransitionOps<TEntity>.SupportsConditionalReplace` is true, so the same verb has two
   concurrency contracts depending on the surface that called it.

2. **A refused or losing transition leaves residue on the caller's instance (dogfood #5).**
   `PrepareTransition` invokes `mutate`, applies the stamp and writes the new state on the caller's
   own object before the guard and before the CAS. T5 shipped the Frontier fix that restores the
   from-state when a guard refuses, but `mutate` and stamp effects remain on the instance after a
   guard refusal, a validation failure, or a lost CAS.

3. **Outbox settlement can redeliver and resurrect.** In `KoanOutboxProcessor`
   (`src/Koan.Data.Core/Outbox/KoanOutboxProcessor.cs`), the post-dispatch
   `Data<KoanOutboxEntry, string>.Delete(entry.Id, ct)` runs inside the same `try` as
   `handler.DispatchAsync(entry, ct)` and uses the sweeper's stopping token. A graceful shutdown
   between dispatch and delete therefore cancels the delete of an entry that was already dispatched.
   A failed delete is treated as a dispatch failure. The failure path then writes retry or dead-letter
   state with an unconditional `Upsert(entry, CancellationToken.None)`. If replica A stalls past
   `LeaseUntil`, replica B reclaims, dispatches and deletes the entry, and replica A then throws,
   that `Upsert` recreates a row B already settled.

4. **`.Enqueue<TJob>` replays duplicate jobs.** `JobsOutboxHandler`
   (`src/Koan.Jobs/Outbox/JobsOutboxHandler.cs`) submits a new job each time it dispatches an entry.
   Any redelivery of one `KoanOutboxEntry` appends a second `JobRecord`.

5. **Post-commit hooks run inside the write horizon (dogfood #6).**
   `EntityInterceptorPipeline.Upsert` (`src/Koan.Data.Core/Pipeline/Interceptors/EntityInterceptorPipeline.Mutations.cs`)
   holds the single-route `DataOperationHorizon` write lease (`await using var operationScope = await Guard(...)`)
   while it runs `Lifecycle.CompleteUpsert` and `NotifyChanged`. An `[Embed(Async = true)]` Entity
   saved on a named non-default source then has `DataAiModule` submit an `EmbedJob` to `Default`
   from inside that horizon, which is refused as a route-horizon violation after the Entity already
   saved.

6. **SQLite `AddColumn` is check-then-act across replicas (Decision E).** T5 made `SqliteDdlExecutor`
   index and lexical provisioning atomic through `Exclusively(...)` (`BEGIN IMMEDIATE`) and proved it
   with `SqliteConcurrentIndexProvisioningSpec`. `AddColumn`
   (`src/Connectors/Data/Sqlite/Runtime/SqliteDdlExecutor.cs`) still issues a bare
   `ALTER TABLE ... ADD COLUMN` after the orchestrator's earlier inspection, so a second replica that
   added the column in between makes the first fail with `duplicate column name`. `DuckDbDdlExecutor`
   has the same shape for `AddColumn` and `CreateIndex`. The server adapters were not audited.

## Decision

### B. One transition contract on every surface, on a clone

1. **Clone before prepare (`Koan.Data.Core`).** `EntityStateTransitionExecutor` clones the caller's
   Entity with an `EntityJsonSerialization` document round-trip before it invokes `mutate`,
   `ApplyStampBoxed`, `WriteStateBoxed` or `EvaluateGuardBoxed`. All preparation happens on the
   clone, and the clone is what is persisted. Only after the store write commits are the committed
   values copied back onto the caller's instance, so `await entity.Transition("approve"); entity.State`
   still reads the new state. On a guard refusal, a validation failure or a lost CAS the caller's
   instance is untouched.

2. **CAS on HTTP and MCP (`Koan.Web`).** When `EntityContext.CurrentTransaction is not { IsHeld: true }`,
   `EntityEndpointService.Transition` requires `SupportsConditionalReplace` and writes with `ReplaceIf`
   guarded on `Id == key && StateProperty == fromState`, plus `Version == originalVersion` when the
   Entity declares `[Version]`. A `false` answer maps to `409 Conflict` with `word: "transition"`, or
   to `412 Precondition Failed` when the caller supplied `If-Match` / an expected version that no
   longer matches. A held transaction keeps today's serialized path.

3. **The local floors honor the same contract.** `InMemoryRepository` already implements
   `IConditionalWriteRepository`; `JsonRepository` gains an atomic `ConditionalReplaceAsync` under
   its existing store write lock, so tests and local development see the production concurrency
   semantics.

### C. Outbox settlement is fenced and shutdown-proof

1. **Guarantee.** Outbox delivery to a separate store or broker is **at-least-once across a hard
   process crash** between dispatch and settle; `.Emits` and `.EmitsOnRemove` handlers are documented
   as needing idempotency for that window. `.Enqueue<TJob>` is **effectively-once** because the job
   ledger deduplicates by outbox entry. In no case does a stale replica resurrect a settled entry.

2. **Settle outside the dispatch `try`.** Settlement runs after `DispatchAsync` returns, outside its
   `try` / `catch`, and with `CancellationToken.None`, so a graceful shutdown finishes deleting an
   entry that was already dispatched. Settlement deletes the entry fenced on
   `Id == entry.Id && Owner == ownerId && Revision == claimedRevision` where the adapter offers a
   conditional delete, and otherwise falls back to `Delete(entry.Id, CancellationToken.None)`. A
   settle error logs a warning and never enters the retry path.

3. **Failure bookkeeping is a CAS.** The dispatch-failure path records attempts, backoff and dead-letter
   state through `ConditionalReplaceAsync` fenced on `Owner == ownerId && Revision == claimedRevision`,
   never through an unconditional `Upsert`. A `false` answer means another replica reclaimed or
   settled the entry, and the update is dropped.

4. **Idempotent `.Enqueue<TJob>` (`Koan.Jobs`).** `JobsOutboxHandler` passes `entry.Id` into job
   submission, and `DataJobLedger` refuses a second `JobRecord` for the same outbox entry in any job
   state (a deterministic record id derived from the entry, or an outbox-entry lookup, with
   insert-or-ignore semantics).

### Dogfood #6. Release the horizon before post-commit hooks

When no held transaction is active, the single-route `DataOperationHorizon` write lease is released
after the store write and before `CompleteUpsert` / `CompleteDelete` and change notifications run.
Inside a held transaction nothing changes: the outbox and after-commit callbacks already defer that
work past the commit.

### E. Relational DDL is replica-safe by contract

1. **The rule lives on the spine.** `IRelationalDdlExecutor`
   (`src/Koan.Data.Relational.Abstractions/Orchestration/IRelationalDdlExecutor.cs`) documents that
   every mutating member (`Create`, `AddColumn`, `RebuildProjection`, `CreateIndex`,
   `CreateLexicalIndex`) must be safe when several replicas run it at once, through idempotent DDL or
   a store-level write or advisory lock that covers both the inspection and the change.

2. **v2.1 (CoreOnly-verifiable).** `SqliteDdlExecutor.AddColumn` runs inside `Exclusively(...)`
   (`BEGIN IMMEDIATE`) and re-checks `PRAGMA table_info` before `ALTER TABLE ... ADD COLUMN`.
   `DuckDbDdlExecutor` uses `IF NOT EXISTS` for `AddColumn` and `CreateIndex`.

3. **v2.2 (container certification).** Postgres (`pg_advisory_xact_lock` around lexical index
   creation), SQL Server (`sp_getapplock`), MySQL (`GET_LOCK`) and Firebird (bounded lock-conflict
   retry) follow with live container race specs, because `MEMORY.md` treats an adapter claim proven
   only without its server as unproven.

## Failure boundary

- Over HTTP and MCP, an adapter with neither `IHeldTransactionProvider` nor
  `IConditionalWriteRepository` refuses a concurrent-unsafe state transition explicitly
  (`NotSupportedException`, surfaced as `501`) instead of racing silently with an unconditional
  `Upsert`. The Entity verb (`entity.Transition(...)`) on such an adapter, or where its conditional
  replace refuses the scoped write, still falls back to an unconditional `Upsert` of the prepared
  clone in v2.1; making that fallback refuse is a v2.2 item, because it changes the verb for every
  adapter without conditional writes (for example the individual-files Json layout).
- A transition that refuses, fails validation, or loses its CAS changes neither the store nor the
  caller's instance. Only a committed transition writes back to the caller.
- Inside an uncommitted scope (a deferring `EntityContext.Transaction`, an open hold, or an atomic
  commit dispatching what it tracked), the write is recorded and made durable only at `Commit`. There
  the caller's own instance takes the prepared values and is what the scope records, as before
  isolation, so an edit made before `Commit` still persists. A `Rollback` leaves the store unchanged,
  but the caller's instance keeps the prepared values.
- Isolation covers every member the Entity document reads and writes through a setter. A get-only
  member (for example `public List<string> Tags { get; } = new();`) is shared between the caller and
  the working copy, so a `mutate` that edits it reaches the caller even when the transition refuses.
  Give such a member a setter or `init` to isolate it.
- The outbox guarantees at-least-once delivery, not exactly-once, to an `.Emits` handler across a
  hard crash between dispatch and settle. That window is documented, not hidden.
- A replica that lost its lease cannot write to the entry again: every write it attempts after
  dispatch is fenced on the owner and revision it claimed. The zero-resurrection guarantee needs an
  outbox store with `IConditionalWriteRepository`. On a store without it, claiming and failure
  bookkeeping both fall back to a read-compare-then-`Upsert`, which narrows the window but cannot
  close it.
- `.Enqueue<TJob>` is effectively-once for the life of the job record its first dispatch appended.
  Two replays are outside that guarantee. One is a replay after ledger retention has purged that
  record. The other is a first dispatch that coalesced onto another queued job (`[JobCoalesce]`), so
  no record carries the entry's id, followed by a replay after that holder left the queue.
- The horizon change applies only outside a held transaction; held-transaction ordering is
  unchanged.
- Until v2.2, the DDL concurrency rule is enforced for SQLite and DuckDb only. Server adapters carry
  the documented contract and their existing behavior.

## Consequences

- **Positive:** The same transition verb has one concurrency contract whether it arrives as an Entity
  call, an HTTP request, or an MCP tool call; concurrent approvals yield one success and conflicts
  for the rest.
- **Positive:** Callers can retry a refused transition on the same instance without first discarding
  half-applied mutations.
- **Positive:** Graceful shutdown no longer redelivers dispatched outbox entries, and a slow replica
  cannot resurrect work another replica completed. `.Enqueue<TJob>` runs a job once per outbox entry.
- **Positive:** `[Embed(Async = true)]` and other post-commit work on a named source no longer fails
  after the save succeeded.
- **Positive:** Replicas booting against one SQLite or DuckDb file can evolve the schema concurrently.
- **Negative / Neutral:** Each transition pays a JSON document round-trip for the clone.
- **Negative / Neutral:** Third-party adapters without conditional writes or held transactions lose
  HTTP and MCP transitions until they implement `IConditionalWriteRepository`; that refusal is the
  point.
- **Neutral:** `JsonRepository` gains `IConditionalWriteRepository`; no public member changes shape.

## Red-without-fix proof

Each proof fails on the tree before its fix and passes after it:

1. **HTTP CAS.** Twenty concurrent `POST /{id}/approve` calls against an InMemory-backed
   `EntityController<T>` return more than one `200` without the fix, and exactly one `200` with
   nineteen `409`s with it. `WP-S4` lifts the same race to four `KoanWebTestHost` replicas sharing
   one SQLite WAL file (see `WEB-0096`).
2. **Clone isolation (#5).** A refused or CAS-losing `entity.Transition("sunset", x => x.Notes = "mutated")`
   leaves `entity.Notes` dirty without the fix and untouched with it.
3. **No resurrection.** Replica A stalls in `DispatchAsync` past `LeaseUntil`; replica B claims,
   dispatches and deletes; replica A then throws. The unconditional `Upsert` recreates the row without
   the fix; the fenced `ConditionalReplaceAsync` drops it with the fix.
4. **Shutdown settle.** Cancelling the stopping token immediately before settle aborts the `Delete`
   without the fix and still settles under `CancellationToken.None` with it.
5. **Idempotent enqueue.** Invoking `JobsOutboxHandler.DispatchAsync` twice for one `KoanOutboxEntry`
   creates two `JobRecord`s without the fix and one with it.
6. **Horizon (#6).** Saving an `[Embed(Async = true)]` Entity on a named non-default source while jobs
   run on `Default` throws the route-horizon error without the fix and saves and queues its
   `JobRecord` with it.
7. **AddColumn race (E).** `SqliteConcurrentAddColumnSpec`, in which a second connection holds
   `BEGIN IMMEDIATE`, adds the column and commits while Koan's `EnsureCreatedAsync` waits, throws
   `SQLite Error 1: duplicate column name` without the fix and passes with it.

## Alternatives considered

- **Keep HTTP transitions unconditional where no hold exists.** Rejected: one verb with two
  concurrency contracts depending on the calling surface is exactly what the Entity path already
  avoids with `ReplaceIf`.
- **Restore fields individually after a refusal (extend the T5 from-state restore).** Rejected: the
  framework cannot know which fields an arbitrary `mutate` delegate or stamp touched. A clone makes
  isolation total instead of best-effort.
- **Declare the outbox exactly-once.** Rejected: dispatch and settle span two stores, so a hard crash
  between them cannot be closed without a distributed transaction. Being explicit about at-least-once
  and making the job path idempotent is honest and sufficient.
- **At-least-once with idempotent handlers only, leaving settlement as is.** Rejected: it would
  document the shutdown redelivery and stale-replica resurrection instead of removing them, and both
  are fixable locally with `CancellationToken.None` and owner/revision fences.
- **Per-adapter DDL fixes with no spine rule.** Rejected: the SQLite index race was already fixed per
  adapter, and `AddColumn` in the same executor kept the race. A documented executor contract makes
  the next adapter answer the question up front.
- **Amend `DATA-0121` for the DDL rule.** Not chosen: `DATA-0121` decides which drift the framework
  repairs; replica-safe execution is a concurrency guarantee that belongs with the other
  multi-replica rules in this record.
