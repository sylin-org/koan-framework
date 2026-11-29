---
type: GUIDE
domain: framework
title: "T3 design contract 04 - corrective failures and facts"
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

# 04 — Corrective failures and facts

## 1. Codes

All codes live in `src/Koan.Data.Abstractions/Diagnostics/SchemaInvestigationCodes.cs`, declared as
`public static class SchemaInvestigationCodes` with `public const string` members. The constant name is
PascalCase of the code tail: for example `TableAbsent = "koan.data.columns.table-absent"`.

The same code is used for:
- a binding refusal, as `RelationalSchemaFinding.Code`;
- an investigation finding, as `SchemaInvestigationFinding.Code`;
- an operation refusal, as the message prefix `"<code>: "`.

## 2. Message conventions

**Placeholders:**
- `{E}` = `typeof(TEntity).Name`, and `{EF}` = its FullName.
- `{S}` = source name.
- `{T}` = the table in catalog spelling, prefixed `schema.` when the schema is non-empty and not the store default.
- `{P}` = property, and `{C}` = column in catalog spelling.
- `{N}` = the column's `NativeType ?? Family`.

**Every message:**
- names the entity, the source and the subject;
- ends with one concrete correction;
- never contains connection strings, server names or row values.

**Exception types:**
- Bind refusals are a `SchemaMismatchException(entityFullName, CatalogTable(probe), SchemaPolicy.Matching, findings, ddlAllowed: false)`. Each `RelationalSchemaFinding` has `Kind = Drift`, `Corrective = true`, `Subject = {P}` or `{C}` or `"Table"`, the Detail below, and `Code` set.
- Operation refusals are a `NotSupportedException`.
- Value failures are the existing `MappingValueException` wrap.

## 3. Boot

**F0 `koan.data.schema.layout-invalid`** (`InvalidOperationException`, `RelationalModule.Report` and the repository ctor):
- Condition: `Koan:Data:Sources:{S}:Layout` is not `Document` or `Columns` (case-insensitive).
- Message:
  > "Configuration 'Koan:Data:Sources:{S}:Layout' has unsupported value '{raw}'. Use one of: Document, Columns (or remove the key to honour each entity's [StorageLayout])."

## 4. Bind refusals (`SchemaMismatchException`, raised by `BoundPlan` before any data SQL)

| # | Code | Condition (03a rule) | Detail text |
|---|---|---|---|
| B1 | `koan.data.columns.table-absent` | R1 | "{E} binds native columns (Columns layout) but table {T} does not exist on source '{S}'. Koan never creates a table for the Columns layout. Create the table, correct [Storage(Name = ...)], or route the entity to a Document source." |
| B2 | `koan.data.columns.managed-fields-unsupported` | R2 | "{E} carries framework-managed fields [{storage names}] but the Columns layout binds native columns only, and {T} has no column Koan may own for them. Route {E} to a Document source, or remove the trait (tenant, soft delete, scope axis)." |
| B3 | `koan.data.columns.polymorphism-unsupported` | R2 | "{E} is part of a polymorphic Entity family; the variant discriminator lives in Koan's document and {T} has none. Use a Document source for the family." |
| B4 | `koan.data.columns.ttl-unsupported` | R2 | "{E} declares expiry ([Ttl]/[ExpiresAfter]); Koan never deletes rows from a table it does not own. Remove the expiry or use a Document source." |
| B5 | `koan.data.columns.lexical-unsupported` | R2 | "{E} declares [Searchable]; lexical indexes require DDL on {T}, which the Columns layout never issues. Remove [Searchable] or use a Document source." |
| B6 | `koan.data.columns.required-index-unsupported` | R2 | "{E} declares required index '{name}'; Koan does not build indexes on a table it does not own. Build it in the database and drop Required." |
| B7 | `koan.data.columns.no-primary-key` | R4 | "Table {T} has no primary key; Get, Save and Remove need a unique identity. Add a primary key, or declare an explicit map." |
| B8 | `koan.data.columns.composite-key` | R4 | "Table {T} has a composite primary key [{cols}]; the Columns layout binds one key column. Declare an explicit map: koan.Data.Source(\"{S}\").Map<{E}>(m => m.CompositeKey(...))." |
| B9 | `koan.data.columns.key-unresolved` | R5a | "{E}.{key} declares column '{declared}', which {T} does not have. Correct [Column(...)] on {key}; the primary key is [{pk}]." |
| B10 | `koan.data.columns.key-not-primary` | R5 | "{E}.{key} resolves to column {C}, but the primary key of {T} is [{pk}]. Declare [Column(\"{pk}\")] on {key}." |
| B11 | `koan.data.columns.key-type-mismatch` | R5 | "{E}.{key} is {clr} but key column {C} is {N}. Use Entity<{suggested}> (custom key type) or a matching key column." |
| B12 | `koan.data.columns.generated-key-type` | R6 | "Key column {C} is store-generated, so {E}.{key} must be an integer type (it is {clr}). Use Entity<long>/Entity<int>." |
| B13 | `koan.data.columns.declared-column-absent` | R9a | "{E}.{P} declares column '{declared}', which {T} does not have. Correct [Column(...)], or mark {P} [NotMapped]." |
| B14 | `koan.data.columns.unresolved-property` | R9d | "{E}.{P} has no column in {T} (tried {P}, case-insensitive, fold '{fold}'{, prior names ...}). Declare [Column(\"<column>\")]{ — nearest: a, b, c}, or mark {P} [NotMapped]." |
| B15 | `koan.data.columns.ambiguous-column` | R7 | "{E}.{P} matches more than one column of {T} ({c1}, {c2}...). Declare [Column(\"<one of them>\")] on {P}." |
| B16 | `koan.data.columns.duplicate-column` | R10 | "Column {C} of {T} is claimed by both {E}.{P1} and {E}.{P2}. Give one of them a [Column(...)] or [NotMapped]." |
| B17 | `koan.data.columns.type-incompatible` | R11 | "{E}.{P} is {clr} but column {C} is {N}; Koan cannot read and write that pair faithfully. Change the property type, or declare an explicit map with a codec." |
| B18 | `koan.data.columns.classified-requires-text` | R11 | "{E}.{P} is [Classified]; its ciphertext needs a text column, but {C} is {N}." |
| B19 | `koan.data.columns.enum-storage-unknown` | R11 | "{E}.{P} is an enum and {source provider} cannot describe column {C}, so Koan cannot tell whether it stores names or numbers. Declare an explicit map with an enum codec." |
| B20 | `koan.data.columns.guid-binary-unsupported` | R11 | "{E}.{P} is a Guid stored as {N}; binary Guid byte order is writer-specific and not supported in this release. Store it as text or a native uuid, or use an explicit map with a codec." |
| B21 | `koan.data.columns.text-scalar-unsupported` | R11 | "{E}.{P} is {clr} stored as text in column {C}; this store's driver gives no canonical text form for it. Use a native column type, or use an explicit map with a codec." |
| B22 | `koan.data.columns.temporal-integer-ambiguous` / `timespan-unit-ambiguous` | R11 | "{E}.{P} is {clr} stored as an integer in column {C}; the unit (seconds, milliseconds, ticks) cannot be known. Declare an explicit map with a codec." |
| B23 | `koan.data.columns.json-collection-element-unsupported` | §03a row | (Info at bind; becomes F2 at query time.) |

