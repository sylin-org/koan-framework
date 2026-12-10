# Sylin.Koan.Data.Relational technical notes

## Ownership

`RelationalModule` is the one functional owner of relational mapping consumption, schema orchestration, and layer-owned transactions (`RelationalTransactionManager`). Concrete
providers reference this package and receive those services through normal Koan composition; they do not register
bridges or mutate shared relational options. Providers implement `IRelationalDialect`, `IRelationalDdl`, `IRelationalConnector`, and optional capability interfaces (`IRelationalHoldLock`, `IRelationalSavepoints`, `IRelationalSetParameter`, `IRelationalJsonPaths`, `IRelationalFullText`, `IRelationalFastCount`, `IRelationalFastClear`, `IRelationalDatabaseCreation`, `IRelationalMutationOutcome`); `RelationalProbe` and `RelationalReadOnlySession` own health probing and isolated read-only sessions once for every provider.

Every repository passes the already-resolved table plus an immutable `RelationalSchemaPolicy` to the orchestrator.
That policy carries projection mode, DDL policy, matching strictness, production guard, and provider schema. This makes
schema decisions local to the selected provider/source route and prevents one connector from changing another.

Provider implementations supply `IRelationalDialect` and `IRelationalDdl` from the module-free Abstractions package (consumed directly by `RelationalDdlSession`). Application code should not consume these contracts.

## Mapping and commands

- `RelationalCommandPlanner` accepts one compiled `MappingPlan`. It emits symbolic physical reads, encoded values,
  identity predicates, conditions, filters, ordering, query intent, and the source mapping receipt; it emits no SQL.
- Insert/update/delete/get/patch/conditional/query and materialization all use `MappingBindingPlan`. Adapters lower the
  returned `PhysicalPath`; they never parse CLR expressions or rebuild naming/codec decisions.
- `SqlFilterTranslator(IRelationalMappingDialect, MappingPlan)` resolves the filter through the map and applies the
  binding codec before comparable scalar encoding. The caller-resolver constructor remains only for adapters awaiting
  their own conformance card.
- `RelationalFilterSupport.Default` declares `NestedPaths = true` (DATA-0187). A nested path the map binds reads
  through that binding. A path with dictionary-key segments (`ResolvedField.DynamicSegments`) that the map does not
  bind reads the key through the canonical root `Object` binding: `IRelationalMappingDialect.Read` over the root's
  physical path plus the logical segments, wrapped in `DocumentOperand`, with the comparand encoded by
  `DocumentComparand`. `RelationalStore` clears `NestedPaths` when it describes a `StorageLayout.Columns`
  Entity, so nested and dictionary paths there stay residual. Dictionary keys are caller text and reach the dialects'
  inlined JSON-path literals. `RelationalJsonPath` and `SqlLiteral` own that escaping: `RelationalJsonPath.Text` escapes
  a segment for the path grammar, `SqlLiteral.Quote` (and `SqlLiteral.Unicode` for SQL Server `N'...'`) is the sole
  helper for non-parameter SQL string literals across every dialect and DDL statement, and `RelationalJsonPath.Literal`
  does both. A dialect passes only what differs (`backslashEscapes` for MySQL, `storedSpelling` for SQL Server;
  PostgreSQL builds its text-array path and calls `SqlLiteral.Quote`). A dialect never concatenates a literal into
  `'...'` itself. `RelationalInspector` in `SourceIntegration` owns container paging with continuation, descriptor
  traits, and bounded sampling through `RelationalNeutralReader`; each adapter supplies only its connection opener,
  catalog listing query, and address resolution.
  `SqlFilterTranslator` refuses a key holding a control character (DATA-0187).
- `RelationalPlanCache<TPlan>` holds a repository's compiled plans, one per physical container, as an LRU: a full cache
  drops the least recently used plan and never refuses a container (DATA-0162). Every relational adapter keys its plans
  through it.
