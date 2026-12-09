---
type: GUIDE
domain: architecture
title: "Adapter convergence"
audience: [architects, maintainers, ai-agents]
status: archived
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: charter, roadmap and acceptance contract; the specs are accepted and no task has started
---

# Adapter convergence

**Status: Closed (2026-12-09).** The epic is complete and archived. The record is the [ledger](LEDGER.md); what stays deferred is in [deferred capabilities](../../engineering/deferred-capabilities.md) sections 9 and 10.

**Mission.** Rebuild every adapter family on layers that own the shared work, so that an adapter contains only
what its store alone can say.

Read [ARCH-0151](../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md) first. It is normative.
The [layer specs](specs/README.md) are the design; this file is the execution surface and restates neither.

## Read in this order

1. ARCH-0151.
2. [BOOTSTRAP.md](BOOTSTRAP.md): ground rules, roles, authority order, failure protocol.
3. [LEDGER.md](LEDGER.md): the one record of progress, with the resume point.
4. The spec for your layer: [core](specs/core.md), [data](specs/data.md), then the family page.
5. Your task card under [tasks](tasks/).

[FINDINGS.md](FINDINGS.md) and [inventory](inventory/README.md) are evidence. No finding is fixed in isolation:
it closes when the layer that owns its rule lands. Duplicated standards and misplaced complexity seen along the
way go to the consolidation register in the ledger.

## Roadmap

Dependency-ordered. Every task leaves the solution building and its focused suites passing, so stopping after
any task is a coherent state.

| Phase | Tasks | What lands | Cards |
|---|---|---|---|
| 0 Baseline | B1 | Today's conformance results and adapter sizes, recorded so a regression and the outcome are both measurable | [phase 0](tasks/phase-0-baseline.md) |
| 1 Core | C1 to C8 | The core adapter layer, proved on Redis and the OpenAI-compatible sub-layer | [phase 1](tasks/phase-1-core.md) |
| 2 Data root | D1 to D8 | Entity catalog, operation context, the five primitives and the pipeline's primitive path (proved on InMemory and Json), capability binding, data tools, mandate specs on every store | [phase 2](tasks/phase-2-data.md) |
| 3 Data families | K, R, X, V | Key-value (Redis, DynamoDB); relational layer, proved on SQLite and PostgreSQL, then the other five; document stores (CouchDB, Couchbase, Mongo); vector layer, proved on InMemory, Qdrant and PgVector, then the other eight | written when phase 2 is under way, by the family's lead from its spec |
| 4 Other families | A, S, H, M, W | AI, storage, cache, messaging; auth onto the core parts | written when each spec is accepted |
| 5 Close | Z0 to C2 | The last legacy fakes and the bridges deleted, one stream algorithm, the whole run (twice: on the converged tree and at the close), the HTTP source tool under the non-relational factories, the baseline measured again, ARCH-0151 and the adapter standards updated to "implemented" | [phase 5](tasks/phase-5-close.md) |

Phases 3 and 4 do not depend on each other: phase 4 needs only phase 1. Within phase 3 the order is key-value,
relational, document, vector. Inside a family, the layer and its two proof adapters land first, one after the
other; the remaining adapters may then be rebuilt in parallel, one worktree each.

## Bridges

Break and rebuild is the posture: no compatibility shim, no `[Obsolete]`, no forwarding type. The one exception
is a **bridge**, so that the tree builds while a family moves. A bridge is listed here, has one owner, and is
deleted by a named task.

| Bridge | Exists from | Purpose | Deleted by |
|---|---|---|---|
| Legacy repository path in the data pipeline | D5 | Stores not yet rebuilt keep running on today's repository contract, with the pipeline setting the ambient values they read | the last phase 3 task |
| `IDescribesCapabilities` for non-data families | C6 | Families not yet rebuilt keep describing capabilities | the last phase 4 task |

The ledger counts each bridge's remaining users. A task may not add a bridge; a need for one is a question for
the consultant.

## Acceptance contract

A task is complete when all of these hold.

1. `dotnet build Koan.sln` succeeds with no new warnings.
2. Every proof command on its card exits `0`. For `scripts/forge-verify.ps1`, exit `2` means specs were
   skipped and is not acceptance.
3. A task that touches the data pipeline also passes `pwsh scripts/forge-verify.ps1 -DockerFree` and the whole
   test projects of the docker-free connectors (InMemory, Json, SQLite, SqliteVec): `forge-verify` runs only the
   `Aodb` conformance specs. A task that rebuilds an adapter passes that adapter's whole test project.
4. Every type its card lists under **Delete** is gone, with its readers moved. Nothing forwards to a
   replacement.
5. No new type exists that the spec does not name, unless the ledger entry says why.
6. `pwsh scripts/docs-lint.ps1` reports `Errors: 0`, and `pwsh scripts/skills-verify.ps1 -Structure` exits `0`.
7. The project `README.md` and `TECHNICAL.md` of each project whose public surface changed say what is true
   now.
8. The consultant has reviewed the diff of every layer change (an adapter rebuild is reviewed by its results
   and a sample).
9. The ledger is updated in the same commit.

The whole-solution test run is not part of a task. It runs once, in phase 5.

## Completion

The initiative is complete when phase 5 is done: no bridge remains, every adapter derives its chain's one
conformance class, the consolidation register has no open row, and the full run is green. It then moves to the
archive. It did, on 2026-12-09.
