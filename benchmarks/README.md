# Koan benchmarks

`benchmarks/Koan.Benchmarks` is a small, deterministic stopwatch harness that measures what Koan's conveniences
cost against the hand-written code they replace. It is a console application, not a package
(`IsPackable=false`), and it uses no benchmarking library: BenchmarkDotNet is not centrally managed in this
repository, so the harness owns a plain warmup-then-measure loop whose method is described below.

Every comparison is a **pair measured under identical conditions**: the same generated rows (fixed seed), the same
SQLite file or in-memory data, the same host configuration, one process, sequential operations.

## Run it

```powershell
pwsh -NoProfile -File scripts/run-benchmarks.ps1 -Smoke                 # every scenario, < 20 s summed measurement time
pwsh -NoProfile -File scripts/run-benchmarks.ps1 -Full                  # larger counts + NativeAOT startup (minutes)
pwsh -NoProfile -File scripts/run-benchmarks.ps1 -Smoke -Output artifacts/benchmarks/local
```

The script builds `Koan.Benchmarks` once in Release (`dotnet build -c Release -p:NuGetAudit=false`), which also
builds the `GardenCoop.C01` sample the startup scenario launches; in `-Full` it publishes that sample under NativeAOT
for the current runtime identifier (on Windows inside the Visual C++ developer environment, like
`scripts/aot-verify.ps1`); then it runs the harness with `--commit <git rev-parse --short HEAD>` and prints the path of
the Markdown summary. Run it alone, never beside another build or test in the same workspace.

The smoke budget is **summed measurement time**, not wall time. Datasets are the same size in both modes, so wall
time also includes the build, dataset generation and seeding (10,000 FTS-indexed plus 10,000 plain articles,
10,000 x 1,536 vectors), the host starts and the cold-start launches. The summary records both figures.

The harness can also run directly after a Release build:

```powershell
dotnet run --project benchmarks/Koan.Benchmarks -c Release --no-build -- --smoke --output artifacts/benchmarks
dotnet run --project benchmarks/Koan.Benchmarks -c Release --no-build -- --full --filter search
```

| Argument | Meaning |
|---|---|
| `--smoke` / `--full` | Iteration profile (default `--smoke`). Datasets are the same in both. |
| `--output <dir>` | Write `summary.json` and `summary.md`; without it the Markdown summary is printed. |
| `--commit <sha>` | Record the measured commit. |
| `--filter <text>` | Run only groups whose name contains the text: `http-pipeline`, `query-projection`, `search`, `startup`. |
| `--startup-app <dll>` | Launch another web app for the JIT cold start (default: the GardenCoop.C01 build output). |
| `--aot-exe <path>` / `--aot-unavailable <why>` | The NativeAOT executable measured in `--full`, or why there is none. |

Exit codes: `0` every case was measured or skipped by design; `1` fatal error (bad arguments, cancelled);
`2` a case failed — it threw, or its correctness check refused to time it.

## What each scenario measures

### `http-pipeline` — raw ASP.NET Core versus `EntityController<T>`

Two hosts on `Microsoft.AspNetCore.TestHost` (in process, full ASP.NET Core pipeline, no socket) over one SQLite file
holding 1,000 identical customers in two tables.

- **Baseline:** a minimal API with `Microsoft.Data.Sqlite` ADO.NET — open a pooled connection, one parameterized
  `SELECT`, serialize a record. It never selects the email and writes the `ETag` by hand, so it answers the same
  fields Koan does.
- **Koan:** `EntityController<BenchCustomer>` from a bare `AddKoan()`; the Entity carries
  `[Pii(Wire = WirePolicy.Redact)]` on its email (redacted from every REST answer) and `[Version]` (the `ETag`).
- Cases: get-by-id rotating through 100 ids, and a 50-row page (`?page=1&size=50`).
- Before timing, each endpoint must answer `200` and no body may contain the seeded email domain; each get must
  answer an object with the requested `id` and an `ETag`, and each list exactly 50 items — so a number is only
  reported when redaction and the ETag held and both sides of a pair did the same work.
- The raw seed switches the file to WAL (`PRAGMA journal_mode=WAL`, which persists in the file) before the raw cases
  run, so both sides read the journal mode Koan's SQLite posture applies. Koan additionally issues `busy_timeout`
  and `synchronous` PRAGMAs on each connection open; that is part of its measured overhead.

### `query-projection` — projection pushdown and storage layout

5,000 identical catalog rows twice in one SQLite file: in Koan's **Document** layout (seeded through
`UpsertMany`) and in the **Columns** layout (`[Storage(Layout = StorageLayout.Columns)]`) over a table created and
seeded with raw SQL, as a brownfield table would be. Each operation filters one category and `Active`
(125 matching rows in every category: `Active` alternates per pass over the categories, independently of the
category), rotating through all 20 categories:

- `*-full`: `Entity.Where(...)` hydrating full Entities (including a ~200-character description);
- `*-select`: `Entity.Where(...).Select(item => new CatalogRow(item.Id, item.Title))`, whose analyzed field list
  is passed to the store.

Before any is timed, every category must answer the same non-zero row count, and all four shapes must return the
count the generator predicts.

