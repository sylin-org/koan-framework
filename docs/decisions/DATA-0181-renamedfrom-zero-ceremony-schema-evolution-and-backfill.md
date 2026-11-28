---
id: DATA-0181
slug: renamedfrom-zero-ceremony-schema-evolution-and-backfill
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: current
date: 2026-11-28
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: "[RenamedFrom] compile-time metadata (KOAN016), read-time deserialization/SQL COALESCE aliasing, TEntity.Schema.Backfill, and schema runtime facts"
title: Wire [RenamedFrom] into compile-time shapes, zero-overhead read aliasing, SQL COALESCE translation, and TEntity.Schema.Backfill with live drift facts
related:
  - ARCH-0149
  - DATA-0121
  - DATA-0136
  - DATA-0172
---

# DATA-0181: Wire [RenamedFrom] into compile-time shapes, zero-overhead read aliasing, SQL COALESCE translation, and TEntity.Schema.Backfill with live drift facts

## Context

`RenamedFromAttribute` (`[RenamedFrom("OldName")]`) existed in `Koan.Data.Abstractions.Annotations` as a passive marker intended for future rebuild/copy tooling, leaving real applications with an uncomfortable choice whenever a domain property was renamed:

1. **Existing stored rows silently dropped old values on read.** Documents written under `"OldName"` deserialized to the property's default value (`null` or `0`), and relational JSON queries (`SqlFilterTranslator`) missed rows whose stored JSON document still held `$.OldName` instead of `$.NewName`.
2. **Conflicting aliases failed late or silently.** Nothing checked at compile time whether two properties claimed the same `[RenamedFrom]` alias or whether an alias collided with a current property name on the same entity hierarchy.
3. **Migrating stored rows required bespoke scripts.** Applications lacked a built-in, bounded, idempotent backfill operation (`TEntity.Schema.Backfill(...)`) and had no runtime facts reporting active aliases, remaining schema drift, or backfill progress.

**The business sentence:** decorate a renamed property with `[RenamedFrom("LegacyTitle")]` once, immediately read and query both old and new stored rows with zero overhead on unaliased entities, inspect drift in runtime facts, and converge stored documents on demand via `await Article.Schema.Backfill()`.

```csharp
public class Article : Entity
{
    [RenamedFrom("Heading")]
    public string Title { get; set; } = "";
}

var matches = await Article.Where(a => a.Title == "Hello"); // reads both Heading and Title
var receipt = await Article.Schema.Backfill(batchSize: 500, ct);
```

## Decision

1. **Compile `[RenamedFrom]` metadata into `GeneratedEntityShapeSpec` and enforce `KOAN016` at build time.**
   - `RegistrySourceGenerator` emits property alias maps directly into `GeneratedEntityShapeSpec<TEntity>` (with reflection fallback for ungenerated test types), exposing whether an entity has any declared aliases as an immutable O(1) flag.
   - `EntityAnnotationAnalyzer` adds **`KOAN016`**: emits a compile-time error when a `[RenamedFrom("...")]` alias is empty/whitespace, collides with an existing property's canonical or storage name on the entity hierarchy, or is claimed by more than one property on the same entity.

2. **Apply zero-overhead read aliasing in `EntityJsonSerialization`, `RelationalManagedMapping`, and `SqlFilterTranslator`.**
   - **Zero-overhead fast path:** Entities without any `[RenamedFrom]` declarations incur zero additional allocations, dictionary lookups, or SQL expression wrapping.
   - **`EntityJsonSerialization`:** During materialization (`MaterializeCore` / `EntityJsonConverter`), if the canonical property name is absent from the JSON payload and a declared `[RenamedFrom]` alias key is present, the alias value populates the canonical property while writes always emit the canonical name only.
   - **`RelationalManagedMapping` & `SqlFilterTranslator`:** Projected computed columns and JSON-path filter/sort translations emit dialect-neutral `COALESCE(current_path, alias_1, alias_2, ...)` expressions (ordered from canonical name through declared aliases), so `Where(...)`, `Sort(...)`, and relational indexes match both migrated and legacy rows transparently.

3. **Expose `TEntity.Schema.Backfill(batchSize, ct)` and live schema facts.**
   - `TEntity.Schema` (`EntitySchemaStatics<TEntity>`) exposes `Backfill(int batchSize = 250, CancellationToken ct = default)`, which streams pages in bounded batches, re-materializes rows carrying legacy alias keys, re-saves them in canonical form (preserving concurrency/lifecycle invariants), and returns a structured backfill receipt (scanned, updated, remaining).
   - Emit and update runtime facts (`/.well-known/Koan/facts` and `koan://facts`) for **`koan.data.schema.aliases`** (declared alias map per entity), **`koan.data.schema.drift`** (observed unmigrated alias or repairable column drift status), and **`koan.data.schema.backfill`** (last backfill receipt/outcome).

## Consequences

- **Positive:** Property renames deploy without downtime, dual-write glue code, or immediate table rewrites, because reads and queries span legacy and canonical names seamlessly.
- **Positive:** Entities without `[RenamedFrom]` pay zero runtime or SQL cost.
- **Positive:** Alias collisions and invalid renames fail immediately in the IDE and CI via `KOAN016`.
- **Negative / Neutral:** Until `TEntity.Schema.Backfill(...)` completes, stores without relational `COALESCE` support (such as non-SQL document stores) rely on framework read-time fallback if querying directly on legacy-only rows.

## Coalescence

- **Owners:** `Koan.Data.Abstractions` (`RenamedFromAttribute`), `Koan.Core.Registry.Generators` (`RegistrySourceGenerator`, `EntityAnnotationAnalyzer` `KOAN016`), `Koan.Data.Core` (`GeneratedEntityShapeSpec`, `EntityJsonSerialization`, `TEntity.Schema.Backfill`), and `Koan.Data.Relational` (`RelationalManagedMapping`, `SqlFilterTranslator`).
