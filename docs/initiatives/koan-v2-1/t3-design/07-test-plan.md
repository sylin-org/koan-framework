---
type: GUIDE
domain: framework
title: "T3 design contract 07 - test plan"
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

# 07 — Test plan

## Laws for every spec

1. **Seed foreign tables with raw SQL** (`Microsoft.Data.Sqlite` / DuckDB.NET), in the foreign writer's form. A write-then-read through Koan is self-consistent by construction (MEMORY 2026-08-21).
2. **Read back raw after Koan writes.** Use `typeof(col)`, the exact text, and `sqlite_master`.
3. **Assert receipts.** That means `SortHandled`, `PaginationHandled`, `PushdownGuard.NothingFallsBack`, and no `koan.data.query.fallback` fact where pushdown is claimed.
4. **Prove every correctness spec by removing its guarantee once** (MEMORY 2026-08-22). The Verifier does this before committing, for each spec marked **[R]**, and records it in PROGRESS.md.
5. **Ratchet eligibility.** A project is Docker-free (CoreOnly) only if its name does not match `Postgres|SqlServer|MySql|Cockroach|Firebird|Mongo|Redis|Couchbase|CouchDb|DynamoDb|AwsEmulator|RabbitMq|Chroma|Qdrant|Milvus|Weaviate|ElasticSearch|OpenSearch|PgVector|LlamaCpp|CrossProvider`.
6. **Verification order** (MEMORY 2026-08-22, "run the suite that owns the project you edited first"):
   1. `Koan.Tests.Data.Core`
   2. `Koan.Data.Relational.Tests`
   3. `Koan.Data.Connector.Sqlite.Tests`
   4. `Koan.Data.Connector.DuckDb.Tests`
   5. `Koan.Data.Cutover.Tests`
   6. `Koan.Web.Admin.Tests`
   7. `Koan.Mcp.Operations.IntegrationTests`
   8. the full `green-ratchet -CoreOnly -FullDocs`

## 1. Reuse of the existing relational oracle (SQLite, Columns layout, TestKit untouched)

**Spec:** `tests/Suites/Data/Connector.Sqlite/Koan.Data.Connector.Sqlite.Tests/Specs/Columns/SqliteColumnsFilterConvergenceSpec.cs`

**Host setup:**
- Boot `KoanIntegrationHost` with the fixture's `SettingsForBoot()`, overridden with a fresh temp-file connection string for `Default`.
- Set `Koan:Data:Sources:Default:StorageLifecycle=External` and `Koan:Data:Sources:Default:Layout=Columns`. The source-level layout is what lets unannotatable TestKit types run under Columns.

**Tables:**
- Before boot, create **both** tables the oracle touches, with raw SQL.
- Resolve their names exactly as the adapter does: `((INamingProvider)factory).ResolveStorage(typeof(ConvergenceWidget), null, services)` and the same for `HasContainsProbe`. The resolution needs a booted host, so resolve first, then create with raw SQL; Columns binds lazily on the first operation.

```sql
CREATE TABLE "<widget>" ("id" TEXT NOT NULL PRIMARY KEY, "name" TEXT NOT NULL, "level" INTEGER NOT NULL,
                         "score" INTEGER NULL, "tier" INTEGER NOT NULL, "tags" TEXT NULL);
CREATE TABLE "<probe>"  ("id" TEXT NOT NULL PRIMARY KEY, "name" TEXT NOT NULL, "ingredients" TEXT NULL);
```

**Facts asserted:**

| Fact | Assertion | How it fails |
|---|---|---|
| A | `await FilterConvergence.AssertPushesDownAsync(host.Services);` passes. It exercises the lowercase names (case tier), the `tier` INTEGER (`enum-integer` codec, with Rank disabled), and the `tags`/`ingredients` JSON-text Object bindings (`json_each`). | Collection membership over a bare TEXT column (`json_each` correlation), Rank over an int column, null JSON, or any silent fallback (`PushdownGuard`) |
| B | After the oracle seeds: `SELECT typeof("tier") FROM "<widget>" LIMIT 1` equals `'integer'`, and `SELECT "tags" FROM ...` is JSON array text. | Disabling the foreign-plan bypass of `EncodeScalar` (03b §D11) writes `'Gold'` text, so this goes red **[R]** |
| C (variant) | The same oracle with `"tier" TEXT`. | The Rank CASE path over Koan enum names |
| D | `sqlite_master` is byte-identical before and after the whole oracle. | Any DDL |