### `search` — lexical and vector search

Over the same 10,000 generated articles (title and 40-word body from a skewed vocabulary):

- `fts5-bm25`: `Article.Search(query, 20)` on an Entity with `[Searchable]` — SQLite's native FTS5 index (kept in
  step by triggers) and its BM25 ranking, plus loading the hit Entities.
- `portable-bm25-scorer`: `Bm25Scorer.Score` over the 10,000 articles already in memory — the portable ranking
  cost alone (tokenize every field of every candidate, then score).
- `portable-search-end-to-end`: `ArticlePlain.Search(query, 20)` on the same rows without `[Searchable]`, so
  Koan's portable tier reads every candidate row and ranks it with `Bm25Scorer` on every query.

The harness reads Koan's `koan.data.search.mode` runtime fact and refuses to time a case whose elected tier is not
the one named (`native-fts`, `portable-filter`), or for which no such fact was recorded.

Then exact k-NN over 10,000 unit vectors of 1,536 dimensions (cosine, top 10, 16 rotating query vectors):

- `vector-knn-koan-inmemory`: `Vector<EmbeddedPassage>.Search(...)` through the InMemory vector connector (space
  declared in the composition: name, 1,536 dimensions, cosine, session visibility);
- `vector-knn-baseline`: a hand-written `TensorPrimitives.CosineSimilarity` scan with a 10-slot ranking over the
  same arrays. Both are exact scans, so before timing the Koan case must return the baseline's top 10 ids in the
  same order; a disagreement fails the case instead of timing a wrong answer.

### `startup` — cold start and footprint

- `jit-cold-start`: launches `dotnet GardenCoop.C01.dll` (a journey sample: bare `AddKoan()`, SQLite, five
  controllers, seeds at start) as a fresh process with a fresh SQLite file and content root, environment `Test`,
  on a free loopback port, and times launch to the first `200 OK` from `/api/garden/plots` whose body carries a
  seeded plot (`Bed 1`); a `200` that answers before seeding finished does not stop the clock. The
  framework-dependent output directory size is recorded as a note (it excludes the shared .NET runtime).
- `aot-cold-start` (`--full` only): the same measurement for the NativeAOT executable `run-benchmarks.ps1 -Full`
  publishes, with its executable size and publish directory size as notes. In `--smoke` it reports
  `not measured (full mode only)`; when the publish cannot run (no C++ toolchain, publish failure) it reports why.

## Reading the output

`summary.md` starts with the run's identity — mode, commit, processor, logical cores, OS, .NET runtime, build
configuration, GC mode, wall time and summed measurement time — then one table per group:

| Column | Meaning |
|---|---|
| ops/s | measured operations divided by the measured loop's elapsed time (single caller, sequential) |
| mean, p50, p95, p99 | milliseconds per operation; percentiles by nearest rank, so with 10 samples p95 = p99 = the slowest |
| alloc/op | bytes allocated per operation; `(process)` or `(thread)` says how it was read (below) |
| samples | measured operations, plus the unmeasured warmups that preceded them |

Every case then lists its notes (dataset size, rows per query, elected search tier, verification, sizes). A case
that did not produce a number says `not measured` (by design) or `failed` (with the reason). `summary.json` holds the
same data with full precision for tooling.

**Allocation.** Asynchronous cases use the process-wide `GC.GetTotalAllocatedBytes(precise: true)` delta across the
whole measured loop divided by the operation count; that includes the in-process test server, the HTTP client and any
other thread's work during the loop, identically for both sides of a pair. Synchronous cases (`portable-bm25-scorer`,
`vector-knn-baseline`) use `GC.GetAllocatedBytesForCurrentThread()` around each operation. Startup cases run in a child
process and report no allocation.

**Method.** Each case runs its warmup operations, forces a full collection, then times each measured operation with
`Stopwatch.GetTimestamp()`. Inputs rotate deterministically by iteration index. Datasets are generated from a fixed
seed, so every run measures the same rows. Smoke and full differ only in warmup and measured counts
(`Harness/IterationPlan.cs`).

## Caveats

- **One machine, one process, one caller.** These are per-operation overhead comparisons, not load tests: there is no
  concurrency, no network hop (TestServer), and no tuning beyond defaults. Do not read ops/s as server capacity.
- **Numbers belong to the machine that produced them.** Compare runs only from the same machine, build and mode;
  record the commit. Power plans, thermal throttling, antivirus and other processes all move the tails.
- **Smoke tails are coarse.** Smoke mode exists to prove every scenario runs and to give order-of-magnitude figures in
  seconds; publish `--full` numbers.
- **Startup is polled.** Readiness is polled every 10 ms, so cold-start figures carry up to 10 ms of resolution error.
  They include process creation, runtime start (JIT) or none (AOT), Koan composition, schema creation in a new SQLite
  file, and the sample's seeding.
- **SQLite only.** The relational figures are SQLite's; other adapters have different cost profiles.
- **The baseline is honest, not heroic.** The raw endpoints are what a careful hand-written endpoint does (pooled
  connection, parameterized SQL, reflection-based `System.Text.Json`), not a micro-optimized ceiling.