- `In` and `Nin` lower through `ILinqSqlDialect.MemberOf` first: a dialect that binds the whole set as one value (a
  PostgreSQL array through `SqlArrayParameter`, a JSON array read by SQLite's `json_each` or SQL Server's
  `OPENJSON`), each member encoded as the store binds it alone, carries a set of any size. Otherwise each member is its
  own parameter, in IN lists of at most `MaximumInListMembers`. The parameter bound belongs to the statement
  (`MaximumParameters`, the store's measured limit, less the parameters the statement binds itself, which its caller
  passes to `Translate(filter, reservedParameters)`): while a statement is over it, the largest remaining per-member
  list moves to one value and the filter is lowered again. Every list-valued operator is such a list: `In`/`Nin`
  through `MemberOf`, and `HasAny`/`HasAll`/`HasNone` through `CollectionMemberOf`, which binds wherever the dialect
  carries the set. A dialect that `PrefersSetParameters` keeps `In`/`Nin` as lists until the statement is over. A
  statement still over with nothing more that can move is refused with a `NotSupportedException` naming the lists that
  could not, or saying the rest are plain comparisons, never sent to a store that would
  reject it. `Has` and the list operators compare a JSON array element alike: the comparand in the canonical store
  form, then the dialect's `JsonArrayComparand`, against the element as `JsonArrayContains(column, parameter,
  elementType)` reads it. A `Not` over a field's `In` lowers as its `Nin`, and the reverse (DATA-0162).
- A parameter value implementing `ISqlParameterValue` configures its own provider parameter (`SqlArrayParameter`, SQL
  Server's JSON sets); `SqlParameters` binds it as one value instead of expanding a sequence.
- `AdoCommands.QueryRows(…, maxRows, cancelAtBound)` reads at most `maxRows` rows. With `cancelAtBound`, which
  the adapters pass only for a declared Read (`BoundedReads.MayCancel`), it cancels the command at the bound before the
  reader closes, so a driver that drains on close does not read the rest; otherwise the reader drains to the end and
  every statement the command holds completes (DATA-0162).
- A store whose sets bind one parameter per member declares the most a statement binds as
  `FilterSupport.MaximumSetMembers`; its own `GetMany` and `DeleteMany` name ids in slices of that size, deleting the
  slices inside one transaction (DATA-0162).
- The Family owns no provider connection, SDK type, SQL dialect, native error code, or resource lifetime.

## Schema behavior

- `NoDdl`: inspect only; missing schema is reported and creation is rejected.
- `Validate`: inspect only; callers can use the report as a readiness or corrective signal.
- `AutoCreate`: create a missing table and add missing projected columns when the environment guard allows it.
- `Relaxed`: a mismatch reports `Degraded`.
- `Strict`: a mismatch reports `Unhealthy`; repositories surface their corrective schema error.
- Definition validation compares physical type, scalar/structured shape, identity, and generation. A
  same-named incompatible value is unhealthy; name existence alone is at most degraded/unverified.
- Nullability has one rule, owned by `RelationalSchemaOrchestrator` for every store: a key column must be
  `NOT NULL`. A non-key column's nullability is never drift, so a legacy table may declare any mapped column
  `NOT NULL`; the store refuses a null write itself. Column comparison runs at one depth via `IRelationalDialect.FamilyOf`
  (plus any key collation requirement in `StoreType`) inside `RelationalSchemaOrchestrator`.
- `External`: validation is allowed, but create/add/index/TTL mutation is rejected before the DDL executor.

Creation is additive. Koan does not rename/drop columns, infer destructive migrations, or promise full migration
management. Production DDL remains denied unless the selected provider explicitly allows it.

Index plans carry the same binding and encoding identities as filter/write plans. Nested expression indexes,
rewrite-free behavior, `MaxDepth`, and lexical capabilities are governed by `IRelationalDialect` and optional capability
interfaces (`IRelationalJsonPaths`, `IRelationalFullText`); unsupported TTL metadata is never lowered as an ordinary index.

Every relational store issues index and lexical names through `StorageNameGenerator.IssueIndexName` and
`StorageNameGenerator.IssueLexicalIndexName` under `INamingProvider.Names` (DATA-0146, DATA-0160): a derived name
carries `IX_` (or `UX_` when unique) and is fitted to the store's grammar (`MaxBytes`); a declared
`[Index(Name = ...)]` is used as written on the entity's own table and qualified by a hash of the table name on a
partition table (`EffectiveSchemaPolicy.Partitioned`). Drift is tracked uniformly through `RelationalStampStore`
(`__koan_store` `idx:` / `lex:` slots) rather than store-specific SQL text parsing: drifted or missing indexes report
drift and repair via `IRelationalDdl.DropIndex` + `CreateIndex` when `IsDdlAllowed` is open.

Under row-scoped segmentation, on a store whose `IRelationalJsonPaths.IndexesManagedFields` is true, the
orchestrator leads every unique, non-primary index with the managed fields (`__koan_tenant`) read inside the document
root, under a name of its own fitted to the store's grammar, and keeps the global
predecessor in `RelationalIndexDefinition.Unscoped`; `RelationalPlanGuard` accepts exactly that shape. After creating a
scoped index it checks `RelationalTableShape.Indexes` in memory for the predecessor and logs a warning with its drop
statement when the store holds it; it never drops it.
Any other store keeps the global unique index and reports `TenantScope:<index>` as unproved (DATA-0150).

## Columns layout (DATA-0183)

### Two-phase plan

`Plan()` stays synchronous and cached for the Document layout and explicit maps. A repository whose layout is Columns
binds once, asynchronously: `BoundPlan(ct)` builds a key-only probe plan, asks the adapter's
`Describe(plan, ct)` for the table, runs `RelationalColumnsMapping.Resolve`, compiles the bound `MappingPlan`,
attaches its `RelationalColumnsBinding` to the `RelationalBoundModel`, and publishes it. Every operation obtains its
plan through `BoundPlan`; on a Columns repository `Plan()` before the bind is a Koan defect and says so. A failed bind is
never cached: the next call reads the catalog again, so a corrected table heals without a restart. An ambient partition
is refused on Columns (`partition-unsupported`), and analytics composition answers `analytics-unsupported` without
binding. The bound plan's id is computed over physical names and codec ids, so it never collides with the Document plan,
and the Document LRU is never written for Columns.

Each successful bind records `koan.data.schema.columns` (Capability, Observed or Degraded); each refused bind records it
as a Rejection. Subjects are `schema:{Entity}@{source}`.

### Ownership law

The base resolves `RelationalLayoutDecision` from `EffectiveStoragePolicy` (an explicit map is always Document) and sets
`RelationalSchemaPolicy.TableOwnership` on the policy every adapter already passes to the orchestrator:

| Ownership | Route | Orchestrator |
|---|---|---|
| `Unspecified` | explicit DATA-0110 map | today's behaviour |
| `Framework` | Koan's Id + Json convention | F11: an existing table without the document column is a corrective `foreign-table` drift, so `AddColumn` never runs |
| `Foreign` | Columns layout | Single `Describe`, no column comparison, a missing column is `column-missing`, every declared index is `IndexNotBuilt`, a required index is refused, and no create, add, rebuild, index or lexical DDL under any lifecycle or environment |

On every ownership a projected column the store holds as a value-holding column is refused (`projection-over-value`)
rather than rebuilt. A projected column takes the name `[Column]` (or property `[StorageName]`) declares (ruling Q1);
only stores with persisted computed columns build one.

### Codec table

`RelationalColumnsMapping.Choose` picks one codec per binding from (CLR type x `RelationalColumnFamily`); no codec
means the value reaches the driver untouched, because a Columns plan skips `EncodeScalar` (Koan's DATA-0100 form is
wrong for a column Koan did not write). The automatic codecs (`koan.relational.columns.{kind}.v1`) are `bool-integer`,
`enum-integer` (through the enum's underlying type), `guid-text` (only where the driver gives no text form),
`datetime-utc` and `dto-utc` (only where the driver binds UTC alone), `dateonly-datetime`, `timeonly-timespan` and
`json-text`. Each binding also carries the comparisons its stored form keeps: equality, range, order, aggregation and
collection operators. The translator refuses an operator a binding does not keep (`filter-unsupported`,
`collection-filter-unsupported`), the aggregate verb refuses `aggregate-unsupported`, and an unorderable sort term is
handed to the framework sorter. A `[Classified]` string keeps none (its ciphertext is not deterministic); a Guid
primary key keeps order and range in the store's text order, so paging works on EF Core tables. A `DateTimeOffset` on
a column without an offset, or without a declared type, is refused: Koan does not assume a zone. No codec message
carries the stored value.

Writes route by the binding: a store-generated key that is assigned updates in place and never inserts; a table with
unmapped NOT NULL columns without a default updates only; a default integral key on an application-assigned key is
refused; a table with no writable column refuses every save and every conditional replace before any SQL. `UpsertMany`
and batches route every model before the transaction opens. `RemoveAll(Fast)` is refused.

### Declared encodings

`[Stored(...)]` on a property, or `[StoredValue("...")]` on an enum's members, replaces the automatic row for that
binding (`RelationalStoredEncodings` in `Mapping/RelationalStoredCodecs.cs`). The declaration is checked when the plan
binds; an incoherent one is refused before any data SQL (`stored-declaration-invalid`, `stored-encoding-family`,
`stored-fallback-invalid`, `stored-zone-unknown`, `codec-type-invalid`).

| Declaration | CLR type | Column families | Codec | Keeps |
|---|---|---|---|---|
| `True`/`False` | bool | Text, Unknown / Integer (integral tokens) | `stored-bool-text` / `stored-bool-integer` | equality |
| `Format` | DateTime, DateOnly, TimeOnly, DateTimeOffset (with an offset token) | Text, Unknown / Integer (fixed-width digits, DateTime and DateOnly) | `stored-format` / `stored-format-integer` | equality; range, order, Min/Max when the format preserves order |
| `Epoch` | DateTime (UTC), DateTimeOffset | Integer, Decimal | `stored-epoch` | equality, range, order, Min/Max |
| `EnumForm = Name` | enum | Text | the automatic name form | equality, range, order (declared-order rank) |
| `EnumForm = Number` | enum | Integer, Decimal / Text | `enum-integer` / `stored-enum-number-text` | equality, range, order / equality |
| `EnumForm = Code` or any `[StoredValue]` | enum | Text, Integer | `stored-enum-code` | equality |
| `Zone` | DateTimeOffset | Timestamp, Unknown | `stored-zone` | equality; range and order on a typed column of a zone without daylight saving |
| `Null` | any scalar | the base's | `stored-null` wraps the base | the base's, but no comparison with null |
| `Trim` | string, enum name or code | Text | `stored-trim` wraps the base | StartsWith only |
| `Codec = typeof(T)` | `T.LogicalType` | by `T.PhysicalType` | `T.Id` | equality; range and order with `CodecPreservesOrder` |

A format preserves order when, without the separators `-`, `/`, `:`, `.`, `T` and space, it is a whole-token prefix of
`yyyyMMddHHmmssfffffff`. A `Zone` reads the zone's offset at the stored wall time; an ambiguous hour takes the standard
offset and the binding records the caveat `zone-ambiguous-hour`. On an untyped column the zone codec also reads the
offset-free text forms `yyyy-MM-dd HH:mm:ss.FFFFFFF` and `yyyy-MM-ddTHH:mm:ss.FFFFFFF`. A custom codec is created once
per bound plan through its public parameterless constructor. `Fallback` (a bool token, a stored code or a member name)
is what an unrecognized stored value decodes as; nothing is logged per row.

**Decode failure.** Every stored codec, and the automatic `bool-integer` and `enum-integer`, refuses a value it does not
recognize with the internal `StoredValueDecodeException`: its message is the constant "The stored value is not
recognized by the declared encoding.", it keeps the raw value only in a property, and it has no inner exception. No
codec message, inner message or fact carries a stored row value.

**Read failure.** On a Columns plan, `RelationalBoundModel.Hydrate` and the projected hydrate turn the map's
`MappingValueException` into the public `StoredValueException`. Its message names the Entity, source, row key, property
and column, never the value. The value is kept, truncated, only in `StoredValue`. Its inner exception is a fresh
`MappingValueException` with the original plan, binding and correction and no inner chain. A declared `Fallback` never
reaches this path. Document plans keep the `MappingValueException`.

### Row converter

`[RowConverter<T>]` on a Columns Entity (R18, `RelationalColumnsMapping.Resolve`) hands the properties `T` claims to
`T`, an `EntityRowConverter<TEntity>`. The binder reads the attribute with `inherit: false` and copies its three static
lists once (ruling Q5). Each declared column resolves in catalog spelling: exact, then case-insensitive. Each of these
is refused at bind:

- a converter that does not derive from the Entity's `EntityRowConverter` (`converter-type-invalid`);
- a claimed name that is not a persisted property (`converter-property-unknown`);
- a column the table lacks (`converter-column-absent`);
- a column also bound to the key or a property (`converter-column-claimed`);
- a write column the store computes (`converter-column-computed`).

Claimed properties leave name resolution and report `Converted` with rule `converter`. Both column lists count as
claimed, so neither is reported unmapped. A NOT NULL read-only converter column without a default still refuses
inserts. A write column makes the Entity writable.

`RelationalRowTransform<TEntity>` is the seam. `BindColumns` casts the converter where `TEntity` is known and calls
`AttachRowTransform` once, before the SELECT list is built. The read columns join `Roots`. After the map hydrates a row,
the converter's `Read` receives exactly its read columns. `RelationalCommandPlanner` appends the converter's write
values (`Converter:{column}`, scalar, untouched by any codec) to every insert and update. It validates with the internal
`RelationalPlanGuard.Validate(mapping, plan, bindingIds)`, which skips the mapping lookup only for those ids. A
converter that leaves a write column unset or sets an undeclared one fails before any row is written
(`converter-write-incomplete`, `converter-write-undeclared`).

A filter, sort or aggregate over a claimed property is refused before SQL (`converter-claimed-query`) and never reaches
`Mapping.Use`. A projection that names one selects the read columns and lets the converter fill it. On the Document
layout a converter is inert: `StorageFacts` records `koan.data.storage.converter` (reason `converter-not-applicable`),
and the investigation reports Info `converter-not-applicable` and, per `[Stored]` property, Info
`stored-not-applicable`.

### Oracles not run under Columns, and why

The shared document oracles (managed fields, tenant scope, TTL purge, lexical search, analytics composition,
polymorphic families and required indexes) assume a table Koan shapes. Each of them needs either a column Koan owns
or DDL Koan would issue, so a Columns Entity that declares one is refused at bind with its own code instead of being run
against an oracle that cannot hold for it. The Columns filter convergence is proven separately over raw tables seeded
in the foreign writer's form.

### Adapter seam

An adapter overrides `Describe(plan, ct)` (its executor's single-depth catalog read, on the executor's own
connection and non-creating rules), `JsonTextColumnsQueryable` where its JSON functions read text, and calls
`GuardForeignInsert(plan, model)` in an `Insert` override and `SaveUpdatesInPlace`/`UpdateInPlace` in an outcome-
reporting upsert. Until it overrides `Describe`, the base refuses the Columns layout by provider name and its
Document routes are unchanged.

## Query translation

The common translator supports scalar equality/comparison, logical composition, null checks, Boolean members, and the
basic string operations providers can represent safely. Provider dialects own quoting, parameters, LIKE escaping, and
JSON-array operations. Unsupported expressions fail closed; Koan does not silently scan an unbounded source.

Provider-specific SQL, connection lifecycle, discovery, health, and startup reporting remain in each concrete connector.

## Enum storage contract

Default Entity storage preserves enum names as strings, including nullable values, nested values, collections,
and declared EnumMember aliases. Unnamed numeric values fail instead of silently changing the storage format.
Queries use the same spelling. Ordinary enum ordering uses declared ordinal ranks in native expressions while
the stored value stays a string; native ordering of arbitrary Flags combinations rejects correctively.
An explicit external mapping codec remains responsible for its declared physical representation.
Existing numeric rows or columns require a separate, explicit migration; upgrades do not rewrite them automatically.

## Member access metadata

A nested path segment on a type that is not an Entity is unstored when `MemberFacts.Of(member)` says so (SEC-0047), the
same fold the Entity descriptor applies.
