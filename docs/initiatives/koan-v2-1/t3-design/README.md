---
type: GUIDE
domain: framework
title: "T3 design contract - index and amendments"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: index of synthesized design evidence for Track T3; not implemented
---

# T3 design contract

This folder is engineering evidence for Track T3 of the [Koan v2.1 Epic](../README.md). It is not an
application pattern and nothing in it is implemented.

**Authority:** [DATA-0183](../../../decisions/DATA-0183-storage-overlays-columns-layout-read-only-and-schema-investigation.md)
(status `proposed`) records the decisions, the owner's rulings of 2026-11-29, and the questions open for
evaluation. These files hold the mechanics the ADR relies on: signatures, branch points, failure texts, the
test plan and the work packages.

## How it was produced

1. Five read-only maps of the tree at `e00856c11`: the relational write and hydrate path, the query path,
   schema orchestration, the abstractions and source generator, and the Cutover, Studio and MCP surfaces.
2. Three independent designs from different angles: smallest seam, data safety first, and shippable
   vertical slice.
3. Two adversarial reviews, one against the source and one against the repository's laws. Neither found a
   design fatally broken; both found call sites and oracle requirements all three had missed.
4. One synthesis, which is what these files are.

No build or test was run in producing it. Line numbers refer to `e00856c11`.

## Files

| File | Contents |
|---|---|
| [01-decision.md](01-decision.md) | Decision summary, where the Epic disagrees with the tree, and the rulings between the three designs |
| [02-public-surface.md](02-public-surface.md) | Every new type, attribute and member with its signature and location |
| [03a-internal-seam-binding.md](03a-internal-seam-binding.md) | The bound plan, catalog binding, name resolution and codec selection |
| [03b-internal-seam-branch-points.md](03b-internal-seam-branch-points.md) | The exact branch points in existing members, per adapter |
| [04-failures-and-facts.md](04-failures-and-facts.md) | Each corrective failure with its condition and text; fact keys |
| [05-investigation.md](05-investigation.md) | The investigation report, its instruction, the Studio route and the MCP tool |
| [06-cutover.md](06-cutover.md) | The cutover change and its proof |
| [07-test-plan.md](07-test-plan.md) | Projects, specs, how each can fail, and what is left to container lanes |
| [08-work-packages.md](08-work-packages.md) | Disjoint file ownership and dependency order |
| [09-risks.md](09-risks.md) | Risk register with mitigations |

## Amendments the contract still needs

The contract predates the owner's decisions. Before any implementation starts, these files must be revised
to match DATA-0183:

| Decision in DATA-0183 | What the contract says today | Files affected |
|---|---|---|
| Layout and read-only are properties of `[Storage]` | A separate `[StorageLayout]` attribute; no read-only concept | 02, 03a, 08 |
| `[Column]` and property `[StorageName]` name the physical column in both layouts | Name resolution applies to the Columns layout only | 02, 03a, 03b |
| Declared value encodings (`[Stored]`, `[StoredValue]`) and a per-property custom codec | Codecs are chosen from the CLR type and the column family alone | 02, 03a, 04, 07 |
| An unrecognized stored value fails the read by name, with an opt-in fallback | Not addressed | 03a, 04, 07 |
| An entity row converter, in the first commit | Not present; split and merged columns were out of scope | 02, 03a, 03b, 04, 07, 08 |
| Read-only storage: attribute default, per-source override, one write chokepoint | Source-level policy only | 02, 03b, 04, 07, 08 |
| Read-only projects to HTTP, OpenAPI and MCP | Not present | 02, 07, 08 |
| The unused `[ReadOnly]` attribute is deleted | Not mentioned | 02, 08 |
| A relational layout on a non-relational adapter is a notice and a fact | Non-relational answers were deferred | 04, 05 |

The work packages in [08-work-packages.md](08-work-packages.md) must be re-cut: the added scope touches
`Koan.Web`, the OpenAPI projection and `Koan.Mcp`, which the current packages do not own.