**Not run unchanged under Columns:**
- `SortPushdownConvergence`: `-Sightings.LastChangedAt` falls to the floor by design, because the non-root collection order is deferred.
- `TemporalConvergence` on SQLite: DateTimeOffset-as-TEXT comparisons are refused by design.
- `EntityConformanceSpecs`: every fact runs inside a partition, which F4 refuses.

This is stated in the TECHNICAL.md of `Koan.Data.Relational` and recorded in PROGRESS.

## 2. Docker-free specs (CoreOnly)

### 2.1 `Koan.Data.Relational.Tests` (no database)

These live under `tests/Suites/Data/Relational/Koan.Data.Relational.Tests/Columns/`.

| Spec file | Facts | How each can fail |
|---|---|---|
| `RelationalColumnsResolutionSpec.cs` (fake `RelationalTableShape`) | T1/T2/T3 tier order; T2 ambiguity (`Email` and `email`); fold (`DisplayName`→`display_name`, `HTTPCode`→`httpcode`/`http_code`); declared exact/case and the no-fallback refusal; `[RenamedFrom]` used only when canonical is absent; canonical beats prior with the prior reported unmapped; key rules R5a–d including `CustomerId`→`customer_id` and PK fallback; `no-primary-key`, `composite-key`, `key-not-primary`, `generated-key-type`; `duplicate-column`; `unresolved-property` nearest-name text; `NotPersisted` for get-only properties; Strict promotes warnings; report mode collects every refusal while non-report mode throws `SchemaMismatchException` with `Code`s | A misbinding or a silent drop turns a named case red |
| `RelationalColumnsValueChoiceSpec.cs` (theory over the §03a table) | Every CLR × Family row yields the documented shape, codec id and traits, or refusal code, for both rule sets (`DriverWritesTextScalars` on/off, `TimestampTzRequiresUtc` on/off); codec round trips including nullable types; `bool-integer` rejects 2; `enum-integer` rejects an undefined value and accepts `[Flags]` combinations | A wrong codec or a trait that is too permissive |
| `RelationalForeignOwnershipSpec.cs` (an orchestrator with its own `ProbeDdl` that counts `Describe`, `DescribeCatalog` and mutations, following `RelationalOwnershipSpec.cs:326`) | (1) Foreign + existing table + Managed/AutoCreate: `Mutations == 0`, `DescribeCatalog` called, `Describe` not called. (2) Foreign + absent column: corrective Absent and `Mutations == 0`. (3) Foreign + fully described MySQL-style states with mismatched CLR types: no drift (Matches skipped). (4) Foreign + Required index: refused; non-required index: `IndexNotBuilt` unverified, no CreateIndex. (5) **F11**: Framework + existing table without `Json`: corrective `foreign-table`, `Mutations == 0` **[R]**. (6) Unspecified (explicit map) + existing table missing a column: `AddColumn` still issued (pins DATA-0110). (7) Projection-over-value: expected projected, actual `IsProjected=false`: corrective, no `RebuildProjection` **[R]**. (8) Framework/Unspecified never call `DescribeCatalog` (zero extra I/O on the Document path) | Each case names one schema law |
| `RelationalColumnsCodecPlanSpec.cs` | The compiled Columns `MappingPlan.Id` differs from the Document plan's for the same entity; the Document plan (via `RelationalManagedMapping.Compile`) has exactly bindings `Key:Id->Id`, `Object:$->Json` plus derived ones, and no `Columns` attachment; a collection-typed non-root Object binding mints **no** `Derived` bindings (`Capacity`/`Count`) after the `ExpandStructuredBindings` fix | Two derivations on one cache key; the Firebird shadow-column regression |

