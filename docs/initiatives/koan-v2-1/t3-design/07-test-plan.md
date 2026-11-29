---
type: GUIDE
domain: framework
title: "T3 implementation contract 07 - test plan"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a and T3b under accepted DATA-0183; not implemented; project names verified at 0aae5ab73
---

# 07 - Test plan

## Laws for every spec

1. xUnit v3 and AwesomeAssertions, in the **existing** test project that owns the code. No new test project.
2. Seed foreign tables with raw SQL (`Microsoft.Data.Sqlite` / DuckDB.NET) in the foreign writer's form; read back raw after
   Koan writes (`typeof(col)`, exact text, `sqlite_master`). Assert receipts (`SortHandled`, `PaginationHandled`,
   `PushdownGuard.NothingFallsBack`).
3. **Every spec can fail.** Each row names the production revert that turns it red. The gatekeeper performs each **[R]**
   revert once and records it in PROGRESS.md (MEMORY 2026-08-22).
4. Never assert wall-clock time; use the injected `TimeProvider` or delay seams.
5. **Lanes.** A project is Docker-free (CoreOnly) only when its name matches none of
   `Postgres|SqlServer|MySql|Cockroach|Firebird|Mongo|Redis|Couchbase|CouchDb|DynamoDb|AwsEmulator|RabbitMq|Chroma|Qdrant|Milvus|Weaviate|ElasticSearch|OpenSearch|PgVector|LlamaCpp|CrossProvider`.
   Every Docker-free project below was checked against that list.
6. **Gatekeeper order** (owner suite first): `Koan.Tests.Data.Core`, `Koan.Data.Relational.Tests`,
   `Koan.Data.Connector.Sqlite.Tests`, `Koan.Data.Connector.DuckDb.Tests`, `Koan.Jobs.Adapter.Sqlite.Tests`, `Koan.Data.Cutover.Tests`,
   `Koan.Web.Extensions.Tests`, `Koan.Web.OpenApi.Tests`, `Koan.Mcp.Verbs.Tests`, `Koan.Web.Admin.Tests`,
   `Koan.Mcp.Operations.IntegrationTests`, then `green-ratchet -CoreOnly -FullDocs` (which includes `aot-lint`). T3b adds
   `Koan.Web.AdapterSurface.Sqlite.Tests` after `Koan.Data.Connector.DuckDb.Tests` and reruns `Koan.Mcp.Verbs.Tests`.

## T3a - Docker-free

### `Koan.Tests.Data.Core` (`tests/Suites/Data/Core/Koan.Tests.Data.Core/Specs/Storage/`, `.../Specs/Schema/`)

