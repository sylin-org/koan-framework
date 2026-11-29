---
type: GUIDE
domain: framework
title: "T3 implementation contract - index"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: index of the implementation contract for T3a and T3b under accepted DATA-0183; not implemented
---

# T3 implementation contract

This folder is engineering evidence for Track T3 of the [Koan v2.1 Epic](../README.md). It is not an application pattern
and nothing in it is implemented or has been built or run.

**Authority:** [DATA-0183](../../../decisions/DATA-0183-storage-overlays-columns-layout-read-only-and-schema-investigation.md),
**accepted** on 2026-11-29 with the Principal Evaluator's rulings Q1-Q8 and nine implementation rules. Where a file here and
the ADR disagree, the ADR wins.

**Status:** this is the implementation contract for workers who cannot compile. It is split into two sequential atomic
commits:

- **T3a** - `[Storage(Layout, ReadOnly)]`, `StorageLayout`, `[FrameworkEntity]`, deletion of `ReadOnlyAttribute`; `BoundPlan`
  and `DescribeCatalog` on six implementations; convention, `[Column]` and `[RenamedFrom]` binding with automatic codecs;
  F11 and the MySQL projection guard; the read-only chokepoint and its HTTP 405, OpenAPI, `client.mjs`, `Koan-Access` and MCP
  projections; `TEntity.Schema.Investigate`; the Columns-source cutover; the legacy-database recipe. Five work packages.
- **T3b** - `[Stored]` and `[StoredValue]` encodings, custom property codecs, decode errors naming row key, column and value
  with an opt-in fallback, and `EntityRowConverter<TEntity>`. Three work packages.

Member names are the anchors; line numbers were re-verified at 0aae5ab73 (whose `src/` equals e00856c11) and are hints,
because other workers edit the tree concurrently.

## Files

| File | Contents |
|---|---|
| [01-decision.md](01-decision.md) | Decision summary, where the Epic and the rulings disagree with the tree and what the contract does, the design rulings |
| [02-public-surface.md](02-public-surface.md) | Every new or changed public type and member, with its commit |
| [03a-internal-seam-binding.md](03a-internal-seam-binding.md) | Storage policy resolution, the bound plan, name binding, automatic codecs, declared encodings, the converter binding |
| [03b-internal-seam-branch-points.md](03b-internal-seam-branch-points.md) | Exact branch points in existing members: relational, adapters, pipeline, Web, OpenAPI, `client.mjs`, `Koan-Access`, MCP |
| [04-failures-and-facts.md](04-failures-and-facts.md) | Every code, corrective failure text and fact |
| [05-investigation.md](05-investigation.md) | The catalog-only report, its instruction, the Studio route and the MCP tool |
| [06-cutover.md](06-cutover.md) | The cutover change and its proof |
| [07-test-plan.md](07-test-plan.md) | Specs by commit and lane, each with the production revert that reddens it |
| [08-work-packages.md](08-work-packages.md) | T3a and T3b packages with disjoint globs, order and handoffs |
| [09-risks.md](09-risks.md) | Risk register with mitigations |

## How it was produced

Five read-only maps of the tree, three independent designs, two adversarial reviews and one synthesis (2026-11-28); the
owner's decisions and the proposed ADR (2026-11-29); the Principal Evaluator's rulings (2026-11-29); then this revision,
written against the source each ruling names.

## Record of amendments applied on 2026-11-29

The proposed contract listed amendments it still needed. All are applied:

| Amendment | Applied in |
|---|---|
| Layout and read-only are properties of `[Storage]` (no `[StorageLayout]` attribute); the enum is `StorageLayout` | 02, 03a, 04, 05, 06, 08 |
| `[Column]` names the physical column in Columns and only the projected column in Document (Q1) | 01, 03a R5/R9, 03b H6, 07 |
| Declared encodings, custom codecs, decode errors with fallback (T3b) | 02 section 3, 03a section 8, 03b N, 04, 07 |
| The row converter with static bind-time columns (Q5), in T3b (Q8) | 02 section 3.4, 03a section 9, 03b M, 07, 08 |
| Read-only: one `EffectiveStoragePolicy`, the `Access` ceiling, the top-of-pipeline chokepoint (Q2, trap 3) | 02, 03a section 1, 03b P, 04, 07 |
| Read-only projected to HTTP 405, OpenAPI, `client.mjs`, `Koan-Access`, MCP (trap 4) | 03b Q, 07, 08 T3a-5 |
| `[ReadOnly]` deleted (Q7) | 02 section 2.3, 08 T3a-1 |
| A relational layout on a non-relational adapter is a notice and a fact | 03a section 1.2, 04 section 10 |
| Naive timestamps refused without a zone (Q3); investigation catalog-only (Q4) | 03a section 7, 05 |
| Framework entities shielded; Outbox/Jobs read-only startup failure (trap 2) | 02 section 2.4, 03a section 1.3, 04, 07, 08 |
| SQLite rowid, identity alignment, Guid text key paging, `[Classified]` traits, empty SET, `UpsertMany` W1, enum underlying type, `_generatedSetter` (traps 5-9) | 03a, 03b, 07, 08 |
| Work packages re-cut for two commits, including Koan.Web, OpenAPI, `client.mjs` and Koan.Mcp owners | 08 |

## Record of the audit applied on 2026-11-29

| Finding | Rule now in the contract | Applied in |
|---|---|---|
| Investigation ran readiness and could provision | the `SchemaInvestigate` instruction's `Guard` passes `ensureReadiness: false` | 03b P5, 07, 08 T3a-2, ADR section 9 |
| Variants split the one policy | a family variant takes its root's policy; a variant's own `Layout`/`ReadOnly` fails startup (F0e) | 02 sections 2.2 and 6.2, 03a sections 1.2-1.3, 04, 07, 09 R13, ADR rule 1 |
| Outward policy reads activated routes | `EntityStoragePolicies.For` resolves the pure route decision and constructs no repository | 03a section 1.2, 03b Q, 07, 09 R9 |
| A decode error's value reached Problems, MCP results and logs | no exception message (inner ones included) carries a row value; the value is only in `StoredValueException.StoredValue` | 02 section 3.5, 03a sections 7-8, 03b N, 04 sections 2 and 8, 07, 08 T3b, 09 R12, ADR section 5 |
| Trap 9's setter had no failing spec | `RelationalEntityPlanAotSourceSpec`; the setter uses `EntityShape<TEntity>.Current.SetIdBoxed` | 03b D15, 07, 08, 09 R7 |
| The `ReplaceCore` revert was unreachable | `SqliteColumnsWriteFenceSpec` drives `ReplaceIf` | 03b D1, 04 W6, 07 |
| A naive `DateTime` read as UTC | `DateTimeOffset` on an Unknown column is refused; the Core conversion accepts `Kind = Utc` only | 03a section 7, 04, 07, 08 |
| The cascade check pre-empted the source ceiling | `DemandDeleteAdmissible`: source ceiling, parent RO1, then cascade RO2 | 03b P2, 07, 08, ADR rule 3 |
| A generated-key insert with no writable column | W6 on every route | 03b D3 and D7, 04 W6, 07, ADR rule 8 |