### 2.2 `Koan.Tests.Data.Core` (`tests/Suites/Data/Core/Koan.Tests.Data.Core/Specs/Schema/`)

| Spec file | Facts | How it can fail |
|---|---|---|
| `SchemaInvestigationFallbackSpec.cs` | InMemory entity: `Customer.Schema.Investigate()` returns `Paradigm == Unknown` with one `investigation-unsupported` finding, no exception, and no repository instruction call. `EntitySchemaInvestigation.TryResolve` handles the full name, a unique short name, and an ambiguous or unknown name (false) | The fallback throws or invents a shape |
| `MappingValueConversionReadSpec.cs` | DateTime(Utc/Unspecified/Local)→DTO offsets; DateTime→DateOnly; TimeSpan→TimeOnly; DTO→DateTime; every existing conversion unchanged (enum from string and number, Guid from string, TimeSpan from ticks) | Ordering after the `IConvertible` fallback would make DateTime→DTO throw |

### 2.3 `Koan.Data.Connector.Sqlite.Tests` (`.../Specs/Columns/`)

| Spec file | Facts | How it fails |
|---|---|---|
| `SqliteColumnsFilterConvergenceSpec.cs` | §1 | §1 |
| `SqliteColumnsBrownfieldSpec.cs` | Raw EF-form seed in `customers(customer_no TEXT PK, display_name TEXT NOT NULL, tier INTEGER NOT NULL, bal_cents INTEGER, amount TEXT /*decimal EF*/, created_utc TEXT /*DateTime EF*/, seen_at TEXT /*DTO EF*/, ref_id TEXT /*Guid upper*/, tags TEXT, legacy_flag INTEGER NULL)` plus an AFTER UPDATE trigger. (a) `Get` hydrates every value to the seeded literal. (b) `Query(c => c.Tier == Gold && c.Balance > 100)` pushes down (receipt + `PushdownGuard`). (c) `Count`, `Sum(Balance)`, `Min/Max(CreatedUtc)`; `Select` of two fields with `ProjectionHandled`. (d) `Save` of an existing row: raw `typeof(tier)='integer'`, `amount` text `'12.50'` in driver form, `ref_id` upper-case, `created_utc` in `yyyy-MM-dd HH:mm:ss.FFFFFFF` form, `legacy_flag` unchanged, and the trigger fired (audit row) **[R]**. (e) A new entity insert: raw forms as in (d). (f) `Remove`; `RemoveAll()` issues DELETE and the trigger fires; `RemoveAll(Fast)` is refused W5. (g) `[Version] long` conditional replace refuses a stale write. (h) `[Column]` declared, a `[RenamedFrom("disp_nm")]` alias, and fold binding. (i) `sqlite_master` is byte-identical across boot plus every operation. (j) Refusals: `Where(c => c.SeenAt > x)` gives F1; `OrderBy(SeenAt)` gives `SortHandled == false` and a paged one throws `QueryReceiptRejectedException`; `Sum(Amount)` gives F3; `Where(c => c.Amount == 12.50m)` pushes down (Eq allowed). (k) Facts: `koan.data.schema.layout` Selected, and `koan.data.schema.columns` Degraded naming `seen_at` | Each lettered fact is one guarantee |
| `SqliteColumnsGeneratedKeySpec.cs` | `orders(order_id INTEGER PRIMARY KEY AUTOINCREMENT, ...)` with `Entity<long>`: `Save` with Id 0 inserts and reads back the generated id; `Save` of an existing id issues UPDATE (raw row changes, count unchanged); `Save` of an absent id gives W2 with count unchanged **[R]**; `Insert` with an explicit id gives W4. A plain `INTEGER PRIMARY KEY` (no AUTOINCREMENT): application-supplied key; Id 0 gives W1 | Never insert an explicit identity |
| `SqliteColumnsWriteFenceSpec.cs` | An unmapped `region TEXT NOT NULL` with no default: `Get` works; `Save` of an existing row updates and preserves `region`; `Save` of a new row gives W3 with count unchanged **[R]**; `Investigate().WritesServiceable == false` | The fence |
| `SqliteColumnsRefusalSpec.cs` | B1 (External and Managed: no table created, no file created for an absent DB), B2 (tenant trait), B3 (polymorphic family), B4, B5, B6, B13–B17, F4 (partition), F5 (analytics question throws `NotSupportedException` with the `analytics-unsupported` code); each message contains entity, source, subject and the correction keyword | Silent acceptance |
| `SqliteColumnsFirstVerbSpec.cs` | On a fresh host per fact, each of these as the **first** operation completes without the `Koan defect` `InvalidOperationException`: `Get`, `GetMany`, `Query`, `Count`, `Sum`, `Min`, `Save`, `UpsertMany`, `SaveBatch` (Batch), `Remove`, `RemoveAll`, conditional replace (`[Version]`), `Insert`, `UpsertWithOutcome` (through the facade path that uses it), `EnsureReady`, the `relational.schema.validate` instruction, `Investigate`, and lexical `Search` (expects B5, not the defect) | A missed `Plan()` site (the two-phase audit) **[R: revert one migrated site]** |
| `SqliteDocumentForeignTableSpec.cs` | A Document entity (no attribute, no source layout) under Managed+ReadWrite against a raw table `X(Id TEXT PK, name TEXT)`: first op throws `SchemaMismatchException` with code `koan.data.schema.foreign-table` and the F11 text; `sqlite_master` unchanged (no `Json` added) **[R]** | Today's silent `ALTER ADD Json` |
| `SqliteSchemaInvestigationSpec.cs` | Columns entity: report `Paradigm == RelationalFlatColumns`, `Layout == "columns"`, PK `[customer_no]`, every property `Bound` with its Rule, `legacy_flag` unmapped with `SuggestedProperty == "public long? LegacyFlag { get; set; }"`, the `seen_at` caveat. Document entity on the same table: `layout-detected-columns` plus a dry-run `SuggestedEntitySource` that compiles in the reader's head (asserted by substring). A Koan Document table gives `RelationalDocument`. An absent DB file gives `Absent` and **no file created**. A `ReadOnly`+External source works. A tenant-scoped entity works (pipeline carve-out). `sqlite_master` is unchanged, and the readiness memo is untouched: a later first operation still validates | Investigation that provisions, or that refuses under scope |