| Spec | Facts | Revert that reddens it |
|---|---|---|
| `EffectiveStoragePolicySpec.cs` | Pure `Resolve` over constructed `DataSourcePlan`s (public constructor plus `Layout`/`EntityReadOnly` init): every row L1-L4 and R1-R5 of 03a section 1.1; a concrete root deriving from an **abstract** `[Storage(Layout = Columns, ReadOnly = true)]` base resolves Document and writable; `Access=ReadOnly` with `ReadOnly=false` stays read-only; a `[FrameworkEntity]` ignores both source keys. Through `EntityStoragePolicies.For` on an InMemory host: a variant of a `[Storage(ReadOnly = true)]` concrete root is read-only with the root's reason; a variant of a writable root is writable; a variant declaring `[Storage(ReadOnly = true)]` throws F0e from `For` and host start throws F0e | **[R]** read with `inherit: true` (trap 1); **[R]** evaluate R3 before R1 (Q2 ceiling); remove L1/R2; **[R]** resolve `For` for the variant type instead of `RootType`; **[R]** remove the startup variant scan |
| `StoragePolicyActivationSpec.cs` (InMemory, two sources) | an Entity routed by `[DataSource("Other")]` and never used: `EntityStoragePolicies.For(typeof(Unused))` and `Data<Unused, string>.StoragePolicy` return its policy while `IDataDiagnostics.GetEntityConfigsSnapshot()` has no entry for it and `GetAdapterParticipationsSnapshot()` / `GetSourcePlansSnapshot()` are unchanged; after `Unused.Get(id)` the entry appears | **[R]** resolve through `Data<,>.Repo` (repository construction is the activation boundary) |
| `DataSourceStorageKeysSpec.cs` | `Koan:Data:Sources:X:Layout`/`ReadOnly` reach `DataSourcePlan.Layout`/`EntityReadOnly` (case-insensitive) and are absent from `Settings`; `Layout=Flat` and `ReadOnly=maybe` fail with the F0a/F0b texts | **[R]** drop the keys from `IsFrameworkSourceKey` |
| `ReadOnlyChokepointSpec.cs` (InMemory) | For a `[Storage(ReadOnly = true)]` entity with a `[Timestamp]` and a `[Trim]` property and an empty `Id`: `Save`, `Insert`, `UpsertMany`, a batch, `Remove`, `RemoveAll`, `DeleteWhere`, conditional replace, `Patch`, and the clear instruction each throw `StorageReadOnlyException` with reason `read-only-entity`; afterwards `Id` is still empty, the timestamp is unchanged and the untrimmed value is intact; a `Save` inside `EntityContext.Transaction` throws at the call and leaves `Id` empty | **[R]** move `DemandWritable` after `WritePlanFor(...).ApplyAll(...)`; **[R]** remove it from `IDataOperationGate.Demand` |
| `ReadOnlyCascadeSpec.cs` (InMemory) | A writable parent with a read-only child under `[Parent<P>(OnDelete = Cascade)]`: parent `Remove` throws the RO2 text, and parent and child both remain; the same for `SetNull`; a writable child cascades as today; **order:** a parent on an `Access=ReadOnly` source with a read-only child throws `DataSourcePolicyException` (not RO2); a `[Storage(ReadOnly = true)]` parent with a read-only child throws RO1 naming the parent (not RO2) | **[R]** remove `DemandWritableCascade`; **[R]** call `DemandWritableCascade` before `_sourcePlan.Demand` in `DemandDeleteAdmissible` |
| `ReadOnlyTtlPurgeSpec.cs` (InMemory) | A read-only `[Ttl]` entity with expired rows: `PurgeExpiredAsync` returns 0 and the rows remain | remove the `StoragePolicy.ReadOnly` return |
| `StorageFactsSpec.cs` | Facts of 04 section 10 for entity Columns, source ReadOnly=false loosening, shielding and not-applicable; none for a default entity | record unconditionally |
| `FrameworkEntityInventorySpec.cs` | Scans `src/**/*.cs` from the repository root (walk up from `AppContext.BaseDirectory` to `Directory.Build.props`) for concrete Entity declarations and asserts each carries `[FrameworkEntity]`, except the application bases `StorageEntity`, `MediaEntity`, `CanonEntity` | **[R]** remove the attribute from one type |
| `SchemaInvestigationFallbackSpec.cs` | InMemory entity: `Paradigm == Unknown`, one `investigation-unsupported` finding, `ReadOnly` from the policy, no instruction call; `TryResolve` full name, unique short name, ambiguous/unknown | throw or invent a shape |
| `MappingValueConversionReadSpec.cs` | DateTime(`Kind = Utc`) to DTO at offset 0; DateTime(`Unspecified`) and DateTime(`Local`) to DTO throw `InvalidCastException` (ruling Q3); DateTime to DateOnly; TimeSpan to TimeOnly; DTO to DateTime; existing conversions unchanged | place the cases after the `IConvertible` fallback; **[R]** accept `Unspecified` as offset 0 |

### `Koan.Data.Relational.Tests` (`tests/Suites/Data/Relational/Koan.Data.Relational.Tests/Columns/`)

