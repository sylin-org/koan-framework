---
type: GUIDE
domain: architecture
title: "Adapter convergence: ledger"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: progress record; C1 done and committed
---

# Ledger

The one authoritative record of progress. If this file and your recollection disagree, this file is right.
Update it in the same commit as the work it describes, or immediately after recording BLOCKED.

## RESUME HERE

> **Next task:** C2 (failure kinds, `Secret`, `CredentialResolver`), in progress
> **State:** B1 and C1 done and committed; C2 in progress (Opus lead, 2026-12-02), uncommitted in the main checkout
> **Last commit touching this initiative:** `fe36961da` (B1, `docs(initiatives): record the adapter baseline`)

Update these three lines before you start a task, so an interruption leaves an accurate resume point.

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| B1 | Baseline results and adapter sizes | Done | child of `84db11d36` | [BASELINE.md](BASELINE.md): 24 of 25 targets green, Milvus not run |
| C1 | `BoundedMemo` | Done | `84db11d36` | build, 14 memo specs, Data core, forge docker-free, docs, skills |
| C2 | Failure kinds, `Secret`, `CredentialResolver` | In progress | | |
| C3 | `AdapterHttp` | Not started | | |
| C4 | Probe, `auto`, `LocalRoute`, clients per route | Not started | | |
| C5 | Node graph and initialization pipeline | Not started | | |
| C6 | `CapabilityBinding`, `AdapterWorker`, `RetrySchedule` | Not started | | |
| C7 | Core conformance class | Not started | | |
| C8 | Core proved on Redis and the OpenAI-compatible sub-layer | Not started | | |
| D1 | Entity descriptor with the member table | Not started | | |
| D2 | Per-type caches folded into the descriptor | Not started | | |
| D3 | Source binding and variant; issued names | Not started | | |
| D4 | Operation context; contributors declare inputs | Not started | | |
| D5 | Five primitives and the pipeline's primitive path | Not started | | |
| D6 | Capability binding for data; `DataCaps` deleted | Not started | | |
| D7 | Data tools | Not started | | |
| D8 | Mandate specs on every store | Not started | | |

States: `Not started` · `In progress` · `Done` · `BLOCKED`. Phase 3 to 5 rows are added when their cards are
written.

## Bridges

| Bridge | Users remaining |
|---|---|
| Legacy repository path | not yet created |
| `IDescribesCapabilities` for non-data families | 31 files reference it today |

## Consolidation register

Where the same standard is stated twice, a rule is held in several places, or complexity sits with consumers
that one owner could hold. Leads add rows from their entry's "Consolidation seen"; the consultant sets the
disposition: a card, a spec change, or a reasoned "no". A row closes when its card lands. The remedy is always a
shape (ground rule 11), never a new check.

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| R1 | spec review | Source-scanning guard and adoption check planned in core 9 and data 9, on top of the mandates they restate | The layer's shape; one conformance class per layer | Done in the specs (core 13, "Design in place of guards"); built by C7 and D8 |
| R2 | B1 | Conformance is found twice by name: `scripts/forge-verify.ps1:58` (file suffix `AodbConformanceSpec.cs`) and `:117` (filter `~Aodb`), so it runs 6 of a record store's specs and misses the rest | The kit's one class per layer; the runner finds it by base type | D8 |
| R3 | B1 | Record kit has separate bases (`AodbConformanceSpecsBase`, `UniqueIndexTenancySpecsBase`), vector kit has five, each needing its own derived class per store | One class per layer, specs as methods | D8 (record), phase 3 vector |
| R4 | spec review | Four `*.AdapterSurface.TestKit` projects (cache, data, vector, web) each build their own host and fixture pattern | Core conformance class in the shared testing project | C7 sets the base; each family folds in with its rebuild |
| R5 | C1 | Three dated records still name `BoundedSingleFlightCache` (`docs/MEMORY.md:653`, `FINDINGS.md` D6, data-root inventory) | none: dated records | No. They are evidence of the state at their date |

## Decisions waiting for the owner

