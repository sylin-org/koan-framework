---
id: DATA-0183
slug: storage-overlays-columns-layout-read-only-and-schema-investigation
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: proposed
date: 2026-11-29
last_updated: 2026-11-29
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: design record only; no implementation exists and nothing in this record has been executed
title: Bind Entities to tables Koan did not shape through storage overlays - Columns layout, declared names and encodings, a row converter, read-only storage, and schema investigation
related:
  - DATA-0100
  - DATA-0110
  - DATA-0111
  - DATA-0119
  - DATA-0120
  - DATA-0136
  - ARCH-0093
  - ARCH-0128
  - ARCH-0135
---

# DATA-0183: Bind Entities to tables Koan did not shape through storage overlays - Columns layout, declared names and encodings, a row converter, read-only storage, and schema investigation

> **Status: proposed, awaiting independent evaluation.** No code has been written for this record. The
> owner's decisions of 2026-11-29 are recorded under [Owner decisions](#owner-decisions-2026-11-29); the
> questions still open are under [Open for the evaluator](#open-for-the-evaluator). The mechanics this
> record relies on are in the [T3 design contract](../initiatives/koan-v2-1/t3-design/README.md), which was
> synthesized before those decisions and is amended by them.

## Context

Track T3 of the Koan v2.1 Epic asks for an Entity to bind a pre-existing legacy SQL table that has plain
native columns and no Koan document column, once at the relational spine for every relational adapter, with
a schema-investigation surface and a cutover proof.

Five read-only subsystem maps, three independent designs, and two adversarial reviews against the source
established the following before any design was chosen.

1. **Flat binding already exists.** The DATA-0110 explicit map (`koan.Data.Source(x).Map<T>(...)`) binds flat
   legacy tables today and is proven on SQLite, Postgres, Cockroach, SQL Server and DuckDb. The work is a
   convention and attribute producer for the same mapping, not a second read and write path.
2. **Two unsafe behaviors exist today.** A convention entity that meets an existing table with `Id` and no
   `Json` column, on a managed read-write source, has a `Json` column silently added and then hydrates
   entities that carry only their id. Separately, MySQL's relaxed projection rebuild can replace a
   same-named legacy column that holds values.
3. **`[Column]` is half-honored.** `ProjectionResolver.ColumnNameOf` already resolves `[Column]`, then
   property `[StorageName]`, then the CLR name. Classification and Vector use it. The relational mapping
   compiler does not; it uses the property name.
4. **A `[ReadOnly]` attribute exists and nothing reads it.**
5. **The plan is synchronous and cached.** `Plan()` cannot read a catalog, and it is called at 32 sites,
   including ones no design noticed at first: the Npgsql `Ddl()` helper, analytics composition, and the
   instruction dispatcher.
6. **There are six relational implementations, not seven.** Postgres and Cockroach share one repository.
7. **Only MySQL's schema description returns column states.** The others return none by design, so a
   report-grade catalog read is a new member, not a reuse.

The Epic's wording disagrees with the tree in several places, and the tree wins:
`Data<,>.Schema.InvestigateAsync` does not exist and would break the no-`Async` law; `[Timestamp]` is a save
stamp, not a concurrency token; no rowversion or ETag token exists; the proposed fact name breaks the fact
convention; there is no "MCP Inspector"; `recipes-snapshot.md` does not exist; package API validation is
currently off, not enforced; SQL Server cannot be a cutover source today.

**The business sentence:** point an Entity at a table someone else designed, say what each column is called
and how it encodes its values, read it (and write it, if allowed) with the same Entity code as any other
store, and move its data to a store Koan owns without changing a controller or a query.

```csharp
using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;

[Storage(Name = "LEGACY_CUSTOMERS", Layout = RelationalLayout.Columns, ReadOnly = true)]
public class Customer : Entity<Customer, int>
{
    [Column("CUST_NM")]
    public string Name { get; set; } = "";

    [Column("ACTIVE"), Stored(True = "Y", False = "N")]
    public bool Enabled { get; set; }

    [Column("CREATED_TXT"), Stored(Format = "yyyyMMdd")]
    public DateTime Created { get; set; }

    [Column("STATUS_CD")]
    public Status Status { get; set; }
}

public enum Status { [StoredValue("A")] Active, [StoredValue("S")] Suspended }
```

Attribute and member names in this record are the proposal's working names. They are not final until the
evaluation closes.

## Decision

### 1. Storage is described in overlays, resolved once per host shape

Each layer refines the one before it. The result is compiled once into the existing mapping; no operation
consults attributes or the catalog again.

| Order | Overlay | What it decides |
|---|---|---|
| 1 | Convention | Property to column by name: exact, then case-insensitive, then snake/Pascal fold, then `[RenamedFrom]` |
| 2 | `[Column]` / property `[StorageName]` | The physical name |
| 3 | `[Stored]` / `[StoredValue]` | How the column encodes the value |
| 4 | Per-property custom codec | An encoding the built-in set does not cover |
| 5 | Entity row converter | Whole-row translation for the properties it claims |
| 6 | Per-source configuration | Overrides `Layout` and `ReadOnly` for that source |

### 2. `[Storage]` carries layout and read-only

`[Storage]` gains `Layout` and `ReadOnly` beside its existing `Name` and `Namespace`. It is valid on any
Entity for any adapter.

- **`Layout` is a physical hint.** `RelationalLayout.Document` is today's table and stays byte-for-byte
  unchanged. `RelationalLayout.Columns` binds one property to one native column of a table Koan does not
  shape. A non-relational adapter that meets a relational layout records a startup notice and a fact, and
  operates normally.
- **`ReadOnly` is a guarantee.** It is enforced on every adapter and is never reduced to a log line.

### 3. There is no automatic layout election

A layout is `Columns` only when the Entity or the source says so. A convention entity that meets an existing
table without a document column is refused with a correction naming the attribute property and the
configuration key. This replaces the silent column addition described in Context item 2.

*Why:* a layout elected from the live catalog changes when someone adds, renames or drops a column.

### 4. `[Column]` names the physical column wherever the property has one

The relational mapping compiler resolves names through the existing `ProjectionResolver` order. In the
Columns layout every property has a column. In the Document layout only projected properties do, and there
`[Column]` names the projected column. A name change on a table that already exists is carried by the
existing rename handling and is not reported as drift.

### 5. The Entity declares the encoding, not the SQL type

Koan reads the column's type from the catalog. What the catalog cannot say is what the values mean.

- **Built-in encodings:** boolean value pairs; date and time text formats; epoch seconds and milliseconds;
  enums by name, by number, or by a declared code; a null sentinel; trimming of padded fixed-width text.
- **Each encoding names the column families it accepts.** A mismatch is refused when the plan is bound, by
  property and column. No SQL type string is declared or compared.
- **Queries use the encoding.** An equality comparand is encoded and pushed down. A range filter or a sort
  pushes down only when the encoding preserves order; otherwise the filter is refused by name and the sort
  is declined to the in-memory sorter with a recorded fact.
- **A value the encoding does not recognize fails the read**, naming the row key, the column and the value.
  A declaration may opt into a named fallback value.
- **One codec per binding owns the value form.** Koan's own scalar encoding for columns it wrote does not
  apply to a column it did not write.

### 6. An entity row converter

An Entity may attach a converter that translates between the Entity and the raw row, for the properties it
claims: split and merged columns, packed fields, anything positional.

- It declares the columns it reads and the columns it writes, so Koan can build the column list and protect
  unmapped columns.
- It runs after the declarative overlays.
- A property it owns cannot be filtered or sorted in the store. Such a query is refused by name. It is never
  answered by loading the table.
- The contract is a dictionary of names to values, so it is not relational-specific.

### 7. Read-only storage

- **Precedence:** the attribute is the default; an explicit per-source setting wins, in either direction.
  The decision is recorded as a fact. This is the same rule as `Layout`, and it is what lets a read-only
  legacy source be cut over to a writable target without editing the Entity.
- **Enforcement:** every write is refused before any provider I/O, at the single point all writes cross,
  with a correction naming the attribute property and the configuration key. A source-level read-only
  setting additionally uses the engine's own read-only mode where the adapter has one.
- **Outward projection:** HTTP answers `405` for write verbs on a read-only Entity, the OpenAPI document
  omits those operations, and MCP does not offer write tools for it.
- **The unused `[ReadOnly]` attribute is deleted.** It has no consumer; `[Storage(ReadOnly = true)]` replaces
  it.

### 8. Koan does not shape a table it does not own

A Columns-layout table is never created, altered, indexed, rebuilt or truncated by Koan. A write the table
would reject is refused before SQL: an unmapped `NOT NULL` column without a default blocks inserts, by name.
A property with no column is reported, never dropped silently. Save updates in place for store-generated
keys.

### 9. Schema investigation

`TEntity.Schema.Investigate(ct)` returns a typed report built from catalog metadata: the store paradigm, the
physical name, the key, each property-to-column binding with the overlay that decided it, unmapped columns
with a suggested property, and type findings. It travels as a data instruction behind a capability token. It
is projected as a Development-only Studio route and as an opt-in, grant-gated operations tool for MCP.

### 10. Cutover

A Columns-layout root is a valid cutover source (this amends DATA-0111). Unmapped columns and extra
containers block the cutover unless acknowledged. A Columns-layout target is refused.

## Owner decisions (2026-11-29)

These were decided by the project owner in review and are not open.

1. Layout is an explicit opt-in; there is no `Auto`.
2. Layout and read-only live on `[Storage]`, valid for any adapter. A relational layout on a document
   adapter logs and does not block.
3. `[Column]` takes precedence on a relational store even when the Columns layout is not declared.
4. The Entity can declare each column's physical name and its value encoding, with the `[Stored]` and
   `[StoredValue]` shapes, complemented by a converter attached to the Entity that translates to and from
   raw collections.
5. The unused `[ReadOnly]` attribute is deleted outright, not marked obsolete.
6. Read-only precedence: attribute as default, per-source configuration wins.
7. The row converter is in the first commit.
8. Read-only projects outward to HTTP, OpenAPI and MCP.
9. An unrecognized stored value fails the read naming row, column and value, with an opt-in fallback.

## Open for the evaluator

1. **`[Column]` in the Document layout.** Decision 4 gives it one meaning (the projected column's name). The
   alternative reading of owner decision 3 is stronger: a `[Column]` property is stored *natively* in that
   column even inside a Koan-shaped table. That is a hybrid layout and a larger change. Which is intended?
2. **Per-source override that loosens read-only.** Configuration can make an attribute-read-only Entity
   writable on another source. This is what cutover needs. Is a configuration key an acceptable way to lift
   a guarantee declared in code, given that the decision is recorded as a fact?
3. **Naive date and time columns.** Should binding a `DateTimeOffset` to a column with no offset require a
   declared zone, and refuse otherwise?
4. **Row sampling in `Investigate`.** The report reads only the catalog. A Development-only option that
   samples distinct values would let it suggest an encoding (`Y`, `N`, `y`, a stray blank), at the cost of
   reading data. In, out, or later?
5. **The row converter's contract.** Dictionary of column name to boxed value is adapter-neutral and allocates
   per row. Is that the right trade against a typed reader, and must the converter declare columns
   statically or may it declare them from configuration?
6. **Naming.** `RelationalLayout` on a universal `[Storage]` attribute says who it speaks to; a neutral
   `StorageLayout` would read better if document adapters later honor names and encodings for brownfield
   collections. `[Stored]` and `[StoredValue]` are working names.
7. **Deleting `[ReadOnly]` is a source break** for any external code that references it. Nothing in this
   repository does, and package API validation is off until the framework is announced.
8. **Scope of the first commit.** With the encodings, the converter, and the outward projection included, T3
   is materially larger than the Epic's text. The contract's work packages need re-cutting.

## Deferred, with reasons

| Deferred | Reason |
|---|---|
| Koan creating a Columns-layout table; document-to-columns cutover | Koan cannot know a foreign table's encodings unless it is told, and cutover targets must be empty |
| Managed fields (tenant, soft delete) on a Columns table | They need columns for values that are not properties; refused by name until designed |
| Rowversion and `xmin` concurrency | Needs a read-back after the write |
| Composite keys by convention | The explicit map covers them |
| Partitions, polymorphism, TTL, lexical search, analytics composition, required indexes on Columns | Each depends on a table shape Koan must not impose; refused by name |
| SQL Server legacy `datetime` typing; a MySQL `sql_mode` fence | Container-lane facts not yet measured |
| SQL Server, MySQL, Cockroach and Firebird as cutover sources; non-string cutover keys | The existing DATA-0111 envelope |
| A Studio tab | Belongs to Track T4; the route ships here |
| Source generator and analyzer support for the new attributes | Reflection at plan compile is the current house pattern for these attributes |

## Guarantee and correction

- The Document layout is unchanged on the wire, and every existing suite stays green.
- A table Koan does not own is never shaped by Koan.
- A write Koan can know will be rejected or will lose data is refused before SQL, by name.
- A stored value outside its declared encoding fails the read by name unless a fallback was declared.
- A read-only Entity cannot be written through any Koan surface, and its HTTP, OpenAPI and MCP projections
  say so.
- A query the store cannot answer correctly under a declared encoding is refused or visibly answered in
  memory; it is never answered wrongly.

## Evidence plan

Nothing here has run. The intended proof, from the design contract:

- The existing filter-convergence oracle runs unchanged under the Columns layout on SQLite and DuckDb, over
  tables created by raw SQL, with a raw type read-back so the spec can fail.
- A first-verb spec proves every plan call site, by reverting one.
- A pinned spec holds the greenfield add-column behavior where it is still intended.
- Postgres, Cockroach, MySQL, SQL Server and Firebird specs are written and are certified only by container
  lanes; no claim is promoted on them from the Docker-free lane.
- Cutover is proven SQLite to SQLite in the Docker-free lane, asserting against the raw seed values.

## Coalescence

- **Closest pattern:** the DATA-0110 explicit map, which already binds flat tables.
- **Disposition:** `absorb`. Columns is one more producer of the existing mapping descriptor. `[ReadOnly]` is
  deleted. `[Column]` resolution collapses onto the one resolver that already exists.
- **Owners:** `Koan.Data.Abstractions` owns the declarations. `Koan.Data.Relational` owns binding, codecs and
  refusal. `Koan.Data.Core` owns the read-only chokepoint and the investigation verb. Web, OpenAPI and MCP
  each contribute their projection of read-only. Adapters report catalog facts and column families.
- **Why not per adapter:** the same mapping decision in six places is the duplication the relational
  collapse (DATA-0120) removed.
- **Why not a second repository path:** two paths would have to agree on every query feature forever.