| Spec | Facts | Revert |
|---|---|---|
| `RelationalColumnsResolutionSpec.cs` (fake `RelationalTableShape`) | tiers T1-T3 and ambiguity; fold; declared and no-fallback; `[RenamedFrom]`; key rules R5a-d; B7-B16; `NotPersisted`; Strict promotion; report mode collects, non-report mode throws with `Code`s | misbind or silent drop |
| `RelationalColumnsValueChoiceSpec.cs` (theory over 03a section 7) | every row's shape, codec id, traits or refusal for both rule sets; **trap 7:** `[Classified]` string has no traits; **trap 6:** a Guid key on Text/Uuid is Eq Rg Or, a non-key Guid Eq only; **Q3:** DTO on Timestamp **and on Unknown** refused `naive-timestamp-zone-required`; **trap 9:** an `int` enum decodes a driver `long` 2, a `byte` enum given 300 fails with `InvalidCastException` (not `ArgumentException`), a string `"x"` fails with `InvalidCastException` whose message and `InnerException` chain do not contain `"x"`, `[Flags]` combinations accepted | **[R]** decode without `Enum.GetUnderlyingType`; **[R]** give `[Classified]` Eq; **[R]** pass DTO on Unknown with a caveat |
| `RelationalEntityPlanAotSourceSpec.cs` | **Trap 9 (`_generatedSetter`):** reads `src/Koan.Data.Relational/RelationalEntityPlan.cs` from the repository root (walk up from `AppContext.BaseDirectory` to `Directory.Build.props`, as `FrameworkEntityInventorySpec`) and asserts it contains neither `System.Linq.Expressions` nor `.Compile(`; behaviourally, `AssignGenerated` on a plan with a generated `long` key sets `Id` from a driver `long` | **[R]** reintroduce the `Expression.Lambda(...).Compile()` block |
| `RelationalForeignOwnershipSpec.cs` (`ProbeDdl` counting `Describe`, `DescribeCatalog`, mutations; pattern of `RelationalOwnershipSpec.cs`) | Foreign: no mutations, `DescribeCatalog` only, `Matches` skipped, required index refused, `IndexNotBuilt`; **F11** corrective with no mutation; explicit map still `AddColumn`s; **projection over value** corrective with no `RebuildProjection`; Framework/Unspecified never call `DescribeCatalog` | **[R]** drop the F11 block; **[R]** drop the projection guard |
| `RelationalProjectionColumnNameSpec.cs` | Ruling Q1: with features `SupportsPersistedComputedColumns = SupportsJsonFunctions = true`, a `[Column("cust_nm")]` scalar's projected column is `cust_nm`, `ProjectedFrom` unchanged; without `[Column]` it is the CLR name | **[R]** revert to `binding.LogicalPath.Leaf` |
| `RelationalColumnsCodecPlanSpec.cs` | the Columns plan id differs from the Document plan's; the Document plan has exactly `Key:Id->Id`, `Object:$->Json` plus derived bindings and no `Columns`; a collection non-root Object mints no `Derived` bindings | two derivations on one key |

### `Koan.Data.Connector.Sqlite.Tests` (`.../Specs/Columns/`)