The core and data specs are accepted. The family pages are complete and aligned with them; these questions on
them are the owner's, each with a recommendation on its page. None blocks phases 0 to 2.

| Page | Question | Recommendation | Needed before |
|---|---|---|---|
| [ai](specs/ai.md) | How a user restricts a vendor to cloud or CLI once the `Transport` option goes | The switchboard only: name the source in `Koan:Providers` | phase 4, AI |
| [messaging](specs/messaging.md) | Where the mesh signing key comes from | A configured mesh `Secret` resolved by core; no change to `Koan.Security.Trust` | phase 4, messaging |
| [messaging](specs/messaging.md) | The Redis pub/sub transport moves to its own package | Yes: `Koan.Communication.Connector.Redis` | phase 4, messaging |
| [cache](specs/cache.md) | What a store failure means on a cache call | Reads become misses and the node goes degraded; writes and removes throw | phase 4, cache |
| [auth](specs/auth.md) | The Test provider becomes `DevelopmentOnly`, amending WEB-0045 | Yes | phase 4, auth |
| [core](specs/core.md) §13 | ARCH-0151 names a structural guard spec (§4) and a fleet check (§12, enforcement summary, implementation order). The specs now hold those rules by shape and by one conformance class per layer | Amend the four lines of ARCH-0151 to match | C7 |

Questions that are a store's own (DuckDB constraint codes, CouchDB pushed sorts, Mongo transactions,
`IgnoreCase` pushdown, DynamoDB native TTL, native score meaning per vector store, write visibility on Chroma
and Redis vector) are settled by measurement inside their phase 3 task, not by the owner.

## Entries

### B1 · Baseline — Done

**Commit:** the child of `84db11d36`. **Lead:** Sonnet session, 2026-12-02, in the main checkout (the app could not
create a worktree).

