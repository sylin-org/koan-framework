---
id: DATA-0183
slug: storage-overlays-columns-layout-read-only-and-schema-investigation
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: current
date: 2026-11-29
last_updated: 2026-11-29
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: accepted decision record; no implementation exists and nothing in this record has been executed; members and anchors verified by reading the tree at 0aae5ab73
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

> **Status: accepted on 2026-11-29.** The Principal Evaluator's rulings are recorded under
> [Principal rulings](#principal-rulings-2026-11-29) and folded into the Decision below. Nothing is implemented. The
> decision ships as two sequential commits, [T3a and T3b](#execution). The mechanics (signatures, branch points,
> failure texts, tests and work packages) are in the [T3 implementation contract](../initiatives/koan-v2-1/t3-design/README.md).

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
3. **`[Column]` is half-honored.** `ProjectionResolver.ColumnNameOf` resolves `[Column]`, then property
   `[StorageName]`, then the CLR name, and Classification and Vector use it. The relational mapping compiler
   does not, and `RelationalSchemaOrchestrator.CompileProjections` names a projected column by the CLR member
   name (`binding.LogicalPath.Leaf`).
4. **A `[ReadOnly]` attribute exists and nothing reads it.**
5. **The plan is synchronous and cached.** `Plan()` cannot read a catalog, and it is called at 32 sites,
   including the Npgsql `Ddl()` helper, analytics composition, and the instruction dispatcher.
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

[Storage(Name = "LEGACY_CUSTOMERS", Layout = StorageLayout.Columns, ReadOnly = true)]
public class Customer : Entity<int>
{
    [Column("CUST_NM")]
    public string Name { get; set; } = "";

    [Column("ACTIVE"), Stored(True = "Y", False = "N")]          // T3b
    public bool Enabled { get; set; }

    [Column("CREATED_TXT"), Stored(Format = "yyyyMMdd")]         // T3b
    public DateTime Created { get; set; }

    [Column("STATUS_CD")]
    public Status Status { get; set; }
}

public enum Status { [StoredValue("A")] Active, [StoredValue("S")] Suspended }   // T3b
```

The names in this record are final (ruling Q6).

## Decision

### 1. Storage is described in overlays, resolved once per host shape

Each layer refines the one before it. The result is compiled once into the existing mapping descriptor; no
operation consults attributes or the catalog again.

| Order | Overlay | What it decides | Commit |
|---|---|---|---|
| 1 | Convention | Property to column by name: exact, then case-insensitive, then snake/Pascal fold, then `[RenamedFrom]` | T3a |
| 2 | `[Column]` / property `[StorageName]` | The physical name | T3a |
| 3 | Automatic codec | The value form, chosen from the CLR type and the catalog's column family | T3a |
| 4 | `[Stored]` / `[StoredValue]` | A declared value encoding that replaces the automatic choice | T3b |
| 5 | Per-property custom codec | An encoding the built-in set does not cover | T3b |
| 6 | Entity row converter | Whole-row translation for the properties it claims | T3b |
| 7 | Per-source configuration | `Koan:Data:Sources:{s}:Layout` and `Koan:Data:Sources:{s}:ReadOnly` | T3a |

### 2. `[Storage]` carries layout and read-only

`[Storage]` gains `Layout` (an enum `StorageLayout { Document = 0, Columns = 1 }`) and `ReadOnly` beside its
existing `Name` and `Namespace`. It is valid on any Entity for any adapter.

- **`Layout` is a physical hint.** `StorageLayout.Document` is today's table and is unchanged on the wire
  (one exception, decision 4). `StorageLayout.Columns` binds one property to one native column of a table Koan
  does not shape. An adapter that has no Columns layout logs a notice and records a fact the first time the
  entity's route is bound, and operates normally.
- **`ReadOnly` is a guarantee.** It is enforced on every adapter and is never reduced to a log line.
- **`Layout` and `ReadOnly` are not inherited.** `StorageAttribute` is declared `Inherited = true` and keeps
  that, because `Name` and `Namespace` are read inherited today. `Layout` and `ReadOnly` are read with
  `GetCustomAttribute<StorageAttribute>(inherit: false)`, so a derived Entity never silently binds its base
  type's foreign table or becomes read-only through it (implementation rule 1).

### 3. There is no automatic layout election

A layout is `Columns` only when the Entity or the source says so. A convention entity that meets an existing
table without a document column is refused with a correction naming the attribute property and the
configuration key. This replaces the silent column addition described in Context item 2.

*Why:* a layout elected from the live catalog changes when someone adds, renames or drops a column.

### 4. `[Column]` names the physical column the property has, and nothing more

- **Columns layout:** every persisted property has a column, and `[Column]` or property `[StorageName]` names
  it. A declared name is a promise: an absent declared column is refused, never guessed.
- **Document layout:** `[Column]` names only the projected scalar column that a store with persisted computed
  columns (MySQL, SQL Server) builds and indexes from the document. `CompileProjections` resolves that name
  through `ProjectionResolver.ColumnNameOf`. The value itself stays in the document under its CLR member name.
  This is not hybrid native storage. A store that builds no projection (SQLite, PostgreSQL, Cockroach, DuckDb,
  Firebird) has no column for the property, so `[Column]` has no effect there.
- **Existing databases:** a projected column an earlier Koan built under the CLR name is left in place (Koan
  never drops a column), and the declared-name projection is added under the same consent that adds any
  projection. Strict matching refuses instead. `ColumnNameOf` itself is unchanged, because it is the AES-GCM
  associated-data source for `[Classified]`.

### 5. The Entity declares the encoding, not the SQL type

Koan reads the column's type from the catalog. What the catalog cannot say is what the values mean.

- **Automatic codecs (T3a):** one codec per binding, chosen from the CLR type and the adapter-reported column
  family. Koan's own DATA-0100/0136 scalar form is skipped for a column it did not write.
- **Declared encodings (T3b):** boolean value pairs; date and time text formats; epoch seconds and
  milliseconds; enums by name, by number, or by a declared `[StoredValue]` code; a null sentinel; trimming of
  padded fixed-width text; a declared time zone; and a per-property custom codec.
- **Each encoding names the column families it accepts.** A mismatch is refused when the plan is bound, by
  property and column. No SQL type string is declared or compared.
- **Queries use the encoding.** An equality comparand is encoded and pushed down. A range filter or a sort
  pushes down only when the encoding preserves order; otherwise the filter is refused by name and the sort is
  declined to the in-memory sorter with an honest receipt.
- **Naive timestamps are not guessed (ruling Q3).** Binding a `DateTimeOffset` to a column with no offset is
  refused unless the zone is declared with `[Stored(Zone = "...")]` (T3b). In T3a such a binding is refused.
- **A value the encoding does not recognize fails the read (T3b)**, naming the row key and the column in the
  message and carrying the value, truncated, in a typed property of the exception. A declaration may opt into a
  named `Fallback`. No exception message carries the value, so facts, Problems, MCP results and logs never do.

### 6. An entity row converter (T3b)

An Entity may attach a converter, `[RowConverter<TConverter>]`, that translates between the Entity and the raw
row for the properties it claims: split and merged columns, packed fields, anything positional.

- **Contract (ruling Q5).** The converter derives from `EntityRowConverter<TEntity>`. It reads an
  `IReadOnlyDictionary<string, object?>` holding exactly the columns it declared to read, and writes an
  `IDictionary<string, object?>` holding the columns it declared to write.
- **Static declaration.** `ReadColumns`, `WriteColumns` and `ClaimedProperties` are `static abstract` members
  the converter type implements. They are read once, when the plan is bound, and never from configuration, so
  Koan can build the column list and protect unmapped columns.
- **Seam.** The converter runs through one row-level transform seam, after the declarative overlays, at
  `RelationalEntityPlan.Hydrate`, `RelationalCommandPlanner.Write` and `RelationalEntityPlan.TryBuildProjection`.
- **Refusals.** A property it claims cannot be filtered or sorted in the store. Such a query is refused by
  name. It is never answered by loading the table.
- **Scope.** The contract is a dictionary of names to values, so it is not relational-specific. In this
  release only the Columns layout honors it; elsewhere it is inert and reported.

### 7. Read-only storage

- **Precedence (ruling Q2).** `DataSourceAccess.ReadOnly` (`Koan:Data:Sources:{s}:Access`) is a ceiling that
  nothing loosens. Below it, `[Storage(ReadOnly = true)]` is the default, and `Koan:Data:Sources:{s}:ReadOnly`
  wins in either direction on a `DataSourceAccess.ReadWrite` source. A setting that loosens the attribute is
  recorded as an election fact. This is what lets a read-only legacy Entity be cut over to a writable target
  without editing it.
- **One policy.** `EffectiveStoragePolicy` in `Koan.Data.Core` is the single resolution of layout and
  read-only for an Entity on a source, and it is resolved against the Entity's active route. The data
  pipeline, HTTP, OpenAPI, `client.mjs`, the `Koan-Access` header and MCP all read it; none decides again.
  Resolving it constructs no repository, so describing an Entity outward never activates its route. A variant
  of an Entity family is stored with its root and takes the root's policy; it may not declare its own.
- **Enforcement.** Every write is refused at the top of the data pipeline, before Koan mutates the in-memory
  Entity and before any provider I/O, with a correction naming the attribute property and the configuration
  key. Deletes check every transitive `[Parent]` child they would cascade to or null before the parent delete
  starts. A TTL purge of a read-only Entity does nothing (implementation rule 3).
- **Engine read-only mode.** `Access=ReadOnly` keeps the read-only sessions an adapter already opens for it.
  The `ReadOnly` overlay key is enforced by Koan, not by the engine.
- **Outward projection.** HTTP keeps the write endpoints bound and answers `405 Method Not Allowed` with
  `Allow: GET, HEAD`; the OpenAPI document, `client.mjs`, the `Koan-Access` header and MCP omit the writes.
- **The unused `[ReadOnly]` attribute is deleted (ruling Q7).** `[Storage(ReadOnly = true)]` replaces it.

### 8. Koan does not shape a table it does not own

A Columns-layout table is never created, altered, indexed, rebuilt or truncated by Koan. A write the table
would reject is refused before SQL: an unmapped `NOT NULL` column without a default blocks inserts, by name; an
Entity with no writable column refuses Save. A property with no column is reported, never dropped silently.
Save updates in place for store-generated keys, and a SQLite `INTEGER PRIMARY KEY` is store-generated (the
rowid alias) with or without `AUTOINCREMENT`.

### 9. Schema investigation reads the catalog only

`TEntity.Schema.Investigate(ct)` returns a typed report built from catalog metadata: the store paradigm, the
physical name, the key, each property-to-column binding with the overlay that decided it, unmapped columns with
a suggested property, and type findings. It reads no row (ruling Q4), and it runs no readiness, so it never
creates a table or a database file, even on a provisioning source. It travels as a data instruction behind a
capability token. It is projected as a Development-only Studio route and as an opt-in, grant-gated operations
tool for MCP.

### 10. Cutover

A Columns-layout root is a valid cutover source (this amends DATA-0111's mapping clause). Unmapped columns and
extra containers block the cutover unless acknowledged. A Columns-layout target is refused. The copy is a
migration operation through the raw repository, governed by the target's `Access` ceiling and not by the
Entity's `ReadOnly` overlay.

### 11. Framework entities are shielded from source overlays

Entities a Koan package owns as infrastructure (the outbox, the jobs ledger, identity, tenancy, audit, AI
sessions and the rest) carry `[FrameworkEntity]`. A source-level `Layout` or `ReadOnly` setting does not apply
to them, and the shielding is recorded as a fact. Startup fails when the transactional outbox or the durable
jobs ledger is active and the source it writes to is `Access=ReadOnly`.

## Principal rulings (2026-11-29)

| # | Question | Ruling |
|---|---|---|
| Q1 | `[Column]` in the Document layout | It names the projected and indexed scalar column only, through `ProjectionResolver.ColumnNameOf` in `RelationalSchemaOrchestrator.CompileProjections`. It is not hybrid native storage. |
| Q2 | A per-source override that loosens read-only | `Koan:Data:Sources:{s}:ReadOnly = false` may loosen `[Storage(ReadOnly = true)]` on a `DataSourceAccess.ReadWrite` source, recorded as an election fact. It never overrides `DataSourceAccess.ReadOnly`. HTTP, OpenAPI, `client.mjs`, `Koan-Access` and MCP read one shared `EffectiveStoragePolicy` resolved against the active route. |
| Q3 | Naive date and time columns | Binding `DateTimeOffset` to a column with no offset is refused unless the zone is declared with `[Stored(Zone = "...")]`. |
| Q4 | Row sampling in `Investigate` | Out. Investigation is catalog-only, with zero row I/O. |
| Q5 | The row converter's contract | `EntityRowConverter<TEntity>` reads `IReadOnlyDictionary<string, object?>`, writes `IDictionary<string, object?>`, declares static bind-time `ReadColumns`, `WriteColumns` and `ClaimedProperties`, and is wired through a row-level transform seam at `RelationalEntityPlan.Hydrate`, `RelationalCommandPlanner.Write` and `TryBuildProjection`. |
| Q6 | Naming | `StorageLayout` (`Document = 0`, `Columns = 1`) on `[Storage]`. `[Stored]` and `[StoredValue]` are kept. |
| Q7 | Deleting `[ReadOnly]` | `Koan.Data.Abstractions.Annotations.ReadOnlyAttribute` is deleted outright. |
| Q8 | Scope of the first commit | Two sequential atomic commits, T3a and T3b (below). |

## Execution

The decision ships as two sequential atomic commits. T3b starts only after T3a is committed.

**T3a** delivers:
- `[Storage(Layout, ReadOnly)]`, `StorageLayout`, `[FrameworkEntity]`, and the deletion of `ReadOnlyAttribute`;
- the two-phase `BoundPlan` and the report-grade `DescribeCatalog` on all six relational implementations
  (Firebird through its non-creating open);
- convention, `[Column]` and `[RenamedFrom]` name binding with automatic codecs chosen from CLR type and column
  family;
- the F11 foreign-table refusal and the MySQL projection-over-value guard;
- the read-only chokepoint and its outward projection (HTTP 405, OpenAPI, `client.mjs`, `Koan-Access`, MCP);
- `TEntity.Schema.Investigate`, the Columns-source cutover, and the recipe
  `docs/recipes/adopt-and-migrate-legacy-databases.md`.

**T3b** delivers:
- `[Stored]` and `[StoredValue]` encodings and custom property codecs;
- decode errors naming row key, column and value, with an opt-in fallback;
- `EntityRowConverter<TEntity>` and its row-level transform seam.

## Implementation rules

These are binding on the implementation. Each is restated, with its file and member, in the contract.

1. **Layout and read-only are not inherited.** Read them with `GetCustomAttribute<StorageAttribute>(inherit: false)`
   in `EffectiveStoragePolicy.Resolve`, because `StorageAttribute` is `Inherited = true`. This governs an
   Entity root; a family variant shares its root's table and takes the root's policy, and declaring `Layout` or
   `ReadOnly` on a variant fails at startup.
2. **Framework entities are shielded.** Every Entity type a Koan package declares under `src/` as
   infrastructure carries `[FrameworkEntity]` and ignores a source-level `Layout` or `ReadOnly`. Startup fails
   when the outbox or the durable jobs ledger is active and its source is `Access=ReadOnly`.
3. **Read-only is enforced at the top of `EntityInterceptorPipeline`,** before `WritePlanFor(model).ApplyAll(model)`,
   so a refused write cannot assign an Id or apply `[Trim]` or `[Timestamp]`. It covers
   `ITtlPurgeableRepository.PurgeExpiredAsync` and every transitive `[Parent<T>(OnDelete = Cascade | SetNull)]`
   child, checked before the parent delete starts and after the source's `Access` ceiling and the parent's own
   read-only check, so the most direct refusal wins.
4. **HTTP write endpoints stay bound to a 405 filter** (`Allow: GET, HEAD`), so `/bulk`, `/all` and `/{id}/{verb}`
   answer 405, not 404, while OpenAPI, `client.mjs`, `Koan-Access` and MCP omit them.
5. **SQLite `INTEGER PRIMARY KEY` without `AUTOINCREMENT` is rowid-generated,** and the pipeline's
   provider-generated-identity flag (`_isProviderGeneratedId`) and `IdentityWriteStamp` follow the Columns
   `KeyGenerated` decision.
6. **A Guid key stored as text pages deterministically.** The primary-key binding orders and seeks in the
   store's text order, so `Page`, `FirstPage`, `QueryStream` and `AllStream` work on EF Core SQLite Guid-keyed
   tables. A non-key Guid stored as text stays equality-only.
7. **A `[Classified]` string has no store-side comparison** (traits none, not equality): its ciphertext is not
   deterministic.
8. **An update with nothing to set is refused before SQL** (`write.Values.Count == 0` in `UpdateInPlace`), so
   is an insert with nothing to write (a store-generated key and no writable column), and
   `UpsertMany` applies the default-key insert guard (W1) to every model before it writes any.
9. **Enum values convert through `Enum.GetUnderlyingType`** before `Enum.IsDefined` or `Enum.ToObject`, and the
   `Expression.Lambda(...).Compile()` behind `RelationalEntityPlan._generatedSetter` is replaced by a setter
   that uses neither expression compilation nor reflection emit, for NativeAOT.

## Owner decisions (2026-11-29)

These were decided by the project owner in review. The Principal rulings refine three of them, as noted.

1. Layout is an explicit opt-in; there is no `Auto`.
2. Layout and read-only live on `[Storage]`, valid for any adapter. A relational layout on a document
   adapter logs and does not block.
3. `[Column]` takes precedence on a relational store even when the Columns layout is not declared. *Refined by
   Q1:* in the Document layout it names the projected column only.
4. The Entity can declare each column's physical name and its value encoding, with the `[Stored]` and
   `[StoredValue]` shapes, complemented by a converter attached to the Entity that translates to and from raw
   collections.
5. The unused `[ReadOnly]` attribute is deleted outright, not marked obsolete.
6. Read-only precedence: attribute as default, per-source configuration wins. *Bounded by Q2:* never above
   `Access=ReadOnly`.
7. The row converter is in the first commit. *Superseded by Q8:* the converter ships in T3b.
8. Read-only projects outward to HTTP, OpenAPI and MCP (and, per Q2, `client.mjs` and `Koan-Access`).
9. An unrecognized stored value fails the read naming row, column and value, with an opt-in fallback.

## Deferred, with reasons

| Deferred | Reason |
|---|---|
| Koan creating a Columns-layout table; document-to-columns cutover | Koan cannot know a foreign table's encodings unless it is told, and cutover targets must be empty |
| Hybrid native columns inside a Koan document table | Ruled out by Q1 |
| Row sampling in investigation | Ruled out by Q4; it reads data and would need its own gate |
| Converter columns declared from configuration | Ruled out by Q5; columns are a static fact of the converter type |
| `[Stored]` and the row converter on document adapters | No foreign document encodings are measured yet; they are inert there and reported |
| Managed fields (tenant, soft delete) on a Columns table | They need columns for values that are not properties; refused by name until designed |
| Rowversion and `xmin` concurrency | Needs a read-back after the write |
| Composite keys by convention | The explicit map covers them |
| Partitions, polymorphism, TTL, lexical search, analytics composition, required indexes on Columns | Each depends on a table shape Koan must not impose; refused by name |
| SQL Server legacy `datetime` typing; a MySQL `sql_mode` fence | Container-lane facts not yet measured |
| SQL Server, MySQL, Cockroach and Firebird as cutover sources; non-string cutover keys | The existing DATA-0111 envelope |
| A Studio tab | Belongs to Track T4; the route ships here |
| Source generator and analyzer support for the new attributes | Reflection at plan compile is the current house pattern for these attributes |

## Guarantee and correction

- The Document layout is unchanged on the wire, with one declared exception: a `[Column]` scalar on MySQL and
  SQL Server gets its projected column under the declared name (decision 4). A convention entity meeting a
  foreign table is now refused (F11) instead of silently altered.
- A table Koan does not own is never shaped by Koan.
- A write Koan can know will be rejected or will lose data is refused before SQL, by name.
- A stored value outside its declared encoding fails the read by name unless a fallback was declared (T3b).
- A read-only Entity cannot be written through any Koan surface, its HTTP, OpenAPI, `client.mjs`, `Koan-Access`
  and MCP projections say so, and nothing loosens `Access=ReadOnly`.
- A source-level overlay never changes how a framework entity is stored.
- A query the store cannot answer correctly under a declared encoding is refused or visibly answered in
  memory; it is never answered wrongly.

## Evidence plan

Nothing here has run. The intended proof, from the contract's test plan:

- **T3a:** the filter-convergence oracle runs unchanged under the Columns layout on SQLite and DuckDb over
  tables created by raw SQL, with raw type read-back; a first-verb spec proves every plan call site by
  reverting one; F11 and the projection guard are proven Docker-free in the orchestrator; read-only is proven
  at the pipeline (no in-memory mutation), at HTTP (405 on `/bulk`, `/all`, `/{id}/{verb}`), in OpenAPI,
  `client.mjs`, `Koan-Access` and MCP; cutover is proven SQLite to SQLite against raw seed literals.
- **T3b:** each declared encoding round-trips raw seed literals and refuses what it cannot order; a decode
  failure names row key, column and value; the converter's columns are read, written and protected.
- Postgres, Cockroach, MySQL, SQL Server and Firebird specs are written and are certified only by container
  lanes; no claim is promoted on them from the Docker-free lane.

## Coalescence

- **Closest pattern:** the DATA-0110 explicit map, which already binds flat tables.
- **Disposition:** `absorb`. Columns is one more producer of the existing mapping descriptor. `[ReadOnly]` is
  deleted. `[Column]` resolution collapses onto the one resolver that already exists. Layout and read-only
  collapse onto one `EffectiveStoragePolicy`.
- **Owners:** `Koan.Data.Abstractions` owns the declarations. `Koan.Data.Core` owns `EffectiveStoragePolicy`,
  source-key parsing, the read-only chokepoint, framework-entity shielding and the investigation verb.
  `Koan.Data.Relational` owns binding, codecs, the row-transform seam and refusal. Adapters report catalog
  facts and column families. `Koan.Web`, `Koan.Web.OpenApi` and `Koan.Mcp` each project the one policy.
- **Why not per adapter:** the same mapping decision in six places is the duplication the relational
  collapse (DATA-0120) removed.
- **Why not a second repository path:** two paths would have to agree on every query feature forever.
- **Why not a read-only check per surface:** five surfaces deciding read-only separately would drift; they
  read one policy and the pipeline enforces it.
