---
type: REFERENCE
domain: data
title: "Partitions"
audience: [ai-agents, developers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: not-yet-tested
  scope: docs/capabilities/data/partitions.md - authored against EntityContext.Partition, EntityContext.SubPartition, EntityScope.InPartition, Data.Move (GuardVersions, DeferOnTransactionCommit), and [Index]
---

# Partitions

Route an Entity to a named physical or logical partition when operational lifecycle stages need separate storage containers, and relocate settled rows with `Data.Move(...)`.

## You need

| Piece | Package | Note |
|---|---|---|
| `EntityContext.Partition(...)`, `EntityContext.SubPartition(...)`, `EntityScope<T>.InPartition(...)`, `Data.Move(...)`, `[Index]` | `Sylin.Koan.Data.Core` (built-in via `Sylin.Koan.App`) | scopes reads/writes to a partition or moves settled batches between partitions |
| One Entity store | [choose by topology](entity-stores.md) | partitions create or address per-partition containers on first use |

## The constraint box

> **The constraint:** A partition is a storage-level isolation boundary, not an application query index and not tenant authorization. Queries never fan out across partitions automatically, and `Columns` layout tables with fixed single-table bindings refuse partition routing.

## When to partition: lifecycle temperature, never active taxonomy

* **Use partitions for operational temperature:** Keep the default (unpartitioned) container strictly for the **live operational working set** so routine `Entity.Get`, `Entity.Where`, `Entity.Mutate`, and index scans stay small and fast, and relocate non-operational / terminal rows (`Data.Move`) to cold partitions (`archive`, `historical`, `quarantine`, `log-yyyy-MM`) once settled.
* **Never partition active domain taxonomy or in-flight status:** Splitting active rows that live workflows read and mutate together (e.g. `provisional` vs `listed` entities, or `primary` vs `alias` lookup keys) forces sequential multi-partition point probes, defeats server-side `OrderBy`/`Skip`/`Take`/`Count` pushdown, and breaks 1-hop `Entity.Get(id)` / `Entity.Mutate(id, ...)`. Use `[Index]`ed properties and `EntityScope<T>` for active domain slices instead.

| Scenario | Approach | Why |
|---|---|---|
| Live working set vs. settled terminal records (`archive`, `historical`, `quarantine`, `log-yyyy-MM`) | Default container + `Data.Move()` to cold partitions | Keeps live indexes compact without breaking active lookups |
| Active status or domain taxonomy (`provisional` vs `listed`, `primary` vs `alias`) | `[Index]` properties + `Entity.Where(...).Sort(...).Page(...)` | Preserves 1-hop `Get`/`Mutate` and server-side query pushdown |
| Multi-tenant customer isolation | `Tenant.Use(id)` | Enforces cross-pillar tenant policy rather than bare container suffixes |

## Usage

```csharp
// Keep live operational rows in the default container with [Index]ed taxonomy fields:
public class Listing : Entity
{
    [Index]
    public string Stage { get; set; } = "provisional"; // "provisional", "listed", "settled"
}

var provisional = await Listing.Where(x => x.Stage == "provisional")
    .Sort("-CreatedAt")
    .Page(1, 50, ct);

// Relocate settled terminal rows out of the hot working set into a cold partition:
await Listing.Move(x => x.Stage == "settled")
    .To(partition: "archive")
    .Run(ct);

// Read cold historical rows explicitly when needed:
var archived = await Listing.InPartition("archive").Page(1, 50, ct);
```

## Base partition, nested partitions, and fenced moves

- **`""` is the base container.** `EntityContext.Partition("")` clears any ambient partition, and a `partition: ""`
  argument on `Remove`, `Transition`, `Mutate`, `MutateOrInsert`, `Import`, `Insert`, `Save`, or a transfer's
  `FromPartition("")` / `ToPartition("")` targets the unpartitioned container. `partition: null` inherits the
  ambient partition.
- **`EntityContext.SubPartition(segment)` nests.** Inside an ambient partition it composes `"{current}.{segment}"`
  (separator `.`), at base scope it is just `segment`, and `null` or `""` leave the scope unchanged. A segment may
  contain only letters, digits, `-`, `.`, and `_`; anything else throws `ArgumentException`.
- **Fence moves on `[Version]` entities.** `.GuardVersions()` skips the destination write for a row whose id the
  destination already holds at an equal or newer `[Version]`; the source copy of that row is still removed, because
  the destination's row wins. Independently of `.GuardVersions()`, a move removes a source row only while it is
  unchanged since it was read: on a `[Version]` entity it uses a conditional delete on the copied version where the
  adapter supports one, so a concurrent `Mutate` on the source stays in place and is reported as a conflict.
- **`.DeferOnTransactionCommit()`** makes a move started inside an open transaction run after that transaction
  commits (and not at all on rollback) and returns an empty `Move` result immediately.

```csharp
using (EntityContext.Partition("t1"))
using (EntityContext.SubPartition("hot"))          // partition "t1.hot"
{
    await Listing.Move(x => x.Stage == "settled")
        .ToPartition("t1.archive")
        .GuardVersions()
        .Run(ct);
}
```

## Leaves

- **Context grammar:** [Entity capability hooks](entities.md#context-hooks)
- **Store selection:** [Entity stores](entity-stores.md)
- **Tenancy boundary:** [Tenant isolation](../trust/tenant-isolation.md)
- **Full context guide:** [Context routing: partitions, sources, and adapters](../../guides/entity-capabilities-howto.md#7-context-routing-partitions-sources-and-adapters)
