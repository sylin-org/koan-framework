---
type: REFERENCE
domain: operations
title: "Performance and multi-replica behavior"
audience: [developers, operators, architects, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: verified
  scope: scripts/run-benchmarks.ps1 -Smoke (http-pipeline, query-projection, search, JIT startup) and the Koan.Tests.MultiNodeContention suite (cold-start DDL, outbox lease CAS, end-to-end outbox job enqueue, four-replica HTTP transition race)
---

# Performance and multi-replica behavior

This page reports what Koan's conveniences cost against the hand-written code they replace, and what
the framework guarantees when several replicas share one store. Every number and guarantee below comes
from a run you can repeat; nothing here is extrapolated.

## Measured overhead (smoke run)

**Read these numbers as an overhead comparison, not a load test.** They come from smoke mode on one
machine, with sequential requests against an in-process `TestServer`. Each pair runs under identical
conditions: the same seeded rows, the same SQLite file or in-memory data, and one process. NativeAOT
cold start is not measured in smoke mode; run `-Full` for it.

Machine: Intel64 Family 6 Model 151 (20 logical, X64), 63.8 GB available to GC, Microsoft Windows
10.0.26300, .NET 10.0.12 (win-x64), Release, workstation GC (Interactive), commit `9eb3a0476`,
2026-12-01.

Latency columns are milliseconds per operation. Percentiles use nearest rank, so with few samples p95
and p99 are the slowest observations. `(process)` allocation is the process-wide delta per operation
and includes the in-process server and client; `(thread)` is measured around each synchronous call.

### HTTP pipeline

Raw ASP.NET Core minimal API with ADO.NET versus `EntityController<T>`, both over SQLite with 1,000 rows.

| Case | ops/s | mean | p50 | p95 | p99 | alloc/op |
|---|---:|---:|---:|---:|---:|---:|
| raw GET by id | 6,281.3 | 0.159 | 0.157 | 0.198 | 0.240 | 12.7 KB (process) |
| Koan GET by id | 894.5 | 1.118 | 1.022 | 1.734 | 2.690 | 77.9 KB (process) |
| raw list (50) | 4,647.1 | 0.215 | 0.211 | 0.270 | 0.337 | 26.9 KB (process) |
| Koan list (50) | 350.6 | 2.852 | 2.602 | 4.666 | 5.066 | 304.6 KB (process) |

A Koan GET by id takes about 1.1 ms against about 0.16 ms for the raw endpoint. The difference is what
the Koan pipeline does per request: routing, wire policy (`[Pii]` redaction, verified absent from the
body), an ETag derived from `[Version]`, and entity mapping. The raw endpoint writes its ETag by hand
and applies no policy.

### Query projection

`Where(...)` with full hydration versus `Where(...).Select(...)`, on SQLite Document and Columns
layouts (5,000 rows per layout, 125 rows per query).

| Case | ops/s | mean | p50 | p95 | p99 | alloc/op |
|---|---:|---:|---:|---:|---:|---:|
| Document, full | 139.6 | 7.165 | 6.517 | 10.267 | 11.384 | 818.1 KB (process) |
| Document, Select | 121.6 | 8.220 | 8.164 | 10.590 | 11.167 | 417.9 KB (process) |
| Columns, full | 335.6 | 2.979 | 2.547 | 4.632 | 5.186 | 392.0 KB (process) |
| Columns, Select | 340.9 | 2.932 | 2.979 | 4.401 | 4.704 | 225.1 KB (process) |

- Columns layout queries run about 2.4x faster than Document layout on this dataset.
- On the Document layout, `Select` is not faster than full hydration here (8.2 ms against 7.2 ms). In
  this measurement, projection pushdown does not pay off in latency on Document SQLite, though it
  roughly halves allocation.
- On the Columns layout, `Select` and full hydration take about the same time; `Select` allocates less.

### Search

Lexical search over 10,000 articles, and exact top-10 k-NN over 10,000 x 1,536-dimension vectors.

| Case | ops/s | mean | p50 | p95 | p99 | alloc/op |
|---|---:|---:|---:|---:|---:|---:|
| `[Searchable]` SQLite FTS5 BM25 | 74.2 | 13.476 | 13.529 | 17.194 | 18.936 | 516.9 KB (process) |
| portable `Bm25Scorer` (ranking only) | 3.2 | 312.912 | 288.972 | 393.460 | 393.460 | 45.6 MB (thread) |
| portable search, end to end | 4.1 | 243.848 | 222.715 | 297.136 | 297.136 | 102.5 MB (process) |
| Koan InMemory vector k-NN | 54.0 | 18.508 | 10.117 | 37.017 | 38.367 | 557.7 KB (process) |
| raw `TensorPrimitives` scan | 163.3 | 6.121 | 6.042 | 7.833 | 8.096 | 128 B (thread) |

- With `[Searchable]`, `Search` elects the native FTS5 tier and answers in about 13.5 ms. Without it,
  the portable tier reads and ranks every row: about 244 ms end to end over 10,000 rows. That gap is
  why `[Searchable]` matters once a table grows.
- The InMemory vector connector's exact k-NN averages about 18.5 ms against about 6.1 ms for a
  hand-written `TensorPrimitives` cosine scan, and returns the identical top 10 (same ids, same order).
  The p50 of about 10.1 ms is closer; the mean is pulled up by slow tail samples.

### Startup

| Case | mean | p50 | p95 | samples |
|---|---:|---:|---:|---:|
| JIT cold start, `GardenCoop.C01` | 1689.509 | 1693.275 | 1699.410 | 3 (+1 warmup) |
| NativeAOT cold start | not measured in smoke | | | |

JIT cold start takes about 1.69 s from process launch to the first `200 OK` carrying the seeded plots.
See [NativeAOT deployment boundary](native-aot.md) for the AOT path, and run `-Full` to measure it.

## Reproduce the numbers

```powershell
pwsh -NoProfile -File scripts/run-benchmarks.ps1 -Smoke   # every scenario, short measurement budget
pwsh -NoProfile -File scripts/run-benchmarks.ps1 -Full    # larger counts plus NativeAOT startup (minutes)
```

The script builds the harness in Release and writes `summary.md` and `summary.json` under
`artifacts/benchmarks`. Run it alone, not beside another build or test in the same workspace.
`benchmarks/README.md` describes the method, arguments, and scenarios.

## Multi-replica guarantees

`tests/Suites/Integration/Concurrency/Koan.Tests.MultiNodeContention` proves these behaviors with seven
specs in four classes. The four specs that existed before the v2.1 Stabilization Wave ran in about 9 to
12 seconds and passed on three consecutive runs; the timing of the upgraded suite is recorded at the
wave's gate run.

### Concurrent cold start on one SQLite file

Four hosts cold-start at the same moment against one empty SQLite file in WAL mode. Schema provisioning
completes with no DDL race.

SQLite index and lexical-index provisioning inspects and creates inside `BEGIN IMMEDIATE`
(`SqliteDdlExecutor`), so two replicas sharing a file cannot both try to create the same index.
The cold-start spec rarely lands inside that window by timing alone, so the fix has its own
deterministic proof: `SqliteConcurrentIndexProvisioningSpec` holds the write lock from a second
connection, creates the same index there while Koan is waiting, and requires Koan's provisioning to
succeed. Without the fix, that spec fails with SQLite's "index ... already exists".

### Outbox dispatch under lease contention

- 200 committed entries plus 100 sweeper-only entries, spread across four sweeping replicas, are each
  dispatched exactly once, and the outbox drains to zero with nothing left leased.
- An entry leased by a replica that crashed mid-dispatch is not touched while its lease is live (the
  negative control). After the lease expires, a survivor recovers it and dispatches it exactly once.

`OutboxJobEnqueueContentionSpec` carries the proof end to end for `.Enqueue<TJob>`:

- Jobs enqueued through the outbox while four replicas sweep it each land as one `JobRecord` and run
  once across the fleet.
- A replica that dispatches an entry and dies before it settles leaves the entry stranded. After its
  lease expires a survivor replays the entry, and the ledger still holds exactly one `JobRecord` for it
  and the job runs exactly once.

Scope: `.Emits` handlers stay at-least-once across a hard crash between dispatch and settle (see
Remaining bounds below); only `.Enqueue<TJob>` is deduplicated by the job ledger.

### Concurrent HTTP transition

`TransitionRaceSpec` spreads twenty concurrent `POST /{id}/approve` calls round-robin over four
`KoanWebTestHost` replicas, each its own `AddKoan()` host, that share one SQLite file in WAL mode. Exactly
one call answers `200` and the other nineteen answer `409` with the word `transition`; the store records
one approval. A second spec proves that each replica runs the transitions it receives against its own
host, which the per-request `AppHost` scope provides
([WEB-0096](../../decisions/WEB-0096-per-request-apphost-scope-middleware.md)).

Outside a held transaction, SQLite included, the transition is one compare-and-set (`ReplaceIf` guarded on
the id and the from-state, plus the `[Version]` token when declared). `TransitionCompareAndSetSpec`
(`Koan.Web.WellKnown.Tests`) proves one `200` plus nineteen `409` (`transition`) without `If-Match`,
one `200` plus nineteen `412` (`concurrency`) when `If-Match` pins a version that moved, and a `501`
refusal when a scoped route offers neither compare-and-set nor held transactions.

## Known limits

The v2.1 Stabilization Wave closed the four limits this section used to list: HTTP transitions on
adapters without held transactions, outbox settlement across shutdown, in-process multi-host HTTP
races, and mutate or stamp residue on the caller's instance after a refused transition.
[DATA-0184](../../decisions/DATA-0184-atomic-state-transitions-clone-isolation-and-fenced-outbox-settle.md)
and [WEB-0096](../../decisions/WEB-0096-per-request-apphost-scope-middleware.md) record the decisions.

What is guaranteed now:

- **One transition contract on every surface.** A transition prepares and persists a clone of the
  Entity. Over HTTP and MCP on a store without a held transaction, it writes with `ReplaceIf` guarded on
  the id and the from-state, plus the `[Version]` token when declared. A lost compare-and-set answers
  `409` (`word: "transition"`), or `412` when the caller sent `If-Match` or an expected version. A refused,
  invalid, or lost transition changes neither the store nor the caller's instance; only a committed one
  writes back. InMemory and Json implement the same conditional replace, so local runs see the
  production semantics.
- **Fenced, shutdown-proof outbox settlement.** Settlement runs after dispatch with
  `CancellationToken.None` and deletes fenced on the entry's owner and claimed revision. Failure
  bookkeeping is a compare-and-set on the same fence. A replica that lost its lease cannot resurrect an
  entry another replica settled.
- **Effectively-once `.Enqueue<TJob>`.** The job ledger refuses a second `JobRecord` for the same outbox
  entry, so a replay after a crash between dispatch and settle does not run the job twice.
- **Per-request host isolation.** Every HTTP request pushes its own `AppHost` scope, so several
  `KoanWebTestHost` replicas in one process stay isolated and multi-host HTTP races are in-process
  tests.

Remaining bounds:

- **`.Emits` handlers are at-least-once.** Delivery to a separate store or broker can repeat across a
  hard process crash between dispatch and settle. Make those handlers idempotent.
- **The zero-resurrection guarantee needs a conditional-write outbox store.** On a store without
  `IConditionalWriteRepository`, claiming and failure bookkeeping fall back to read-compare-then-upsert,
  which narrows the window but cannot close it.
- **`.Enqueue<TJob>` is effectively-once for the life of the first job record.** A replay after ledger
  retention purged that record, or after a coalesced (`[JobCoalesce]`) first dispatch whose holder left
  the queue, can enqueue again.
- **Adapters with neither held transactions nor conditional writes.** HTTP and MCP refuse a transition
  there (`501`) instead of racing. The same refusal answers where the conditional replace refuses the
  write (an active tenant, soft-delete or row-access scope, an Entity variant) and the store holds no
  transaction, unless the Entity declares `[Version]`, whose upsert is itself a compare-and-set. The Entity verb `entity.Transition(...)` on such an adapter still
  falls back to an unconditional upsert of the prepared clone; making it refuse is scheduled for v2.2.
- **Get-only members are not isolated.** A transition clone shares a member without a setter (for
  example `public List<string> Tags { get; } = new();`), so a `mutate` that edits it reaches the caller
  even when the transition is refused. Give it a setter or `init`.
- **Hosts are isolated, stores are not.** Per-request `AppHost` scopes isolate hosts in one process;
  concurrency between hosts over one store is governed by the store contracts above.
- **Replica-safe DDL is enforced for SQLite and DuckDb only.** Server adapters (PostgreSQL, SQL Server,
  MySQL, Firebird) carry the documented `IRelationalDdlExecutor` contract and gain advisory-lock
  enforcement with container race specs in v2.2.
- **`Mutate` is atomic only with a held transaction or `[Version]`.** On a store with held transactions
  (SQLite) `Entity.Mutate(...)` runs inside one. Elsewhere it is a bounded compare-and-set retry loop on
  the `[Version]` token (up to 16 attempts). Without `[Version]` on such a store it is a single
  read-modify-upsert: last writer wins and concurrent increments can be lost. Declare `[Version]` on any
  Entity mutated concurrently on a store without held transactions.
- **Relocating a row between partitions is a copy then a delete.** `Data.Move(...)` with its default
  `TransferFidelity.Exact` keeps every stored value, including the `[Version]` token and lifecycle
  state, and runs no lifecycle or write stamps, so it is the verb that relocates an Entity a plain
  `Save(partition)` would refuse (a non-initial state, or a `[Version]` above zero). It deletes only the
  source rows still unchanged since they were read and reports the others as conflicts. It is not
  atomic, and it does not check the destination's `[Version]`: a crash between the copy and the delete
  leaves a duplicate, never a loss, so write target-first and resolve duplicates by precedence.

## Related

- [Testing and operations](index.md)
- [NativeAOT deployment boundary](native-aot.md)
- [External infrastructure boundary](external-topology.md)
- [Product and package surface](../product-surface.md)