### 2.4 `Koan.Data.Connector.DuckDb.Tests` (`.../Specs/Columns/`)

| Spec file | Facts | How it fails |
|---|---|---|
| `DuckDbColumnsFilterConvergenceSpec.cs` | The same oracle as §1 on DuckDb: raw tables with `tier INTEGER`, `tags JSON` | DuckDb JSON functions over a JSON column |
| `DuckDbColumnsNativeTypesSpec.cs` | Raw `items(id VARCHAR PK, amount DECIMAL(18,4), seen_at TIMESTAMPTZ, day DATE, tod TIME, dur INTERVAL, ref UUID, ok BOOLEAN, tier INTEGER)`. Round trip against literals; `Where`/`OrderBy`/`Page` on `seen_at`, `day`, `amount` pushed down (`SortHandled` and `PaginationHandled` true) **[R]**; raw `typeof(seen_at)` stays `TIMESTAMP WITH TIME ZONE`. This spec **settles the UNVERIFIED DuckDB.NET DateTimeOffset binding** (03a §6) | Native temporal pushdown |

### 2.5 `Koan.Data.Cutover.Tests`

`ColumnsSourceCutoverSpec.cs`; see §06 §3.

### 2.6 `Koan.Web.Admin.Tests`

**Project edit:** `Koan.Web.Admin.Tests.csproj` gains a `ProjectReference` to `src/Connectors/Data/InMemory/Koan.Data.Connector.InMemory.csproj`.

