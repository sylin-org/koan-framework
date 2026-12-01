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
  scope: scripts/run-benchmarks.ps1 -Smoke (http-pipeline, query-projection, search, JIT startup) and the Koan.Tests.MultiNodeContention suite (cold-start DDL, outbox lease CAS, HTTP transition race)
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

`tests/Suites/Integration/Concurrency/Koan.Tests.MultiNodeContention` proves these behaviors with four
specs that run in about 9 to 12 seconds. They passed on three consecutive runs.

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

Scope: these specs prove the outbox dispatch mechanism (lease compare-and-set). They do not prove
end-to-end exactly-once job execution for `.Emits` or `.Enqueue<TJob>`.

### Concurrent HTTP transition

Twenty concurrent `POST /{id}/approve` calls against one entity on one host yield exactly one `200` and
nineteen `409` responses that mention the transition. The store records one approval.

Scope: a single host on SQLite, where HTTP transitions serialize through held transactions.

## Known limits

These are open, not yet fixed:

- **HTTP transitions without held transactions.** On adapters that do not hold a transaction
  (InMemory, Json, and others), the HTTP transition path (`EntityEndpointService.Transition`) reads,
  checks, and upserts without a compare-and-set, so two concurrent callers can both succeed. The
  Entity-side `TransitionById` uses `ReplaceIf` and is safe.
- **Outbox settle across shutdown.** The settle path deletes with the sweeper's stopping token, and its
  failure path upserts unconditionally. Delivery is therefore at-least-once when a shutdown lands right
  after dispatch.
- **In-process multi-host HTTP races.** These cannot be tested today, because `AppHost` has one
  process-wide root on the `TestServer` path. The HTTP transition spec above uses one host.
- **Caller-side instance after a refused transition.** A transition that loses its compare-and-set can
  leave mutate or stamp effects on the caller's in-memory instance. The guard-refused case now restores
  the state.

## Related

- [Testing and operations](index.md)
- [NativeAOT deployment boundary](native-aot.md)
- [External infrastructure boundary](external-topology.md)
- [Product and package surface](../product-surface.md)