`forge-verify -All` at `84db11d36`: record 14 of 14 adapters green; vector 10 of 11 green, Milvus not run (its
fixture's `minio/minio` image cannot be pulled). Adapter sizes and the guard counts are in
[BASELINE.md](BASELINE.md).

**What the baseline does not cover.** `forge-verify` runs only the `Aodb` conformance specs: 6 per record adapter
(11 for Mongo) and 28 per vector adapter. It is not a connector's whole test project, and the three known
Firebird failures sit outside it. D8 records the whole matrix before any family is rebuilt. Until then a task
that touches the data pipeline also runs the whole test projects of the docker-free connectors (acceptance
contract, item 3).

### C1 · `BoundedMemo` — Done

**Commit:** `84db11d36`. **Reviewed:** consultant, 2026-12-02. **Lead:** Opus session, 2026-12-02.

**Explore summary.** Task: one public bounded, single-flight memo in `Koan.Core`, replacing Data's internal
`BoundedSingleFlightCache`. Intent and expression: a layer or adapter holds per-key values or resources with
`new BoundedMemo<TKey,TValue>(capacity, ...)` and `Get` / `Rent`; no registration, no option type. Guarantee: one
creation per key however many callers ask at once, a bound that evicts the least recently used instead of refusing,
failures not kept unless declared, and a rented resource never disposed while leased. Corrections: a creation that
asks for its own key throws instead of waiting for itself; a key used through both `Get` and `Rent` throws. Code
read: `BoundedSingleFlightCache` (with its trimming note), its two readers `DataService` and `DataSourceRegistry`,
`KeyedLeaseGate` (the separate primitive core 5.1 keeps), and the Data specs that pinned the old at-capacity throw.
Owner: `Koan.Core.Concurrency`, beside `IKeyedLeaseGate`. Disposition: old type rebuilt as the core tool and deleted.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0; 1 warning, CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13`, which this task does not touch (not new) |
| `BoundedMemoSpec` (14 specs) in `Koan.Core.Tests` | 14/14 passed, three runs; the whole project 391/391 (including `AsyncSuffixConformanceSpec`) |
| `Koan.Tests.Data.Core` | 1001/1001 passed, exit 0 (run before the review change; the two spec classes below re-ran after it) |
| `Koan.Data.Cutover.Tests`, `DefaultRouteTransitionSpec` (NK-170) | 7/7 passed |
| `AggregateConfigHostOwnershipSpec`, `SourcePolicySpec` after the review change | 55/55 passed |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 (record InMemory, Json, Sqlite; vector InMemory, SqliteVec) |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0 |

**Public surface.** `BoundedMemo<TKey,TValue> : IAsyncDisposable`: constructor `(capacity, expireAfter?,
keepFailuresFor?, comparer?, time?)`; `Get(key, Func<TKey,TValue>)`; `Get(key, Func<TKey,CancellationToken,
ValueTask<TValue>>, ct)`; `Rent(key, same factory, ct)` returning the nested `Lease : IAsyncDisposable` with
`Value`; `TryGet(key, out value)`; `DisposeAsync()`.

**Deviations from the card.**

1. *Two Data specs changed their expectation*, because core 5.1 changes the property they pinned (at capacity:
   throws → evicts the least recently used). `AggregateConfigHostOwnershipSpec.Repository_capacity_rejects_before_
   constructing_an_unadmitted_provider_resource` became `Repository_capacity_evicts_the_least_recently_used_route`;
   it counts creations per Entity because the host's outbox worker also takes a repository and shares a bound of 1.
   `SourcePolicySpec.Source_catalog_rejects_duplicates_capacity_and_every_change_after_freeze` now checks that a
   full plan cache admits a new plan; the source-catalog capacity check in it is unchanged.
2. *The `supersedes` admission hook (NK-170) is gone*, with `DataService.CacheKey.Supersedes`. A repository whose
   binding has moved on is never asked for again, so least-recently-used eviction removes it; the NK-170 cutover
   spec still passes.
3. *Expiry and failure retention are declared per memo* (constructor) and measured per entry from its creation.
   No caller in the spec needs a lifetime chosen by the factory.
4. *Two `Get` overloads*, synchronous and async. Data's readers are synchronous, and the other way would put
   sync-over-async at every synchronous caller. `Rent` is async only.
5. *One top-level type with a nested `Lease`*; `Rent` cannot return a lease without one.
6. *`TryGet` keeps the old type's semantics* (waits for a creation in another flow, reads absent for one in this
   flow) through an `AsyncLocal` record of the creations in progress instead of a re-entrant monitor. The same
   record turns a creation that asks for its own key into a correction; the old type recursed into the factory.
7. *Ownership follows the verb*: `Get` values are never disposed, `Rent` values are, and mixing them on one key
   throws. The memo is `IAsyncDisposable` so that C4's client holder can release connections at shutdown.
8. *Review change (consultant, 2026-12-02).* Eviction at capacity prefers the least recently used entry whose
   creation has finished, and drops one still being created only when every entry is; otherwise a full memo
   admitted a second creator for a key in flight. Spec:
   `At_capacity_a_finished_entry_is_evicted_before_one_still_being_created`. The consultant accepted the surface,
   `TryGet`'s semantics, dropping `Supersedes`, and memo-wide `expireAfter` (deviation 3).
9. The old constructor's `name` parameter is gone: it named the cache in the at-capacity error, which no longer
   exists. `Koan.Core.Tests` gained a `Microsoft.Extensions.TimeProvider.Testing` reference (already centrally
   versioned) for the expiry specs.

**Renames.** `GetOrAdd` → `Get`; `TryGetCompleted` → `TryGet`. The type keeps the spec's name.
**Types deleted.** `Koan.Data.Core.Runtime.BoundedSingleFlightCache` (the namespace had no other type).
**Bridge users remaining.** Legacy repository path: not yet created. `IDescribesCapabilities`: 31 files in `src`.
**Adapter lines.** No adapter changed.

**Seen, not done.**

- CS0419 (ambiguous `cref` to `Verify`) in `src/Koan.Identity/Audit/AuditChain.cs:13`.
- `docs/MEMORY.md:653`, `FINDINGS.md` D6 and the data-root inventory still name `BoundedSingleFlightCache`. They are
  dated records and evidence, so this task leaves them as they are.
