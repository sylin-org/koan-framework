---
type: GUIDE
domain: framework
title: "T3 implementation contract 04 - corrective failures and facts"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a and T3b under accepted DATA-0183; not implemented; anchors verified at 0aae5ab73
---

# 04 - Corrective failures and facts

## 1. Code classes (`src/Koan.Data.Abstractions/Diagnostics/`)

Every code, reason and caveat is a `public const string`; nothing below is a literal at its use site. The constant name is
PascalCase of the code tail (`TableAbsent = "koan.data.columns.table-absent"`). The same code is used as
`RelationalSchemaFinding.Code`, as `SchemaInvestigationFinding.Code`, and as the `"<code>: "` prefix of an operation refusal.

**`StoragePolicyCodes`** [T3a]:

| Constant | Value |
|---|---|
| `LayoutFact` | `koan.data.storage.layout` |
| `ReadOnlyFact` | `koan.data.storage.read-only` |
| `ReadOnlyRefused` | `koan.data.storage.read-only-refused` |
| `OutboxReadOnly` | `koan.data.storage.outbox-read-only` |
| `JobsReadOnly` | `koan.data.storage.jobs-read-only` |
| `VariantDeclaration` | `koan.data.storage.variant-declaration` |
| `ConverterFact` [T3b] | `koan.data.storage.converter` |
| reasons | `LayoutDefault = "layout-default-document"`, `LayoutEntityColumns = "layout-columns-entity"`, `LayoutSourceColumns = "layout-columns-source"`, `LayoutSourceDocument = "layout-document-source"`, `LayoutShielded = "layout-framework-shielded"`, `LayoutExplicitMap = "layout-explicit-map"`, `LayoutNotApplicable = "layout-columns-not-applicable"`, `ReadOnlyAccess = "read-only-source-access"`, `ReadOnlyEntity = "read-only-entity"`, `ReadOnlySource = "read-only-source-setting"`, `WritableSource = "writable-source-setting"`, `WritableDefault = "writable-default"`, `ReadOnlyShielded = "read-only-framework-shielded"`, `ConverterNotApplicable = "converter-not-applicable"` [T3b] |

**`SchemaInvestigationCodes`** [T3a unless marked]:
- `koan.data.columns.*`: `table-absent`, `managed-fields-unsupported`, `polymorphism-unsupported`, `ttl-unsupported`,
  `lexical-unsupported`, `required-index-unsupported`, `no-primary-key`, `composite-key`, `key-unresolved`, `key-not-primary`,
  `key-type-mismatch`, `generated-key-type`, `declared-column-absent`, `unresolved-property`, `ambiguous-column`,
  `duplicate-column`, `type-incompatible`, `classified-requires-text`, `enum-storage-unknown`, `guid-binary-unsupported`,
  `text-scalar-unsupported`, `temporal-integer-ambiguous`, `timespan-unit-ambiguous`, `json-collection-element-unsupported`,
  `naive-timestamp-zone-required`, `nullable-mismatch`, `column-unmapped`, `column-default-unknown`, `column-store-computed`,
  `column-missing`, `renamed-from`, `no-writable-column`, `json-member-koan-encoding`, `filter-unsupported`,
  `collection-filter-unsupported`, `aggregate-unsupported`, `partition-unsupported`, `analytics-unsupported`, `default-key`,
  `generated-key-absent`, `unmapped-required-column`, `generated-key-explicit`, `fast-remove-refused`.
- [T3b] `koan.data.columns.*`: `stored-declaration-invalid`, `stored-encoding-family`, `stored-fallback-invalid`,
  `stored-zone-unknown`, `stored-not-applicable`, `stored-value-unrecognized`, `codec-type-invalid`, `converter-type-invalid`,
  `converter-property-unknown`, `converter-column-absent`, `converter-column-claimed`, `converter-column-computed`,
  `converter-claimed-query`, `converter-write-incomplete`, `converter-write-undeclared`, `converter-not-applicable`.
