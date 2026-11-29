---
type: GUIDE
domain: framework
title: "T3 design contract 01 - decision summary"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: synthesized design evidence; not implemented; amended by DATA-0183
---

> **Superseded in part.** This file was synthesized on 2026-11-28 before the owner's decisions of 2026-11-29.
> Where it disagrees with [DATA-0183](../../../decisions/DATA-0183-storage-overlays-columns-layout-read-only-and-schema-investigation.md),
> the ADR wins. See the [amendment list](README.md#amendments-the-contract-still-needs).

# 01 — Decision summary (becomes ADR DATA-0183)

Title: DATA-0183 "Relational storage layouts (Document, Columns), brownfield schema investigation, and Columns-source cutover".

## Decision (under 40 lines)

1. **What.** A relational Entity binds a pre-existing flat table (no `Json` column) on all 7 relational adapters, implemented once in `Koan.Data.Relational`. There are 6 implementations, because Postgres and Cockroach share `NpgsqlRepository`.
2. **Layout is static per (source, entity).** Precedence: explicit map > `Koan:Data:Sources:{s}:Layout` (`Document`|`Columns`) > `[StorageLayout(RelationalLayout.Columns)]` > `Document`. The source wins, so an annotated entity can cut over to a Document target.
3. **No `Auto`.** A catalog-elected layout flips silently when a column is renamed or dropped. Instead, a convention entity on an existing table that lacks `Json` is refused correctively ("F11").
4. **Columns produces a `MappingDescriptor`.** One property maps to one column; there is no second read/write path. Names resolve against the catalog: declared, exact, case-insensitive, snake/Pascal fold, then `[RenamedFrom]`. The key binds the catalog's single-column PK.
5. **Two-phase plan.** An async `BoundPlan(ct)` compiles the catalog-bound plan once per repository. `Plan()` stays synchronous and leaves Document byte-identical. All 32 call sites migrate.
6. **Foreign-writer value form.** Foreign plans skip Koan's DATA-0100/0136 `EncodeScalar`. One codec per binding, chosen from (CLR type × adapter-reported column family), is the sole encoding owner. Comparisons that text storage cannot honour are refused (filters, aggregates) or declined to the in-memory sorter (sorts).
7. **`TableOwnership = Foreign`.** Never create, alter, index, rebuild or truncate the table. Read it with the report-grade `DescribeCatalog`. Writes the table would reject are refused before SQL; Save updates in place for store-generated keys and for insert-fenced tables.
8. **Refused on Columns, by code:** managed fields, partitions, polymorphism, TTL, lexical search, analytics composition, required indexes.
9. **Investigation.** `TEntity.Schema.Investigate(ct)` uses the instruction `data.schema.investigate`, gated by `DataCaps.Schema.Investigation`. It returns a typed report, reads the catalog only, and never provisions or reads a row. It is projected at Development-only `GET {studio}/studio/schema` and as the opt-in, `@ops:schema`-gated MCP tool `koan_schema_investigate`.
10. **Cutover.** This ADR amends DATA-0111: a Columns root is a valid source. Unmapped columns and extra containers (`__EFMigrationsHistory`) block unless acknowledged; Columns targets are blocked. CoreOnly proves SQLite→SQLite; Mongo/Postgres targets are Docker-lane only.

**Why.** Brownfield adoption is a mapping problem, so it lives with the owner that already turns mappings into SQL. Static decisions keep "compiled once per host shape", and one codec per binding keeps "one owner".

**Deferred, with reasons:**
- Auto: rejected, because it flips silently.
- Koan-created flat tables and document-to-flat cutover: targets must be empty, and the encoding rule is provenance-free.
- Managed fields on Columns: needs columns for non-property values.
- rowversion/xmin: needs a post-write read-back.
- Composite keys by convention: explicit maps cover them.
- Non-root collection-aggregate sort pushdown: foreign JSON leaf forms are unknown.
- SQL Server legacy `datetime` typing and the MySQL `sql_mode` fence: container-lane facts.
- `[Storage(Namespace)]`: one container rule for both layouts.
- Document/KeyValue paradigm answers: adapter-declared.
- Studio UI tab: T4.
- Server Cutover sources and non-string keys: the DATA-0111 envelope.
- Managed-field refusal for explicit maps: a DATA-0110 change that needs its own pin.
- Generators and analyzers: reflection is the house pattern.

## Where the Epic is wrong about the tree (the tree wins)

1. **Flat binding already exists.** The DATA-0110 explicit map (`koan.Data.Source(x).Map<T>(..)`, consumed at
   `RelationalRepositoryBase.cs:64` and in `Plan()` at `:306-322`) binds flat legacy tables today.
   - It is proven by `*LegacyMappingSpec` on SQLite, Postgres, Cockroach, SqlServer and DuckDb.
   - No such spec exists for MySql or Firebird.
   - T3 adds a convention producer, not a new path.
2. **There are six implementations, not seven.** Postgres and Cockroach both run `Koan.Data.Relational.Npgsql.NpgsqlRepository`.
3. **The Epic's verb is misnamed.** `Data<TEntity,TKey>.Schema.InvestigateAsync` does not exist and would break the no-`Async` law.
   - The owner is `TEntity.Schema`, i.e. `EntitySchemaStatics<TEntity>` (`src/Koan.Data.Core/Model/EntitySchemaStatics.cs`, exposed at `src/Koan.Data.Core/EntityModelExtensions.cs:150`).
   - The verbs are `Customer.Schema.Investigate(ct)` and the flat `Data<T,K>.InvestigateSchema(ct)`.
4. **`[Timestamp]` is not concurrency.** It is `Koan.Data.Abstractions.Annotations.TimestampAttribute`, a save stamp.
   - Concurrency is `[Version]`/`[ConcurrencyToken]`/`[ConcurrencyCheck]` on long, int or string (`EntityShape.BuildVersionToken`).
   - rowversion and ETag tokens do not exist.
5. **`[Column]` is honoured only by `ProjectionResolver.ColumnNameOf`.** That is `[Column]` > property `[StorageName]` > CLR name.
   - The comment there claiming the orchestrator uses it is false; its consumers are Classification and Vector.
   - `EntityShapeRegistry` is a factory map, not a metadata owner.
   - `MappingPlanCompiler.Expand` uses `property.Name`.
6. **`Plan()` is synchronous and cached (`:306-322`) and called at 32 sites.**
   - It cannot read a catalog.
   - `NpgsqlRepository.Ddl()` (`:353-355`) calls `Plan().Dialect`.
   - Analytics `TryCompose` (`RelationalRepositoryBase.Analytics.cs:30`) is synchronous.
   - `ExecuteAsync` calls `Plan()` (`:280`) before its switch.
7. **The fact name `koan.data.relational.layout.<entity>` breaks the fact convention.** Codes are stable and the entity goes in Subject. `Koan.Data.Relational` records no facts today.
8. **No "MCP Inspector" exists.** The tool belongs in `Koan.Mcp.Operations` (grant-gated; STDIO and anonymous callers are refused by `OpsGate`).
9. **`recipes-snapshot.md` does not exist.**
   - `docs/recipes/index.md` is generated by `scripts/build-recipe-index.ps1`.
   - The skills snapshot is produced by `update-agent-skills.ps1` from `docs/capabilities/**` and the capability map.
10. **The Cutover "matrix" is a capability check, not an allow-list.**
    - Source and target need `IDataSourceStatusInspector` plus bounded paging; only Sqlite, Postgres, Mongo and DuckDb inspectors qualify.
    - SQL Server cannot be a Cutover source today.
    - Roots need `string` keys (`DataApplicationManifest.cs:83-87`).
    - The target must be empty and Managed+ReadWrite (`DefaultRouteTransitionService.cs:192-242`).
    - `-CoreOnly` excludes every server engine and `CrossProvider`.
11. **Epic §0.3 says ApiCompat "is enforced". It is off** (`KoanHasPublishedBaseline`, MEMORY 2026-08-22). Additive discipline is enforced by review only.
12. **Stale numbering and paths.**
    - CLAUDE.md's "KOAN001–009" is stale: KOAN016 is the last analyzer id. This design adds no analyzer.
    - DATA-0182 is the last ADR.
    - DATA-0120 cites `samples/fundamentals/AotRelational`; the real path is `tests/Fixtures/AotRelational`.
13. **The Epic says only SQLite/Postgres/MySQL/SQL Server describe columns. In fact only MySQL's `Describe` returns `RelationalColumnState`s.**
    - SQLite, DuckDb, Npgsql, SqlServer and Firebird return `null` states by design (to keep `ColumnMatches` honest).
    - That is why a separate report-grade `DescribeCatalog` is needed.
14. **The Epic does not mention two unsafe behaviours that exist today.**
    - (a) A convention entity on an existing table that has `Id` but no `Json`, under Managed+ReadWrite: `EnsureCreatedAsync :257-268` runs `ALTER TABLE ADD Json`, and then `MappingPlan.HydrateWithReceipt` (`Decode(null) ?? _entityFactory()`) returns Id-only entities.
    - (b) MySQL Relaxed `RebuildProjection` (`:277-281`) can replace a same-named value-holding legacy column.
    - Both are fixed here (§04).

## Where the three designs disagreed, and the ruling (one line each)

| Question | Ruling | Why |
|---|---|---|
| Base | delivery-first's static decision, plus seam-minimal's catalog binding and native encoding, plus correctness-first's write safety | Each base had one fatal defect that another fixed. |
| Auto | Dropped | Silent flips; F11 gives the same safety with no election. |
| Where layout lives | Attribute **and** source key; the source wins | Annotated adoption plus a cutover target. |
| Name matching | Catalog-bound fold tiers (seam-minimal), not Ordinal-only diagnostics (delivery-first) | The Epic requires it and the tree allows it via `BoundPlan`. |
| Encoding owner | Codec only; `EncodeScalar` is skipped for foreign plans; no `EncodeNative` virtual | One owner. Koan's DATA-0100 form is by definition wrong for a column Koan did not write. |
| `ConditionalWeakTable` side table | No; an internal `Columns` member on `RelationalEntityPlan` | A side owner is hidden state. |
| Catalog vocabulary | Reuse `RelationalColumnState` plus two init properties (`Family`, `HasDefault`); no second record family | MEMORY: "move the decision; leave the vocabulary". |
| Investigation route | Instruction plus capability token (not a new facet; no exception catch) | Existing owner; `CachedRepository` already ignores Read-effect instructions. |
| `[RenamedFrom]` with both columns present | Canonical wins; the prior column is reported unmapped (and blocks Cutover unless acknowledged) | Canonical is authoritative mid-migration. |
| Guid stored as text | Equality and key use allowed in the driver form, with a recorded finding; range and order refused | EF Core's default SQLite key would otherwise be unbindable. |
| DateTimeOffset stored as text | Read/write only; every comparison refused | Equality spans offset renderings (EF Core SQLite refuses the same). |
| Koan creating flat tables | No (v1) | Provenance-free encoding; Cutover targets must be empty anyway. |
| Layout fact on Document | Recorded only when the decision is not the default | Keeps the greenfield fact set unchanged. |
| Managed-field refusal for explicit maps | Not in T3 | Out of the sentence; it needs its own pinned change. |
