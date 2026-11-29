---
type: GUIDE
domain: framework
title: "T3 implementation contract 01 - decision summary"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a and T3b under accepted DATA-0183; not implemented; anchors verified at 0aae5ab73
---

# 01 - Decision summary

Authority: [DATA-0183](../../../decisions/DATA-0183-storage-overlays-columns-layout-read-only-and-schema-investigation.md)
(accepted). This file is the contract's one-page view of it. Where they differ, the ADR wins.

## Decision

1. **What.** An Entity binds a pre-existing flat table (no `Json` column) on all relational adapters, implemented
   once in `Koan.Data.Relational`. There are six implementations, because Postgres and Cockroach share
   `NpgsqlRepository`.
2. **Layout and read-only are one policy.** `EffectiveStoragePolicy` (`Koan.Data.Core`) resolves both for
   (Entity type, `DataSourcePlan`). Layout precedence: framework entity shield > `Koan:Data:Sources:{s}:Layout` >
   `[Storage(Layout = ...)]` > `Document`. Read-only precedence: `Access=ReadOnly` ceiling > framework entity
   shield > `Koan:Data:Sources:{s}:ReadOnly` > `[Storage(ReadOnly = true)]` > writable. The relational spine adds
   one rule of its own: an explicit DATA-0110 map is never Columns.
3. **No `Auto`.** A convention entity on an existing table without `Json` is refused (F11).
4. **Columns produces a `MappingDescriptor`.** One property maps to one column. Names resolve against the catalog:
   declared (`[Column]`, property `[StorageName]`), exact, case-insensitive, snake/Pascal fold, then `[RenamedFrom]`.
   The key binds the catalog's single-column primary key.
5. **Two-phase plan.** An async `BoundPlan(ct)` compiles the catalog-bound plan once per repository. `Plan()` stays
   synchronous; Document is unchanged. All 32 call sites migrate.
6. **One codec per binding.** T3a chooses it automatically from (CLR type x column family). T3b lets the Entity
   declare it (`[Stored]`, `[StoredValue]`, a custom codec). Comparisons the stored form cannot honour are refused
   (filters, aggregates) or declined to the in-memory sorter (sorts).
7. **`TableOwnership = Foreign`.** Never create, alter, index, rebuild or truncate the table.
8. **Refused on Columns, by code:** managed fields, partitions, polymorphism, TTL, lexical search, analytics
   composition, required indexes, a naive timestamp bound to `DateTimeOffset` without a declared zone.
9. **Read-only is enforced once, projected everywhere.** The chokepoint is the top of `EntityInterceptorPipeline`.
   HTTP answers 405 on bound write routes; OpenAPI, `client.mjs`, `Koan-Access` and MCP omit writes. All read the
   same `EffectiveStoragePolicy`.
10. **Investigation.** `TEntity.Schema.Investigate(ct)` uses the instruction `data.schema.investigate`, gated by
    `DataCaps.Schema.Investigation`, reads the catalog only and never a row. Studio projects it at Development-only
    `GET {studio}/studio/schema`; MCP as the opt-in, `@ops:schema`-gated tool `koan_schema_investigate`.
11. **Cutover.** A Columns root is a valid source (amends DATA-0111); unmapped columns and extra containers block
    unless acknowledged; a Columns target is blocked.
12. **Execution.** T3a then T3b, two sequential atomic commits ([08](08-work-packages.md)).

## Where the Epic is wrong about the tree (the tree wins)

1. **Flat binding already exists.** The DATA-0110 explicit map is consumed at `RelationalRepositoryBase.cs:64`
   (`DeclaredMapping`) and in `Plan()` (`:306`). It is proven by `*LegacyMappingSpec` on SQLite, Postgres,
   Cockroach, SqlServer and DuckDb; no such spec exists for MySql or Firebird.
2. **Six implementations, not seven.** Postgres and Cockroach both run `Koan.Data.Relational.Npgsql.NpgsqlRepository`.
3. **The verb is misnamed.** `Data<TEntity,TKey>.Schema.InvestigateAsync` does not exist. The owner is
   `EntitySchemaStatics<TEntity>` (`src/Koan.Data.Core/Model/EntitySchemaStatics.cs`), exposed as `TEntity.Schema`
   at `src/Koan.Data.Core/EntityModelExtensions.cs:150`.
4. **`[Timestamp]` is a save stamp, not concurrency.** Concurrency is `[Version]`/`[ConcurrencyToken]`/`[ConcurrencyCheck]`.
5. **`[Column]` is honoured only by `ProjectionResolver.ColumnNameOf`** (Classification, Vector). Its class comment
   claims the orchestrator uses it; the orchestrator does not. `CompileProjections`
   (`RelationalSchemaOrchestrator.cs:366-397`) names the projected column `binding.LogicalPath.Leaf` (`:389`).
6. **`Plan()` is synchronous and cached** (`:306-322`) and called at 32 sites, including `NpgsqlRepository.Ddl()`
   (`:355`), analytics `TryCompose` (`RelationalRepositoryBase.Analytics.cs:30`) and `ExecuteAsync` (`:280`).