- `koan.data.schema.*`: `foreign-table`, `projection-over-value`, `layout-detected-columns`, `unowned-columns`,
  `investigation-unsupported`, `catalog-unreachable`, `entity-unknown`, `validation`, `dry-run`, `columns` (the fact code).
- Nested `public static class Caveats`: `classified-foreign-readers`, `decimal-on-real`, `text-scalar-driver-form`,
  `guid-text-form`, `guid-key-store-order`, `date-drops-time`, [T3b] `zone-ambiguous-hour`. (There is no `offset-unknown`
  caveat: a `DateTimeOffset` on an Unknown column is refused `naive-timestamp-zone-required`, ruling Q3.)
- Nested `public static class Reasons`: `columns-binding-compiled`, `columns-binding-degraded`, `columns-binding-refused`.
- Report layout words (top level): `LayoutColumns = "columns"`, `LayoutDocument = "document"`, `LayoutDeclaredMap = "declared-map"`,
  written by `RelationalRepositoryBase.Schema.cs` and read by Cutover ([06](06-cutover.md) section 2.4).

## 2. Message conventions

Placeholders: `{E}` entity short name, `{EF}` full name, `{S}` source, `{T}` table in catalog spelling (`schema.` prefix when
not the store default), `{P}` property, `{C}` column, `{N}` `NativeType ?? Family`. Every message names entity, source and
subject and ends with one concrete correction. **No exception message carries a connection string, a server name, a
credential or a row value**, and neither does any inner exception's message (inner messages reach `ToString()`, which every
logger that records the exception writes). This is what makes the next sentence enforceable without any Web or MCP change:
`EntityEndpointService` copies an `InvalidOperationException`'s `Message` into a 400 Problem (`EntityEndpointService.cs:476-478`),
and `EndpointToolExecutor` logs the exception and returns its `Message` as `execution_error` (`EndpointToolExecutor.cs:177-185`,
`:966-971`). **Owner decision 9** (the read failure names row, column and value) is met by `StoredValueException` (section 8)
naming the row key and the column in its message and carrying the value, truncated to
`StoredValueException.MaximumValueLength` (64) with control characters escaped, **only** in its `StoredValue` property, for
an application `catch` or a debugger. `ToString()` is not overridden. Facts, Problems, MCP results and logs therefore never
carry the value; the row key and column can appear in them.

Exception types: bind refusals are `SchemaMismatchException(entityFullName, CatalogTable(probe), SchemaPolicy.Matching,
findings, ddlAllowed: false)` with each finding `Kind = Drift`, `Corrective = true`, `Code` set; operation refusals are
`NotSupportedException`; read-only refusals are `StorageReadOnlyException`; T3a value failures are the existing
`MappingValueException` wrap; T3b value failures are `StoredValueException`.

## 3. Boot and startup [T3a]

| # | Raised by | Condition | Text |
|---|---|---|---|
| F0a | `DataSourceRegistry.ReadOptionalPolicyValue` | `Koan:Data:Sources:{S}:Layout` not `Document`/`Columns` | "Configuration '{path}:Layout' has unsupported value '{raw}'. Use one of: Document, Columns." (the existing `ReadPolicyValue` form, `DataSourceRegistry.cs:405-407`) |
| F0b | `DataSourceRegistry.ReadOptionalBoolean` | `Koan:Data:Sources:{S}:ReadOnly` not a boolean | "Configuration '{path}:ReadOnly' has unsupported value '{raw}'. Use one of: true, false." |
| F0c | `KoanDataCoreModule.Start` | outbox active and its source `Access=ReadOnly` (03a section 1.3) | "koan.data.storage.outbox-read-only: the transactional outbox is active (Koan:Data:Outbox:Mode={mode}) and writes KoanOutboxEntry to source '{S}', which is Access=ReadOnly. Set Koan:Data:Outbox:Mode=Disabled, or give source '{S}' Access=ReadWrite." |
| F0d | `KoanJobsModule.Start` | durable ledger active and its source `Access=ReadOnly` | "koan.data.storage.jobs-read-only: Koan Jobs keeps its durable ledger (JobRecord) on source '{S}', which is Access=ReadOnly. Give source '{S}' Access=ReadWrite; Jobs needs a writable store for its ledger." |

