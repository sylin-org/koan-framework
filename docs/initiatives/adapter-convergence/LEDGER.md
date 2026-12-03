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
  scope: progress record; no task has started
---

# Ledger

The one authoritative record of progress. If this file and your recollection disagree, this file is right.
Update it in the same commit as the work it describes, or immediately after recording BLOCKED.

## RESUME HERE

> **Next task:** B1 (baseline), then C1
> **State:** specs accepted on 2026-12-02; no task started; implementation waits for the owner's start
> **Last commit touching this initiative:** the commit that added this file

Update these three lines before you start a task, so an interruption leaves an accurate resume point.

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| B1 | Baseline results and adapter sizes | Not started | | |
| C1 | `BoundedMemo` | Not started | | |
| C2 | Failure kinds, `Secret`, `CredentialResolver` | Not started | | |
| C3 | `AdapterHttp` | Not started | | |
| C4 | Probe, `auto`, `LocalRoute`, clients per route | Not started | | |
| C5 | Node graph and initialization pipeline | Not started | | |
| C6 | `CapabilityBinding`, `AdapterWorker`, `RetrySchedule` | Not started | | |
| C7 | Fleet guard | Not started | | |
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

Questions that are a store's own (DuckDB constraint codes, CouchDB pushed sorts, Mongo transactions,
`IgnoreCase` pushdown, DynamoDB native TTL, native score meaning per vector store, write visibility on Chroma
and Redis vector) are settled by measurement inside their phase 3 task, not by the owner.

## Entries

None yet.