7. **The fact name `koan.data.relational.layout.<entity>` breaks the fact convention.** Codes are stable; the entity
   goes in `Subject`.
8. **No "MCP Inspector" exists.** The tool belongs in `Koan.Mcp.Operations`.
9. **`recipes-snapshot.md` does not exist.** `docs/recipes/index.md` is generated.
10. **The Cutover "matrix" is a capability check.** SQL Server cannot be a Cutover source today; roots need `string`
    keys (`DataApplicationManifest.cs:83-87`).
11. **ApiCompat is off** (`KoanHasPublishedBaseline`, MEMORY 2026-08-22). Additive discipline is enforced by review.
12. **Only MySQL's `Describe` returns `RelationalColumnState`s.** Hence the report-grade `DescribeCatalog`.
13. **Two unsafe behaviours exist today:** the silent `ALTER TABLE ADD Json` plus Id-only hydration, and MySQL's
    Relaxed `RebuildProjection` over a value-holding column. Both are fixed in T3a.

## Where the rulings did not match the tree, and what the contract does

| Ruling or rule as written | What the tree has | Contract |
|---|---|---|
| Q1: "`ProjectionResolver.ColumnNameOf` in `CompileProjections`" | `CompileProjections` does not call it; it uses `binding.LogicalPath.Leaf` | `CompileProjections` is changed to call `ColumnNameOf` on the property it already resolves (03b H6) |
| ADR example `Entity<Customer, int>` | The base is `Entity<TKey>` (`Model/Entity.cs:39`) | Examples use `Entity<int>` |
| Q5: "STATIC" members on a base type | C# classes cannot declare `static abstract` members | The statics live on `IRowConverterColumns`, which the converter implements beside `EntityRowConverter<TEntity>`, and are read without reflection through the generic `[RowConverter<TConverter>]` (02 section 3) |
| Trap 8: "`UpdateInPlace` (`RelationalRepositoryBase.cs` ~222)" | `UpdateInPlace` does not exist yet; `:222` is `plan.Commands.Update(model)` in `ConditionalReplaceAsync` | The guard goes in the new `ReplaceCore` extracted from `ConditionalReplaceAsync`, which `UpdateInPlace` calls (03b D1) |
| Trap 5: "align `IdentityWriteStamp`" | `IdentityWriteStamp` stamps only `string` and `Guid` keys (`EntityShape.BuildEnsureIdentity`, `:1241-1271`) | Aligned by construction (a store-generated key is integral, R6) and pinned by a spec; only `_isProviderGeneratedId` needs a seam |
| Trap 2: "the Default source is ReadOnly" | Two read-only notions exist: `Access=ReadOnly` (ceiling) and the new `ReadOnly` overlay key | Shielded framework entities ignore the overlay key, so the startup failure fires on `Access=ReadOnly` of the source the outbox or ledger writes to |
| Trap 4: `Allow: GET, HEAD` on `/bulk`, `/all`, `/{id}/{verb}` | Those templates serve no GET | Applied as ruled; recorded as risk R11 |
| Capability id `data.schema.investigation` (old contract) | Data capability ids carry no `data.` prefix (`query.lexical`, `write.insertOnly`) | `schema.investigation` |
| "Five records and three enums go in this one file" (old contract) | Law: one public top-level type per file | One file per type (02 section 2) |

## Rulings between the three original designs (still in force)

| Question | Ruling | Why |
|---|---|---|
| Auto | Dropped | Silent flips; F11 gives the same safety with no election |
| Where layout lives | `[Storage]` and the source key; the source wins (framework entities excepted) | Annotated adoption plus a cutover target |
| Name matching | Catalog-bound fold tiers | The Epic requires it and `BoundPlan` allows it |
| Encoding owner | The binding's codec only; `EncodeScalar` is skipped for foreign plans | Koan's DATA-0100 form is wrong for a column Koan did not write |
| Side table | No; an internal `Columns` member on `RelationalEntityPlan` | A side owner is hidden state |
| Catalog vocabulary | Reuse `RelationalColumnState` plus `Family` and `HasDefault` | Move the decision; leave the vocabulary |
| Investigation route | Instruction plus capability token, no exception catch | `CachedRepository` already ignores Read-effect instructions |
| `[RenamedFrom]` with both columns present | Canonical wins; the prior column is unmapped | Canonical is authoritative mid-migration |
| Guid stored as text | Equality only, except the primary key, which also orders and seeks in store text order (trap 6) | Paging must work on EF Core SQLite keys |
| DateTimeOffset stored as text | Read/write only; every comparison refused | An instant spans offset renderings |
| DateTimeOffset on a naive timestamp | Refused unless `[Stored(Zone)]` (Q3) | No zone is assumed |
| Koan creating flat tables | No | Provenance-free encoding; Cutover targets must be empty |
| Layout fact on Document | Recorded only when the decision is not the default | Keeps the greenfield fact set unchanged |