| F0e | `EntityStoragePolicies.RefuseVariantDeclaration` (`StoragePolicyCodes.VariantDeclaration`), from `KoanDataCoreModule.Start` and `EntityStoragePolicies.For` (03a sections 1.2-1.3) | an Entity-family variant declares its own `[Storage(Layout = Columns)]` or `[Storage(ReadOnly = true)]` | "koan.data.storage.variant-declaration: {EF} is a variant of Entity family {Root} and is stored with it, so it takes {Root}'s layout and read-only policy. Move Layout/ReadOnly to [Storage] on {Root}, or make {EF} its own Entity root." |

F0c, F0d and F0e are `InvalidOperationException`s thrown from `Start`, so the host does not finish booting.

## 4. Read-only refusals [T3a]

| # | Where | Text |
|---|---|---|
| RO1 | pipeline `DemandWritable` (03b P1), `StorageReadOnlyException` | "koan.data.storage.read-only-refused: {E} is read-only on source '{S}' ({reason}), so '{operation}' was refused before any write. {correction}" |
| RO2 | pipeline `DemandWritableCascade` (03b P2), `StorageReadOnlyException` | "koan.data.storage.read-only-refused: deleting {E} would {cascade to / set null on} {Child} records, and {Child} is read-only on source '{S}' ({reason}); nothing was deleted. {correction}" |
| RO3 | HTTP `ReadOnlyStorageFilter`, `Problem(405, detail, StoragePolicyCodes.ReadOnlyRefused)` plus `Allow: GET, HEAD` | "{E} is read-only on this route; {METHOD} is not allowed. Read it with GET." |
| RO4 | MCP `EndpointToolExecutor`, `McpErrorCodes.ReadOnly` | "{E} is read-only on its route; '{tool}' is not available." |

`{reason}` and `{correction}` by reason code:

| Reason | `{reason}` | `{correction}` |
|---|---|---|
| `read-only-entity` | "[Storage(ReadOnly = true)] on {E}" | "Set Koan:Data:Sources:{S}:ReadOnly=false to write it on this source, or remove ReadOnly from [Storage]." |
| `read-only-source-setting` | "Koan:Data:Sources:{S}:ReadOnly=true" | "Remove the setting, or set it to false, to write {E} on this source." |
| `read-only-source-access` (projections only; the pipeline refuses it earlier through `DataSourcePolicyException`) | "Koan:Data:Sources:{S}:Access=ReadOnly" | "Give the source Access=ReadWrite with appropriately privileged credentials." |

## 5. Bind refusals (`SchemaMismatchException`, raised by `BoundPlan` before any data SQL)

Every `[StorageLayout(...)]` of the earlier contract now reads `[Storage(Layout = StorageLayout.Columns)]`.

