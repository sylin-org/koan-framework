---
type: GUIDE
domain: architecture
title: "Adapter convergence: phase 0 card"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: one task card; paths and counts are as of authoring and must be verified
---

# Phase 0: baseline

Read [BOOTSTRAP.md](../BOOTSTRAP.md) first.

## B1 · Baseline results and adapter sizes

**Why.** The rebuild is judged on two things: no store behaves worse, and every adapter is smaller. Neither can
be shown without a record of today.

**Deliver.** One file, `docs/initiatives/adapter-convergence/BASELINE.md`, with:

1. Per adapter and plane, the result of `pwsh scripts/forge-verify.ps1 -All -Output json`: passed, failed and
   skipped counts, and the name of every failing or skipped spec. Run it with Docker available. A store whose
   container cannot start is recorded as "not run", with the reason; it is not a failure of this task.
2. Per adapter, the source line count of its project (non-generated `.cs` files under its `src` directory),
   beside the estimate in its family page. The inventory managers' counts are the starting point; recount.
3. The count of each thing the fleet guard will forbid, in `src/Connectors` and in `src` as a whole:
   `new HttpClient`, `new JsonSerializerOptions`, `DateTime.UtcNow`, `Message.Contains` inside a catch filter or
   handler, `IDescribesCapabilities`, `DataCaps`, `ManagedFieldWriteScope`, `EntityContext.Current`. As of
   authoring: 24, 18, 12, 3 (connectors only), 31, 70, 25 and 49 files in `src`.

**Do not** fix anything, and do not run `scripts/test-all.ps1`.

**Proof.** `BASELINE.md` exists, `pwsh scripts/docs-lint.ps1` reports `Errors: 0`, and the three Firebird
failures named in BOOTSTRAP appear in it (or the entry says they no longer fail).

**Role.** A lead on a cheaper model is enough; no layer code is written.