| Spec | Facts | Revert |
|---|---|---|
| `SqliteColumnsFilterConvergenceSpec.cs` | the existing `FilterConvergence.AssertPushesDownAsync` under `Default:Layout=Columns`, `StorageLifecycle=External`, over raw tables; raw `typeof("tier") = 'integer'`; `sqlite_master` byte-identical | **[R]** keep `EncodeScalar` for foreign plans (03b D11) |
| `SqliteColumnsBrownfieldSpec.cs` | the EF-form seed of the earlier contract (decimal, DateTime, DTO and upper-case Guid as TEXT, a trigger): `Get` to literals; pushdown receipts; `Save`/insert raw forms; `RemoveAll()` fires the trigger, `RemoveAll(Fast)` W5; `[Version]` CAS; `[Column]`/`[RenamedFrom]`/fold; refusals F1/F3; facts | each lettered fact is one guarantee |
| `SqliteColumnsGeneratedKeySpec.cs` | **Trap 5:** `INTEGER PRIMARY KEY AUTOINCREMENT` **and** plain `INTEGER PRIMARY KEY` with `Entity<long>`: `Save` with Id 0 inserts and reads the rowid back, `Save` of an existing id updates, an absent id gives W2 with count unchanged, `Insert` with an explicit id W4; a `WITHOUT ROWID` integer key is application-supplied (Id 0 gives W1); an `[Range(1, long.MaxValue)]` Id validates on a generated insert (`_isProviderGeneratedId` alignment); a table holding only `id INTEGER PRIMARY KEY` bound to an Entity with no other persisted property: `Save` with Id 0 and `Insert` both throw W6 before SQL and the raw row count is unchanged | **[R]** require `AUTOINCREMENT` again; **[R]** drop `_storeGeneratedId` from `ValidateModel`; **[R]** restore the generated-key exemption from W6 in `RouteOf`/`GuardForeignInsert` (the store then raises a syntax error) |
| `SqliteColumnsGuidKeyPagingSpec.cs` | **Trap 6:** an EF Core table `"Id" TEXT NOT NULL PRIMARY KEY` holding upper-case Guids with `Entity<Guid>`: `Page`, `FirstPage`, `QueryStream`, `AllStream` and a DATA-0170 keyset page return every row once, in one stable order, with `SortHandled` and `PaginationHandled` true | **[R]** drop Rg/Or from the Guid key traits |
| `SqliteColumnsWriteFenceSpec.cs` | unmapped `region TEXT NOT NULL`: update preserves it, insert W3, `WritesServiceable == false`; **trap 8:** for an entity whose only non-key column is store-computed (`CREATE TABLE t (id TEXT PRIMARY KEY, code TEXT GENERATED ALWAYS AS (upper(id)) VIRTUAL)`), `Save` gives W6 before SQL (through `RouteOf`), and `Data<TEntity, TKey>.ReplaceIf(model, x => x.Id == id)` on an existing row gives W6 before SQL with the row byte-identical (through `ConditionalReplaceAsync`, which bypasses `RouteOf` and reaches only the `ReplaceCore` guard); `UpsertMany` of three models with one default integral key writes **none** (raw count unchanged) | **[R]** remove the `UpsertMany` pre-check; **[R]** remove the `ReplaceCore` guard (the `ReplaceIf` case then raises the store's syntax error instead of W6) |
| `SqliteColumnsRefusalSpec.cs` | B1 (no table, no file), B2-B6, B13-B17, B24, F4, F5; each message names entity, source, subject and the correction keyword | silent acceptance |
| `SqliteColumnsFirstVerbSpec.cs` | every verb of the earlier contract as the first operation on a fresh host completes without the `Koan defect` exception | **[R]** revert one migrated `Plan()` site |
| `SqliteDocumentForeignTableSpec.cs` | a Document entity under Managed+ReadWrite on raw `X(Id TEXT PK, name TEXT)`: `SchemaMismatchException` with `foreign-table`; no `Json` added | **[R]** drop F11 |
| `SqliteSchemaInvestigationSpec.cs` | **On a `Managed` + `ReadWrite` source (the default lifecycle, where `UsesLegacyProvisioningReadiness` is true):** Columns and Document reports as before; **zero row I/O:** the table holds a row whose `tier` is `'X'` (undecodable), and `Investigate` still succeeds; an absent DB file gives `Absent` and creates no file; a Document entity whose table is absent from an existing file gives `Absent` and `sqlite_master` is byte-identical afterwards; a Columns entity whose binding refuses (B14 `unresolved-property`) returns a report with that Refusal finding and does not throw `SchemaMismatchException`; tenant-scoped entity works; readiness memo untouched | **[R]** hydrate rows in `InvestigateCore`; **[R]** restore `ensureReadiness` for the `SchemaInvestigate` instruction (03b P5) |
| `SqliteColumnsReadOnlySpec.cs` | a Columns entity with `[Storage(ReadOnly = true)]`: `Save` refused, raw table byte-identical; with `Koan:Data:Sources:Default:ReadOnly=false` it saves | ignore the source key |
| `SqliteOutboxReadOnlyStartupSpec.cs` | `Default` `Access=ReadOnly`, outbox `Auto`: host start throws F0c; with `Koan:Data:Outbox:Mode=Disabled` it starts | **[R]** remove the startup check |

### Other Docker-free projects

| Project | Spec | Facts | Revert |
|---|---|---|---|
| `Koan.Data.Connector.DuckDb.Tests` | `DuckDbColumnsFilterConvergenceSpec.cs`, `DuckDbColumnsNativeTypesSpec.cs` | oracle over `tier INTEGER`, `tags JSON`; native temporal pushdown; settles the DuckDB.NET `DateTimeOffset` row | **[R]** decline native order |
| `Koan.Jobs.Adapter.Sqlite.Tests` (`tests/Suites/Jobs/Adapter.Sqlite/`; references Sqlite, so the durable ledger is elected; `Koan.Jobs.Tests` references only InMemory and would elect the in-memory ledger) | `JobsReadOnlyStartupSpec.cs` | `Default` `Access=ReadOnly` with the Sqlite durable ledger: start throws F0d; `Access=ReadWrite` starts | **[R]** remove the check |
| `Koan.Data.Cutover.Tests` | `ColumnsSourceCutoverSpec.cs` | [06](06-cutover.md) section 3 | as listed there |
| `Koan.Web.Extensions.Tests` (InMemory referenced) | `ReadOnlyHttpSpec.cs` | for a read-only entity with a state machine: `POST ""`, `PUT`/`PATCH`/`DELETE "{id}"`, `POST`/`DELETE "bulk"`, `DELETE ""`, `DELETE "all"`, `POST "{id}/{verb}"` answer **405** with `Allow: GET, HEAD` and word `koan.data.storage.read-only-refused`; `GET` answers 200; an unauthenticated write answers the gate's 401 first; `Koan-Access` and the access manifest list `read` only; `/_koan/client.mjs` exports no write function for it and keeps them for a writable entity; **families:** a controller over a variant of the read-only root answers 405 on `POST ""` and `client.mjs` exports no write for it; **activation:** fetching `/_koan/client.mjs` adds no `IDataDiagnostics` entity config or participation for an exposed Entity that was never used | **[R]** remove the write actions instead of filtering (404); **[R]** drop the `coarseWrite` term; drop `readOnly` in the client builder; **[R]** resolve the variant's own type; **[R]** resolve through `Data<,>.Repo` |
| `Koan.Web.OpenApi.Tests` (gains an InMemory `ProjectReference`) | `ReadOnlyOpenApiSpec.cs` | the document has no write operation for the read-only entity's paths and keeps them for a writable one | **[R]** drop the `ShouldInclude` term |
| `Koan.Mcp.Verbs.Tests` (Sqlite referenced) | `ReadOnlyMcpToolsSpec.cs` | `tools/list` for an HTTP principal and for the STDIO null principal lists no mutation tool for the read-only entity; `tools/call` of one returns `read_only`; the catalog resource omits them | **[R]** move the `Hides` check after the `_user is null` shortcut |
| `Koan.Web.Admin.Tests` (gains an InMemory `ProjectReference`) | `KoanStudioSchemaSpec.cs` | 404 outside Development and when disabled; 404 unknown/missing entity; 200 with `no-store` and the fallback report; `studio/context` carries `SchemaUrl`; unauthenticated 401/403 | ungate the route |
| `Koan.Mcp.Operations.IntegrationTests` | `SchemaToolsetSpec.cs` | flag off: absent; no grant/anonymous/STDIO: refused; with grant: the report, `entity-unknown`; read-only hint; module report lists `schema` | exempt STDIO |

## T3a - Container lanes (written in T3a; certified only by Docker; claims stay unpromoted)

| Project | Spec | Settles |
|---|---|---|
| `Koan.Data.Connector.Postgres.Tests` | `PostgresColumnsBrownfieldSpec.cs`, `PostgresColumnsFilterConvergenceSpec.cs` | `DescribeCatalog`; quoted case; `timestamptz` UTC codec; `GENERATED ALWAYS`; jsonb into `json` |
| `Koan.Data.Connector.Cockroach.Tests` | `CockroachColumnsBrownfieldSpec.cs` | hidden `rowid`; `unique_rowid()` |
| `Koan.Data.Connector.MySql.Tests` | `MySqlColumnsBrownfieldSpec.cs`, `MySqlLegacyMappingSpec.cs`, `MySqlProjectedColumnNameSpec.cs` | `tinyint(1)`; CI collation; projection over value against a real column; **Q1** projected column takes the `[Column]` name |
| `Koan.Data.Connector.SqlServer.Tests` | `SqlServerColumnsBrownfieldSpec.cs`, `SqlServerProjectedColumnNameSpec.cs` | `IDENTITY` update path; rowversion read-only; legacy `datetime` (risk R5); **Q1** |
| `Koan.Data.Connector.Firebird.Tests` | `FirebirdColumnsBrownfieldSpec.cs`, `FirebirdLegacyMappingSpec.cs` | upper-case catalog; JSON as `json-text`; **`DescribeCatalog` on an absent database file returns null and creates no file** (revert: `OpenOrCreateAsync`) |
| `Koan.Data.Cutover.CrossProvider.Tests` | `ColumnsToDocumentCrossProviderSpec.cs` | 06 section 4 |
| `tests/Fixtures/AotRelational` (scheduled `aot-verify`) | one `[Storage(Layout = StorageLayout.Columns)]` entity over a raw SQLite table in `Program.cs` | reflection-free binding under ILC. `aot-lint` (leg F) rejects only `MetadataToken` and `(dynamic)` (`scripts/aot-lint.ps1:56-62`) and cannot see an `Expression.Compile`; trap 9's setter is held by `RelationalEntityPlanAotSourceSpec` (CoreOnly, above) |

## T3b - Docker-free

| Project | Spec | Facts | Revert |
|---|---|---|---|
| `Koan.Data.Relational.Tests` | `RelationalStoredEncodingSpec.cs` | each row of 03a section 8: codec id, traits, accepted families; B25-B29; the order-preserving format rule (`yyyyMMdd` yes, `dd/MM/yyyy` no); zone traits (UTC orders, a daylight-saving zone does not); `Fallback` validity | **[R]** treat every format as order-preserving |
| `Koan.Data.Relational.Tests` | `RelationalRowConverterBindingSpec.cs` | B30-B34; claimed properties absent from bindings and `Converted` in the report; `RefuseField` gives F6; the plan-guard overload accepts `Converter:*` ids and still rejects an unknown id | **[R]** let the guard overload skip every id |
| `Koan.Data.Connector.Sqlite.Tests` | `SqliteStoredEncodingsSpec.cs` | raw seed `'Y'/'N'`, `'20240301'`, epoch milliseconds, enum codes `'A'/'S'`, a `''` null sentinel, `CHAR(10)` padding, a `Europe/Paris` wall time: each hydrates to its literal and writes back the raw form; `Where(Opened > x)` pushes down; a Y/N equality pushes down; `'y'` decodes to the fallback; `'Q'` without a fallback throws `StoredValueException` whose `Message` contains the row key and the column, whose `StoredValue` is `"Q"`, and whose `ToString()` (message, inner chain and stack) does not contain `'Q'`; no fact carries `'Q'`; a naive `opened_at` with `[Stored(Zone = "Europe/Paris")]` on an untyped (Unknown) column hydrates with the Paris offset | **[R]** drop the 03b N wrap (a bare `MappingValueException`); **[R]** ignore `Fallback`; **[R]** interpolate the value into the message; **[R]** keep the original inner chain |
| `Koan.Data.Connector.Sqlite.Tests` | `SqliteRowConverterSpec.cs` | `first_name`/`last_name` combine into `FullName` on read and split on write (raw read-back); an unmapped column survives `Save`; `Where(p => p.FullName == x)` and `OrderBy(FullName)` throw F6 and no row is read; `Select(p => p.FullName)` projects through the converter | **[R]** fall through `RefuseField` |
| `Koan.Data.Connector.DuckDb.Tests` | `DuckDbStoredEncodingsSpec.cs` | the boolean pair, a format and an epoch on native DuckDb types | as SQLite |
| `Koan.Web.AdapterSurface.Sqlite.Tests` (`tests/Suites/Web/AdapterSurface/`; references Sqlite) | `StoredValueRedactionHttpSpec.cs` | a Columns entity with `[Stored(True = "Y", False = "N")]` over a raw row holding `'Q'`: `GET /api/x` and `GET /api/x/{id}` fail, and neither the response body nor any captured log line contains `'Q'` | **[R]** interpolate the value into `StoredValueException.Message` |
| `Koan.Mcp.Verbs.Tests` (Sqlite referenced) | `StoredValueRedactionMcpSpec.cs` | the same row through the MCP `get` tool: the result is `execution_error` and neither the result nor a captured log line contains `'Q'` | as above |

## T3b - Container lanes

`PostgresStoredEncodingsSpec.cs` and `SqlServerStoredEncodingsSpec.cs` (a `CHAR(1)` boolean pair, a `CHAR(n)` trim, a
naive `timestamp`/`datetime2` with `Zone`), certified only by the Docker lanes.

## What CoreOnly certifies, and what it does not

**Certifies:** the spine; SQLite and DuckDb Columns end to end; F11 and the projection guard (orchestrator); the read-only
policy at the pipeline and its HTTP, OpenAPI, `client.mjs`, `Koan-Access` and MCP projections; framework-entity shielding;
investigation via SQLite (on a Managed+ReadWrite source, without readiness) and the Core fallback; the pure, variant-aware
policy resolution; Studio and MCP gating; SQLite(Columns) to SQLite(Document) cutover; in T3b
the declared encodings, decode errors and the row converter on SQLite and DuckDb.

**Does not certify:** Postgres, Cockroach, MySql, SqlServer and Firebird Columns (including ruling Q1's projected column name,
which only MySQL and SQL Server build); cross-provider cutover; AOT publish-and-run. PROGRESS.md and `product/claims.json`
say this in those words.