| # | Code | Rule | Detail |
|---|---|---|---|
| B1 | `table-absent` | R1 | "{E} binds native columns (Columns layout) but table {T} does not exist on source '{S}'. Koan never creates a table for the Columns layout. Create the table, correct [Storage(Name = ...)], or route the entity to a Document source." |
| B2 | `managed-fields-unsupported` | R2 | "{E} carries framework-managed fields [{names}] but the Columns layout binds native columns only, and {T} has no column Koan may own for them. Route {E} to a Document source, or remove the trait." |
| B3 | `polymorphism-unsupported` | R2 | "{E} is part of a polymorphic Entity family; the variant discriminator lives in Koan's document and {T} has none. Use a Document source for the family." |
| B4 | `ttl-unsupported` | R2 | "{E} declares expiry ([Ttl]/[ExpiresAfter]); Koan never deletes rows from a table it does not own. Remove the expiry or use a Document source." |
| B5 | `lexical-unsupported` | R2 | "{E} declares [Searchable]; lexical indexes require DDL on {T}, which the Columns layout never issues. Remove [Searchable] or use a Document source." |
| B6 | `required-index-unsupported` | R2 | "{E} declares required index '{name}'; Koan does not build indexes on a table it does not own. Build it in the database and drop Required." |
| B7 | `no-primary-key` | R4 | "Table {T} has no primary key; Get, Save and Remove need a unique identity. Add a primary key, or declare an explicit map." |
| B8 | `composite-key` | R4 | "Table {T} has a composite primary key [{cols}]; the Columns layout binds one key column. Declare an explicit map with CompositeKey(...)." |
| B9 | `key-unresolved` | R5a | "{E}.{key} declares column '{declared}', which {T} does not have. Correct [Column(...)] on {key}; the primary key is [{pk}]." |
| B10 | `key-not-primary` | R5 | "{E}.{key} resolves to column {C}, but the primary key of {T} is [{pk}]. Declare [Column(\"{pk}\")] on {key}." |
| B11 | `key-type-mismatch` | R5 | "{E}.{key} is {clr} but key column {C} is {N}. Use Entity<{suggested}> or a matching key column." |
| B12 | `generated-key-type` | R6 | "Key column {C} is store-generated, so {E}.{key} must be an integer type (it is {clr}). Use Entity<long> or Entity<int>." |
| B13 | `declared-column-absent` | R9a | "{E}.{P} declares column '{declared}', which {T} does not have. Correct [Column(...)], or mark {P} [NotMapped]." |
| B14 | `unresolved-property` | R9d | "{E}.{P} has no column in {T} (tried {P}, case-insensitive, fold '{fold}'{, prior names}). Declare [Column(\"<column>\")]{ - nearest: a, b, c}, or mark {P} [NotMapped]." |
| B15 | `ambiguous-column` | R7 | "{E}.{P} matches more than one column of {T} ({c1}, {c2}). Declare [Column(\"<one of them>\")] on {P}." |
| B16 | `duplicate-column` | R10 | "Column {C} of {T} is claimed by both {E}.{P1} and {E}.{P2}. Give one of them a [Column(...)] or [NotMapped]." |
| B17 | `type-incompatible` | R11 | "{E}.{P} is {clr} but column {C} is {N}; Koan cannot read and write that pair faithfully. Change the property type, or declare an explicit map with a codec." |
| B18 | `classified-requires-text` | R11 | "{E}.{P} is [Classified]; its ciphertext needs a text column, but {C} is {N}." |
| B19 | `enum-storage-unknown` | R11 | "{E}.{P} is an enum and {provider} cannot describe column {C}, so Koan cannot tell whether it stores names or numbers. Declare an explicit map with an enum codec." |
| B20 | `guid-binary-unsupported` | R11 | "{E}.{P} is a Guid stored as {N}; binary Guid byte order is writer-specific. Store it as text or a native uuid, or use an explicit map with a codec." |
| B21 | `text-scalar-unsupported` | R11 | "{E}.{P} is {clr} stored as text in column {C}; this store's driver gives no canonical text form for it. Use a native column type, or an explicit map with a codec." |
| B22 | `temporal-integer-ambiguous` / `timespan-unit-ambiguous` | R11 | "{E}.{P} is {clr} stored as an integer in column {C}; the unit cannot be known. Declare an explicit map with a codec." (T3b appends: "or declare [Stored(Epoch = ...)] on {P}.") |
| B23 | `json-collection-element-unsupported` | 03a section 7 | Info at bind; becomes F2 at query time |
| B24 | `naive-timestamp-zone-required` | R11, ruling Q3 | "{E}.{P} is DateTimeOffset but column {C} is {N}, which stores no offset; Koan does not assume a zone. Map {P} as DateTime, or store the column with a time zone." (T3b appends: "or declare [Stored(Zone = \"<TimeZoneInfo id>\")] on {P}.") |

Strict matching also refuses `nullable-mismatch` ("{E}.{P} is non-nullable {clr} but column {C} accepts NULL; a NULL row would fail to hydrate. Make {P} nullable."), `column-unmapped` and `column-default-unknown`.