**Spec:** `tests/Suites/Web/Koan.Web.Admin.Tests/KoanStudioSchemaSpec.cs`. Facts:
- 404 in Production, with `Enabled=false`, and with `StudioEnabled=false`;
- 404 for an unknown entity and for a missing `entity`;
- 200 in Development with admin authorization, with `Cache-Control: no-store` and a body with `Paradigm == Unknown` (the InMemory fallback);
- `studio/context` carries `SchemaUrl`;
- unauthenticated gives the filter's existing 401/403.

### 2.7 `Koan.Mcp.Operations.IntegrationTests`

`SchemaToolsetSpec.cs` (InMemory, already referenced). Facts:
- with the flag off, the tool is absent from `tools/list`;
- with it on, a call with no grant is refused by `OpsGate`, and an anonymous or STDIO caller is refused;
- with a grant, the result is the report, with an unknown entity giving `entity-unknown`;
- the tool is marked read-only;
- `McpOperationsModule.Report` lists `schema`.

Extend `OpsHarness.cs` only if it hard-codes the toolset keys.

## 3. Container lanes (written in this commit; certified only by Docker lanes; claims stay unpromoted)

| Project | Spec | Settles |
|---|---|---|
| `Koan.Data.Connector.Postgres.Tests` | `PostgresColumnsBrownfieldSpec.cs`, `PostgresColumnsFilterConvergenceSpec.cs` | `DescribeCatalog` via `information_schema`; case-sensitive quoted names (`"Email"` and `email`); `timestamptz` UTC codec; `GENERATED ALWAYS` identity: Save of an existing row issues UPDATE and Koan never inserts an explicit identity; `CAST(@ AS jsonb)` into a `json` column; enum over `integer` |
| `Koan.Data.Connector.Cockroach.Tests` | `CockroachColumnsBrownfieldSpec.cs` | the hidden `rowid` exclusion; `SERIAL`/`unique_rowid()` |
| `Koan.Data.Connector.MySql.Tests` | `MySqlColumnsBrownfieldSpec.cs`, `MySqlLegacyMappingSpec.cs` (the first explicit-map evidence) | `tinyint(1)`→Boolean; unsigned; CI-collation equality (`foldsCase: true`); Matches skipped for Foreign; the projection-over-value guard against a real generated column |
| `Koan.Data.Connector.SqlServer.Tests` | `SqlServerColumnsBrownfieldSpec.cs` | `IDENTITY` + UPDATE path; `rowversion` read-only binding; `datetimeoffset`; legacy `datetime` equality at 1/300 s (**expected to expose risk R5; record the result**); `OUTPUT` on a table with triggers (a loud store error, recorded) |
| `Koan.Data.Connector.Firebird.Tests` | `FirebirdColumnsBrownfieldSpec.cs`, `FirebirdLegacyMappingSpec.cs` | upper-case catalog names; BOOLEAN vs SMALLINT; JSON members as `json-text`; empty shadow columns |
| `Koan.Data.Cutover.CrossProvider.Tests` | `ColumnsToDocumentCrossProviderSpec.cs` | §06 §4 |
| `tests/Fixtures/AotRelational` (scheduled `aot-verify`) | add one `[StorageLayout(Columns)]` entity over a raw-created SQLite table in `Program.cs`, printing `adapter=` and the layout fact | Reflection-free binding under ILC (`DeclarationOrder`, no `MetadataToken`); `aot-lint` leg F runs in the ratchet |

## 4. What CoreOnly certifies, and what it does not

**Certifies:**
- the spine;
- SQLite and DuckDb Columns end to end;
- F11 and the projection guard (orchestrator, Docker-free);
- investigation via SQLite plus the Core fallback;
- Studio and MCP gating;
- SQLite(Columns) → SQLite(Document) cutover.

**Does not certify:**
- Postgres, Cockroach, MySql, SqlServer and Firebird Columns;
- cross-provider cutover;
- AOT publish-and-run.

PROGRESS.md and `product/claims.json` evidence must say this in those words.