**Strict matching** (`SchemaPolicy.Matching == Strict`) also refuses at bind:
- `nullable-mismatch`: "{E}.{P} is non-nullable {clr} but column {C} accepts NULL; a NULL row would fail to hydrate. Make {P} nullable."
- `column-unmapped`: "Column {C} of {T} has no property on {E}; Strict matching refuses unmapped columns. Map it or use Relaxed."
- `column-default-unknown`: "Column {C} of {T} is NOT NULL and {provider} cannot say whether it has a default; Strict matching refuses to guess."

## 5. Query-time refusals (`NotSupportedException`, before SQL)

| # | Code | Condition | Message |
|---|---|---|---|
| F1 | `koan.data.columns.filter-unsupported` | operator not allowed by the binding's traits (03b §D12) | "{code}: {E}.{P} is {clr} stored as {N} in {T}; {operator} cannot be honoured in the store (text order or form differs from the value). Filter in memory after Query(), or store the column as a native type." |
| F2 | `koan.data.columns.collection-filter-unsupported` | collection operator on a `json-text` binding, or on enum/temporal elements | "{code}: {E}.{P} is stored as JSON text that {provider} cannot query{/ with enum or date elements}. Filter in memory after Query()." |
| F3 | `koan.data.columns.aggregate-unsupported` | Sum/Avg without Ag, or Min/Max without Or (03b §G) | "{code}: {kind} over {E}.{P} ({clr} stored as {N}) cannot be computed by the store faithfully. Aggregate in memory." |
| F4 | `koan.data.columns.partition-unsupported` | ambient `EntityContext.Partition` on a Columns entity (`Plan`/`BoundPlan`) | "{code}: {E} binds one existing table ({T}) with the Columns layout and cannot accept an ambient partition." |
| F5 | `koan.data.columns.analytics-unsupported` | `TryCompose` on Columns; returned as `corrective`, then thrown by `AnalyticsExecution` (`:313-314`) | see 03b §C |

## 6. Write-time refusals (`NotSupportedException`, before any row is written)