**[T3b] bind refusals:**

| # | Code | Rule | Detail |
|---|---|---|---|
| B25 | `stored-declaration-invalid` | 03a section 8 | "{E}.{P}: [Stored({members})] combines encodings that exclude each other, or names one that does not apply to {clr}. Keep one of {members}." |
| B26 | `stored-encoding-family` | 03a section 8 | "{E}.{P}: [Stored({encoding})] does not apply to column {C}, which is {N}. Use an encoding for {family} columns, or a custom Codec." |
| B27 | `stored-fallback-invalid` | 03a section 8 | "{E}.{P}: Fallback '{fallback}' is not one of the declared tokens ({tokens}). Use one of them." |
| B28 | `stored-zone-unknown` | 03a section 8 | "{E}.{P}: zone '{zone}' is not a time zone this host knows. Use an IANA or Windows TimeZoneInfo id." |
| B29 | `codec-type-invalid` | 03a section 8 | "{E}.{P}: codec {type} must implement IDataMappingCodec with LogicalType {clr}, CanEncode and CanDecode, and a public parameterless constructor." |
| B30 | `converter-type-invalid` | 03a section 9 | "{E}: row converter {type} must derive from EntityRowConverter<{E}> and implement IRowConverterColumns." |
| B31 | `converter-property-unknown` | 03a section 9 | "{E}: row converter {type} claims '{name}', which is not a persisted property of {E}." |
| B32 | `converter-column-absent` | 03a section 9 | "{E}: row converter {type} declares column '{name}', which {T} does not have." |
| B33 | `converter-column-claimed` | 03a section 9 | "{E}: column {C} is declared by row converter {type} and also bound to {E}.{P}. Mark {P} [NotMapped] or drop the column from the converter." |
| B34 | `converter-column-computed` | 03a section 9 | "{E}: row converter {type} writes column {C}, which {T} computes or generates. Remove it from WriteColumns." |

## 6. Query-time refusals (`NotSupportedException`, before SQL)

| # | Code | Condition | Message |
|---|---|---|---|
| F1 | `filter-unsupported` | operator not allowed by the binding's traits (03b D12) | "{code}: {E}.{P} is {clr} stored as {N} in {T}; {operator} cannot be honoured in the store (its stored form does not compare like the value). Filter in memory after Query(), or store the column as a native type." |
| F2 | `collection-filter-unsupported` | collection operator on `json-text`, or on enum/temporal elements | "{code}: {E}.{P} is stored as JSON text that {provider} cannot query. Filter in memory after Query()." |
| F3 | `aggregate-unsupported` | Sum/Avg without Ag, Min/Max without Or | "{code}: {kind} over {E}.{P} ({clr} stored as {N}) cannot be computed by the store faithfully. Aggregate in memory." |
| F4 | `partition-unsupported` | ambient partition on a Columns entity | "{code}: {E} binds one existing table ({T}) with the Columns layout and cannot accept an ambient partition." |
| F5 | `analytics-unsupported` | `TryCompose` on Columns | "{code}: analytics composition over '{E}' is not available on the Columns layout in this release. Use Query/Count/Sum/Avg/Min/Max, or route the entity to a Document source." |
| F6 [T3b] | `converter-claimed-query` | filter, sort or aggregate on a converter-claimed property | "{code}: {E}.{P} is produced by row converter {type}, so the store cannot filter, sort or aggregate it. Query a declared column instead; Koan never loads the table to answer this." |

## 7. Write-time refusals (before any row is written)

| # | Code | Condition | Message |
|---|---|---|---|
| W1 | `default-key` | not KeyGenerated, integral key, default value (also every `UpsertMany`/`Batch` model, trap 8) | "{code}: {E}.{key} is {value} and key column {C} of {T} is not store-generated, so Koan would insert an explicit {value}. Assign the key before saving." |
| W2 | `generated-key-absent` | `UpdateInPlace` affected 0 rows under KeyGenerated | "{code}: {E} {id} does not exist in {T}, and key column {C} is store-generated; Koan never inserts an explicit identity. Save a new {E} with a default key to insert one." |
| W3 | `unmapped-required-column` | InsertsRefused and an insert is needed | "{code}: {T} has NOT NULL column(s) [{cols}] with no default and no property on {E}, so Koan cannot insert {E} {id}; it can only update existing rows. Map the column(s) with [Column(...)], or give them a DEFAULT in the database." |
| W4 | `generated-key-explicit` | `Insert` with a non-default key under KeyGenerated | "{code}: key column {C} of {T} is store-generated; insert {E} with a default key and read the generated one back." |
| W5 | `fast-remove-refused` | `RemoveAll(RemoveStrategy.Fast)` on Columns | "{code}: fast removal would bypass triggers and reset identity on {T}, a table Koan does not own. Use RemoveAll() (row-by-row DELETE)." |
| W6 | `no-writable-column` | `write.Values.Count == 0` in `ReplaceCore` (reached by `ReplaceIf` and the `[Version]` CAS), or `!HasWritableColumn` on any Save or insert route, a generated-key insert included (trap 8) | "{code}: {E} has no writable column in {T} (every mapped column is the key, store-computed or read-only), so Save cannot change a row. Declare [Storage(ReadOnly = true)] on {E}, or map a writable column." |
| W7 [T3b] | `converter-write-incomplete` | converter `Write` left a `WriteColumns` entry unset (`MappingValueException`) | "{code}: row converter {type} did not set column(s) [{cols}] it declared in WriteColumns. Set every declared column." |
| W8 [T3b] | `converter-write-undeclared` | converter `Write` set an undeclared column (`MappingValueException`) | "{code}: row converter {type} set column '{name}', which is not in WriteColumns. Declare it, or stop writing it." |

## 8. Value failures

- **T3a** (existing wrap): `MappingValueException(mapping.Id, binding.Id, "The physical value could not be assigned.", inner)`
  with inner `InvalidCastException` "The column value is not a boolean (0/1)." or "The column value is not a defined {enum}
  value." (03a section 7) or the existing null-assignment text. No text carries the value (section 2).
- **T3b** (`StoredValueException`, 03b section N): "koan.data.columns.stored-value-unrecognized: {E} row {rowKey} on source
  '{S}': column {C} holds a value the encoding of {E}.{P} does not recognize (StoredValueException.StoredValue holds it,
  truncated). Correct the row, extend [Stored(...)] on {P}, or declare Fallback." The value is never interpolated into the
  message; `inner` is a `MappingValueException` with the original plan, binding and correction and no inner chain (03b
  section N), because a driver `FormatException` below it can quote the stored text.

## 9. Schema-validation findings (orchestrator, readiness)

| # | Code | Ownership | Kind / Corrective | Detail |
|---|---|---|---|---|
| S1 | `koan.data.schema.foreign-table` (F11) | Framework | Drift / true | "Table {table} already exists without Koan's document column '{root}'. Koan will not add a column to it: existing rows would load as empty entities. If this is a legacy table, declare [Storage(Layout = StorageLayout.Columns)] on {E} or set Koan:Data:Sources:{S}:Layout=Columns, then run {E}.Schema.Investigate(). If an earlier Koan wrote it under another document column name, declare an explicit map with .Object(\"<name>\")." |
| S2 | `koan.data.schema.projection-over-value` | any | Drift / true | "Column {name} holds its own values (it is not computed); Koan will not replace it with a projection. Rename the column or map it explicitly." |
| S3 | `koan.data.columns.column-missing` | Foreign | Absent / true | "Column {name} is missing from a table Koan does not own; Koan will not add it. Restore the column or re-bind." |
| S4 | `IndexNotBuilt:{name}` claim | Foreign | Unverified / false | the existing template "Mapped intent IndexNotBuilt:{name} has no proven native form on this store." |
| S5 | required index | Foreign | refused requirement | "Index '{name}' is required and Koan does not build indexes on a table it does not own (Columns layout, DATA-0183). Build it in the database, or drop Required." |
| S6 | DDL refusal | Foreign | `EnsureDdlAllowed` reason | "The Columns layout binds a table Koan does not own; Koan never creates or alters it (DATA-0183)." |