| # | Code | Condition | Message |
|---|---|---|---|
| W1 | `koan.data.columns.default-key` | not KeyGenerated, integral key, default value | "{code}: {E}.{key} is {value} and key column {C} of {T} is not store-generated, so Koan would insert an explicit {value}. Assign the key before saving." |
| W2 | `koan.data.columns.generated-key-absent` | `UpdateInPlace` affected 0 rows under KeyGenerated | "{code}: {E} {id} does not exist in {T}, and key column {C} is store-generated; Koan never inserts an explicit identity. Save a new {E} with a default key to insert one." |
| W3 | `koan.data.columns.unmapped-required-column` | InsertsRefused and an insert is needed (default-key generated insert, `Insert`, or `UpdateInPlace` affected 0 rows) | "{code}: {T} has NOT NULL column(s) [{cols}] with no default and no property on {E}, so Koan cannot insert {E} {id}; it can only update existing rows. Map the column(s) with [Column(...)], or give them a DEFAULT in the database." |
| W4 | `koan.data.columns.generated-key-explicit` | `Insert` (insert-only API) with a non-default key under KeyGenerated | "{code}: key column {C} of {T} is store-generated; insert {E} with a default key and read the generated one back." |
| W5 | `koan.data.columns.fast-remove-refused` | `RemoveAll(RemoveStrategy.Fast)` on Columns | "{code}: fast removal ({verb}) would bypass triggers and reset identity on {T}, a table Koan does not own. Use RemoveAll() (row-by-row DELETE)." |

## 7. Value failures (existing type, existing wrap)

Hydration failures throw `MappingValueException(mapping.Id, binding.Id, "The physical value could not be assigned.", inner)`.

| Cause | Inner exception |
|---|---|
| A NULL in a non-nullable property | the existing `InvalidCastException` "Null cannot be assigned to ..." |
| `bool-integer` given a value that is not 0 or 1 | `InvalidCastException`: "Column value {v} is not a boolean (0/1)." |
| `enum-integer` given an undefined value (non-`[Flags]`) | `InvalidCastException`: "Column value {v} is not a defined {enum} value." |

## 8. Schema-validation findings (orchestrator, readiness)

| # | Code | Ownership | Kind / Corrective | Detail |
|---|---|---|---|---|
| S1 | `koan.data.schema.foreign-table` (**F11**) | Framework | Drift / true | "Table {table} already exists without Koan's document column '{root}'. Koan will not add a column to it: existing rows would load as empty entities. If this is a legacy table, declare [StorageLayout(RelationalLayout.Columns)] on {E} or set Koan:Data:Sources:{S}:Layout=Columns, then run {E}.Schema.Investigate(). If an earlier Koan wrote it under another document column name, declare an explicit map with .Object(\"<name>\")." |
| S2 | `koan.data.schema.projection-over-value` | any | Drift / true | 03b §H4 text |
| S3 | `koan.data.columns.column-missing` | Foreign | Absent / true | 03b §H2 text |
| S4 | `IndexNotBuilt:{name}` claim | Foreign | Unverified / false | "Mapped intent IndexNotBuilt:{name} has no proven native form on this store." (existing template) |

`SchemaMismatchException` for S1 is raised by the existing `EnsureCreatedAsync :229-238` drift throw (Managed+ReadWrite) or by `Validate` (other routes), both before any DDL.

## 9. Facts

All are recorded through `Services.GetService<IKoanRuntimeFactRecorder>()?.Record(new KoanFactDescriptor(...))`, from
`src/Koan.Data.Relational/Infrastructure/RelationalFacts.cs` (internal static), with:
- `Source = "Koan.Data.Relational"`;
- `CorrelationId = {EF}`.

They are projected unchanged at `/.well-known/Koan/facts` and `koan://facts`.

**Subject format** (one format for all three facts): `schema:{EF}@{S}`.

| Fact | Code | Kind | State | When | Summary example | ReasonCode | Correction |
|---|---|---|---|---|---|---|---|
| Layout election | `koan.data.schema.layout` | `Election` | `Selected` | (a) first successful Columns bind; (b) first `Plan()` cache fill of a Document entity whose decision `IsDefault == false` (source or attribute said Document). **Never** for default Document or explicit maps, so the greenfield fact set is unchanged. | "Customer binds columns on 'customers' at source 'Legacy'." / "Customer binds document at source 'Next' (source setting overrides [StorageLayout(Columns)])." | `layout-columns-entity` \| `layout-columns-source` \| `layout-document-source` \| `layout-document-entity` | null |
| Layout refusal | `koan.data.schema.layout` | `Rejection` | `Rejected` | every failed bind (a failure is not cached) | first refusal Detail, truncated to 240 chars | `columns-binding-refused` | first refusal's correction sentence |
| Columns binding | `koan.data.schema.columns` | `Capability` | `Observed`, or `Degraded` when any of: `RequiredUnmapped` non-empty, any Warning finding, any binding without Eq or Rg | after each successful bind | "customers: 6 bound (3 fold, 1 declared, 1 primary-key, 1 renamed-from); 2 unmapped (legacy_flag nullable — preserved; region NOT NULL, no default — inserts refused); comparisons refused on CreatedUtc (DateTimeOffset as TEXT)." | `columns-binding-compiled` \| `columns-binding-degraded` | Degraded only: the first W3 or Warning correction |

**Reason codes and Kind/State values** are the only new vocabulary. `KoanFactKind.Election/Rejection/Capability`
and `KoanFactState.Selected/Rejected/Observed/Degraded` already exist (`src/Koan.Core/Diagnostics/`).

**The Epic's `koan.data.relational.layout.<entity> = columns|document` is replaced by** `koan.data.schema.layout` with the
entity in Subject and the layout in Summary (§01 note 7).