## 10. Facts

Recorded through `IKoanRuntimeFactRecorder.Record(new KoanFactDescriptor(Code, Kind, State, Subject, Summary, ReasonCode,
Correction, Source, CorrelationId))` (`src/Koan.Core/Diagnostics/KoanFactDescriptor.cs:8-18`), resolved with `GetService`
(absent in unit hosts). `CorrelationId = {EF}`. Projected unchanged at `/.well-known/Koan/facts` and `koan://facts`.
`KoanFactKind.Election/Capability/Rejection` and `KoanFactState.Selected/Defaulted/Observed/Degraded/Rejected` exist
(`src/Koan.Core/Diagnostics/KoanFactKind.cs`, `KoanFactState.cs`).

| Fact | Code | Kind / State | Recorded by | When | Summary example | ReasonCode |
|---|---|---|---|---|---|---|
| Layout election | `koan.data.storage.layout` | Election / Selected | `StorageFacts` (Core, `Source = "Koan.Data.Core"`), from `DataService.CreateRepository` | policy layout reason is `layout-columns-entity`, `layout-columns-source` or `layout-document-source` | "Customer binds columns at source 'Legacy' ([Storage(Layout = Columns)])." | the layout reason |
| Layout shielded | `koan.data.storage.layout` | Election / Defaulted | same | `layout-framework-shielded` | "KoanOutboxEntry is framework infrastructure; Koan:Data:Sources:Default:Layout does not apply to it." | `layout-framework-shielded` |
| Layout not applicable | `koan.data.storage.layout` | Election / Defaulted | same | Columns on an adapter without `DataCaps.Schema.ColumnsLayout` | "Customer declares the Columns layout; the mongo adapter stores it as a document." | `layout-columns-not-applicable` |
| Read-only election | `koan.data.storage.read-only` | Election / Selected | same | reason `read-only-entity`, `read-only-source-setting` or `writable-source-setting` | "Customer is writable at source 'Next': Koan:Data:Sources:Next:ReadOnly=false overrides [Storage(ReadOnly = true)]." | the read-only reason |
| Read-only shielded | `koan.data.storage.read-only` | Election / Defaulted | same | `read-only-framework-shielded` | "JobRecord is framework infrastructure; Koan:Data:Sources:Default:ReadOnly does not apply to it." | `read-only-framework-shielded` |
| Converter inert [T3b] | `koan.data.storage.converter` | Election / Defaulted | same | `[RowConverter<T>]` on an Entity whose layout is not Columns, or whose adapter lacks the token | "Person declares row converter PersonRow; it applies only to the Columns layout." | `converter-not-applicable` |
| Columns binding | `koan.data.schema.columns` | Capability / Observed, or Degraded when `RequiredUnmapped` is non-empty, any Warning exists, or any binding lacks Eq or Rg | `RelationalFacts` (`Source = "Koan.Data.Relational"`) | each successful bind | "customers: 6 bound (3 fold, 1 declared, 1 primary-key, 1 renamed-from); 2 unmapped (legacy_flag nullable - preserved; region NOT NULL, no default - inserts refused)." | `columns-binding-compiled` / `columns-binding-degraded` |
| Columns refusal | `koan.data.schema.columns` | Rejection / Rejected | `RelationalFacts` | every failed bind (a failure is not cached) | first refusal Detail, truncated to 240 characters | `columns-binding-refused` |

Subjects: `storage:{EF}@{S}` for `koan.data.storage.*`, `schema:{EF}@{S}` for `koan.data.schema.columns`. Nothing is
recorded for the default policy (`IsDefault`) or for `read-only-source-access` (the source's decision, not the Entity's), so
the greenfield fact set is unchanged. The Epic's `koan.data.relational.layout.<entity>` is replaced by these codes.
