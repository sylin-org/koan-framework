# Continuation

You are continuing ARCH-0151 "adapter convergence" in Koan Framework (.NET 10): rebuilding every adapter family
(data, AI, auth, vector, relational, document, key-value) on shared layers. You act as the consultant: you rule on
design questions, review, merge, and run worker subagents (cheaper models) for the cards.

## Read, in this order

1. `CLAUDE.md` (project laws) and `docs/MEMORY.md`.
2. `docs/initiatives/adapter-convergence/HANDOFF.md`: §0 rules every worker inherits, §2 the numbered prompts in
   order, §3 the merge procedure. Its tables mark what is done.
3. The State section below; it is newer than HANDOFF.md.
4. For any card: `BOOTSTRAP.md`, the card in `tasks/`, the cited `specs/`, the `LEDGER*.md` rows.

## How to work

- Quality bar: lean, greenfield, break and rebuild, no shims, one home for state, limit by shape rather than by
  guards. No `Async` suffix on Koan surfaces. One commit per slice, Core-only commits isolated under §0.5, no
  attribution lines, never push.
- Proof per slice is light: build plus the touched projects' fast suites. Docker matrix, forge and docs-lint at
  merge points and major family milestones.
- Never run concurrent `dotnet build` commands in the same checkout (shared output paths).

## Current checkpoint (2026-12-06)

All adapter-convergence work is coalesced onto local `dev`. Active checkout is on `dev`.

- **Phase 1 (Core C1–C8):** Complete.
- **Phase 2 (Data D1–D9 + closeout):** Complete.
  - D1–D5g, D6 (`DataCaps` deleted, `DataCapabilities` bound from `CapabilityBinding`), D7 (data tools),
    D8 (27-method `DataAdapterConformance<TFixture>` across 14 record stores), D9 (full data source node,
    `DataLifecyclePipeline`, `ProviderElections`), R46 (`CanonRelationshipMetadataSpec` IVT removed), and
    R75 (`KoanProviderPreferences` restricted to the two spec forms) have all landed.
- **Phase 4 (AI, Auth, Cache, Messaging, Storage):** Complete.
  - **AI14 (R47)** landed in `d3e5d7cde` (Data/AI) + `2b6d22cb7` (Core-only generator cleanup): `[Embedding]`,
    `[Embed]`, and `[EmbeddingIgnore]` implement `IEntityDeclaration` markers and fold in `EntityDescriptor`;
    all name-based matching deleted from `EntityDescriptor.Reflect` and `RegistrySourceGenerator`.
  - **Auth A9** landed in `ce18fc2f1`: `AuthProviderDefinition.Dependencies` attaches `IDataDefaultSource`
    to `auth:atproto`, `AtprotoAuthModule.Start` throw removed, `AtprotoProtocol.Ready` reports
    `AdapterReason.MissingDependency` when `AtprotoSession`'s store lacks `ConditionalReplace`, host starts
    cleanly with `/health/ready` healthy.
- **Phase 3 · Key-Value (`KV1`–`KV3b`):** Complete.
  - `KV1` (`6e8a60a95`, `InMemory` 27/27 + `Json` 27/27 GREEN; R65 closed via `LocalRoute.Replace`),
    `KV2` (`92529fd8e`, `Redis` 27/27 verify + 3/3 scale GREEN),
    `KV3a`/`KV3b` (`31b7c3c58` + child, `DynamoDb` 27/27 verify + 3/3 scale GREEN).
- **Phase 3 · Relational (`RL0`–`RL15`):** Complete.
  - `RL0`–`RL5`: conformance kit (`36` methods across 7 relational stores), unified `IRelationalDialect`,
    `SqlFilterSpelling`, `IRelationalDdl.Describe` + `SchemaValidation`, `RelationalStampStore` + index drift
    (R55 closed), `RelationalInspector` + `SqlLiteral`.
  - `RL6` (`01b766cc2` Core + `3a2032ade` Data/Relational/SQLite): `ICapabilitySource` + `CapabilityBinding.Build`
    in Core; `ContainerName`-explicit store contracts (zero `AsyncLocal` on `PrimitivePath`); `ColumnsLayout` /
    `SchemaInvestigation` on `StoreProfile` (zero `IDataRepositoryTraits` on `PrimitivePath`/`RelationalStore`);
    `[RowConverter]` (R51) and `[Stored]`/`[StoredValue]` (R52) folded into `EntityDescriptor`; `RelationalStore`
    + `RelationalStatementCompiler` + `RelationalGuardedWrite` + `RelationalBulkWriter` on SQLite (**33/33 verify**
    + **3/3 scale GREEN**, `Sqlite.Tests` 365/365, `Relational.Tests` 391/391).
  - `RL7` (`91db5d492`, Data/Relational/SQLite): `IRelationalConnector`, `RelationalTransactionManager`
    (host-clock bounded transient retry on begin/hold-lock/commit only), `RelationalReadOnlySession`,
    `RelationalProbe`, `RelationalStoreContext` (`RelationalStoreOperations` removed), published `SqliteConnector`
    (Core `RouteHolder` + `LocalRoute.Of` R18 + `OnOpen`), and SQLite D9 source node on `SqliteProvider`
    (`SqliteConnections`, `SqliteRoute`, `SqliteHealthContributor` removed — R22/R26 closed for SQLite). SQLite C#
    LOC reduced 2,270 → **1,974** across 14 files; `Relational.Tests` **395/395**, `forge-verify -Adapter Sqlite`
    **33/33 GREEN**, `Sqlite.Tests` non-scale **363/364** + `SqliteSequenceHeadSpec` **10/10**, `MultiNodeContention`
    **7/7**, `Identity.Sqlite` **29/29**, `SqliteVec` **64/64**.
  - `RL8` (`9ae8fe6c9`, Data/Relational/Npgsql/Postgres): `NpgsqlConnector` (Core `RouteHolder`, `OnOpen`, `ProbeMaintenance`),
    `NpgsqlAdvisoryLock`, `NpgsqlXmaxOutcome`, `NpgsqlDialectHelper.Failures` (`FailureMap` + UTC `DateTimeOffset[]`
    array binding), `RelationalStore` + D9 source node on `PostgresProvider`, `TablesAtBoot` single-probe boot
    short-circuit, `PostgresHealthContributor`/`PostgresFailureClassifier`/`NpgsqlRepository`/`NpgsqlEntityPlan`
    deleted (R8, R17, R21, R22, R26, R31, R74 closed for Postgres). `forge-verify -Adapter Postgres` **33/33 GREEN**
    verify & **3/3 GREEN** scale; `Connector.Postgres.Tests` non-scale **104/104**; `Web.AdapterSurface.Postgres`
    **71/71**; `Jobs.Adapter.Postgres` **114/114**; `PgVector` **28/28**; `Cutover` **18/18**; `Relational.Tests`
    **395/395**; `Core.Probe.Tests` **14/14**.
  - `RL9` (`ce6cf988f`, Data/Relational/Npgsql/CockroachDB): `NpgsqlConnector.Build` Cockroach defaults (`26257`, `SslMode.Disable`),
    `NpgsqlDialectHelper.CreateDatabase` maintenance-DB overload, `CockroachProvider` D9 source node (`defaultdb`) +
    `RelationalStore` + `NpgsqlConnector`, removed `CockroachHealthContributor`/`CockroachTransactionDriver`/`Discover()`,
    `CockroachDiscoveryAdapter` delegated to `NpgsqlConnector.ProbeMaintenance`, Cockroach removed from `Koan.Core.Probe.Tests`,
    added `CockroachSourceNodeSpec` (R17, R21, R22, R26, R31 closed for CockroachDB). `forge-verify -Adapter Cockroach`
    **33/33 GREEN** verify & **3/3 GREEN** scale; `Connector.Cockroach.Tests` non-scale **47/47**; `Relational.Tests`
    **395/395**; `Core.Probe.Tests` **13/13**.
  - `RL10` (`d523f1c79`, Data/Relational/DuckDb): `IRelationalDialect.ReadColumn` + `SupportsBatchedStatements`, `RelationalReadOnlySession`
    `ROLLBACK` cleanup, `DuckDbConnector` (`RouteHolder`, `LocalRoute.Of("data/Koan.duckdb")`, `OnOpen`), `DuckDbProvider`
    on `RelationalStore`/`IDataStoreFactory`/`IDataSourceNodeFactory`/`RelationalTransactionManager`, `DuckDbProvider.Dialect`
    `FailureMap` (`DuckDBErrorType.Constraint` → `UniqueConflict`, Rel §12 Q1) + `IRelationalSetParameter` + `Guid` VARCHAR encoding,
    deleted 7 obsolete legacy files (`DuckDbRepository`, `DuckDbEntityPlan`, `DuckDbConnections`, `DuckDbRoute`, `DuckDbFailureClassifier`,
    `DuckDbHealthContributor`, `ReadOnlyDuckDbTransaction`), added `DuckDbSourceNodeSpec` (R8, R18, R22, R26, R60, R71 closed for DuckDB).
    `forge-verify -Adapter DuckDb` **33/33 GREEN** verify & **3/3 GREEN** scale; `Connector.DuckDb.Tests` non-scale **106/106**;
    `Analytics.Tests` **47/47**; `Relational.Tests` **395/395**; `forge-verify -DockerFree` **ALL 4 GREEN**.
  - `RL11` (`159705e22`, Data/Relational/SqlServer): `SqlServerConnector` (`RouteHolder`, unpooled `Dedicated`/`ReadOnly`, `OnOpen`),
    `SqlServerProvider` onto `IDataStoreFactory`/`RelationalStore`/`IDataSourceNodeFactory`/`RelationalTransactionManager`,
    `SqlServerProvider.Dialect` `FailureMap` strictly by `SqlError.Number`, `maxParameters: 2_098`, `IRelationalSetParameter.PreferInlineSetsUntilLimit`
    budget-aware `SqlFilterSpelling.Walk`, symmetric `TRY_CONVERT(float/real, text)` for JSON array doubles/floats (`SqlServerJsonSet.SelectRealText`),
    `TimeSpan`/`DateOnly`/`TimeOnly` `EncodeScalar` + `SqlServerJsonSet`, `IRelationalHoldLock` `DbTransaction?` overloads,
    `PatchBindsTypedScalars`, scoped `BuildConflictAssignments` to `OnConflict`; deleted 5 legacy files (`SqlServerHealthContributor`,
    `SqlServerRepository`, `SqlServerRepositoryOptions`, `SqlServerEntityPlan`, `SqlServerFailureClassifier`), removed SqlServer
    from `Koan.Core.Probe.Tests`, removed `Discover()`, added `SqlServerSourceNodeSpec` (R8, R17, R21, R22, R26, R31, R60, R71 closed for SQL Server).
    `Relational.Tests` **396/396**, `Core.Probe.Tests` **12/12**, `forge-verify -Adapter SqlServer` **33/33 GREEN** verify & **3/3 GREEN** scale,
    `Web.AdapterSurface.SqlServer` **68/71** (3 skips), `Jobs.Adapter.SqlServer` **114/114**, `forge-verify -DockerFree` **ALL 4 GREEN**.
  - `RL12` (`cf05ffdac`, Data/Relational/MySql): `MySqlRelationalConnector` (`RouteHolder`, `UseAffectedRows=false`, 64-char SHA-256 `ResolveUnitKey`),
    `MySqlJsonSet` (`JSON_TABLE` sets w/ IEEE-754 exact `double`, `VARCHAR(512)`/`LONGTEXT` `utf8mb4_bin`, string-encoded `decimal`),
    `MySqlProvider` onto `IDataStoreFactory`/`RelationalStore`/`IDataSourceNodeFactory`/`RelationalTransactionManager`,
    `MySqlProvider.Dialect` `FailureMap` strictly by `MySqlException.Number`/`MySqlErrorCode`, `PreferInlineSetsUntilLimit`,
    `CollectionMemberOf`/`JsonArrayContains`/`JsonArrayElementLike` scalar `COUNT(*)` subqueries over `JSON_TABLE` (avoiding MySQL 8.4 semi-join optimizer bug),
    ordinal `utf8mb4_bin` `StringMatch`, `RelationalSchemaOrchestrator.Plan` managed-field projections for `ProjectsScalarColumns && IndexesManagedFields`,
    `RelationalStatementCompiler` `UpdateThenInsert` fallback on secondary unique indexes or nested roots, `MySqlDdlExecutor` projection type preservation;
    deleted 7 legacy files (`MySqlHealthContributor`, `MySqlConnectionStrings`, `MySqlRepository`, `MySqlRepositoryOptions`,
    `MySqlEntityPlan`, `MySqlFailureClassifier`, `MySqlTransactionDriver`), removed MySQL from `Koan.Core.Probe.Tests`, removed `Discover()`,
    delegated `MySqlDiscoveryAdapter.Probe` to `ProbeMaintenance`, added `MySqlSourceNodeSpec` (R8, R17, R21, R22, R26, R31, R60, R71 closed for MySQL).
    Tracked C# LOC reduced 2,167 (20 files) → **1,973** (15 files); `Relational.Tests` **397/397**, `Core.Probe.Tests` **11/11**,
    `forge-verify -Adapter MySql` **33/33 GREEN** (`58.8s` verify) & **3/3 GREEN** (`473.7s` scale),
    `Connector.MySql.Tests` non-scale **57/57**, `forge-verify -DockerFree` **ALL 4 GREEN**.
  - `RL13` (`5daccdb93`, Data/Abstractions/Core/Relational/Firebird): `FirebirdConnector` (`IRelationalConnector`, `RouteHolder`, `ClearPool`, handshake-timeout-enforcing offloaded `OpenCancellable`),
    `FirebirdSetParameter` (scalar bool predicates, O(N log K) sorted-OCTETS binary-search `CASE`/`POSITION` string sets, RFC 4122 big-endian `HEX_DECODE` `Guid`, IEEE-754 `double`, `float` cast, packed chunks `<= 8,000` chars),
    `FirebirdProvider` onto `IDataStoreFactory`/`RelationalStore`/`IDataSourceNodeFactory`/`RelationalTransactionManager` (`DefaultSchema = "main"`),
    `FirebirdProvider.Dialect` `FailureMap` strictly by Firebird ISC codes + `IRelationalJsonPaths` `MaxDepth = 1` + shadow columns (`CompileShadowColumns`, `IsIndexed`),
    optional guarded `IBulkWrite`/`IBulkRemove` batch facets in `Abstractions`/`Data.Core` (`PrimitivePath.Writes`)/`Relational` (`MERGE INTO` batching + inline `VARCHAR(8191)` for small `BLOB SUB_TYPE TEXT` roots),
    `SqlFilterSpelling` F2 collection refusal parity under `Columns` (R57 closed); deleted 8 legacy files (`FirebirdHealthContributor`, `FirebirdConnectionStrings`, `FirebirdRoute`,
    `FirebirdRepository`, `FirebirdRepositoryOptions`, `FirebirdEntityPlan`, `FirebirdFailureClassifier`, `FirebirdTransactionDriver`), removed Firebird from `Koan.Core.Probe.Tests`, removed `Discover()`,
    delegated `FirebirdDiscoveryAdapter.Probe` to `ProbeMaintenance`, added `FirebirdSourceNodeSpec` (R8, R17, R21, R22, R26, R31, R57, R60, R71 closed for Firebird).
    Tracked C# LOC 1,795 (20 files) → **1,920** (14 files); `Relational.Tests` **398/398**, `Koan.Tests.Data.Core` **1,048/1,048**, `Core.Probe.Tests` **10/10**,
    `forge-verify -Adapter Firebird` **33/33 GREEN** (`88.0s` verify) & **3/3 GREEN** (`94.0s` scale),
    `Connector.Firebird.Tests` non-scale **56/56**, `forge-verify -DockerFree` **ALL 4 GREEN**.
  - `RL14` (`c032a6b65`, Abstractions/Relational/Npgsql/Analytics/7 Relational Connectors): Deleted all 7 `RelationalRepositoryBase*.cs` partials,
    `RelationalEntityPlan.cs` (preserving `RelationalProjectionPlan<TEntity>` on `RelationalBindingPlan.cs`),
    `IRelationalTransactionDriver.cs`, `RelationalTransactionHub.cs` (moving `UnitBox`/`HeldState`/`Turn`/`RelationalUnit` into `RelationalTransactionManager.cs`),
    `IRelationalDdlExecutor.cs`, and all 6 connector `*DdlExecutor.cs` files by unifying catalog inspection and DDL execution into `IRelationalDdl` + `RelationalDdlSession` (`IRelationalDdlSession`);
    stripped legacy `RelationalEntityPlan` overloads from `IRelationalFullText`; removed unused `Koan.Data.Relational` ref from `Koan.Data.Analytics.csproj`;
    migrated tests (`ColumnsSpecSupport.BoundModel`, `RelationalEntityPlanAotSourceSpec` -> `RelationalBindingPlan.cs`, `SqlParametersDialectSpec` -> `RelationalTransactionManager`, DDL fakes -> `IRelationalDdlSession`) and docs;
    relational legacy-path adapters reduced to **0**. `Koan.sln` **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,824` files);
    `Relational.Tests` **398/398**; `Analytics.Tests` **47/47**; `forge-verify -DockerFree` **ALL 4 GREEN**;
    container-backed relational **ALL 5 33/33 GREEN** (`Postgres`, `Cockroach`, `SqlServer`, `MySql`, `Firebird`).
  - `RL15` (Data.Core/Relational): Measured and trimmed `RelationalColumnsMapping` / `RelationalStoredCodecs` / `RelationalBindingPlan`
    against `EntityDescriptor`: added `EntityMember.ExplicitColumnName` to eliminate 3 `ProjectionResolver.TryExplicitColumnName` reflection reads in `RelationalColumnsMapping`,
    deleted `RelationalStoredCode`/`RelationalStoredDeclaration` wrappers + copy allocation in `RelationalStoredCodecs` in favor of `EntityMemberStored`/`StoredEnumCode` directly,
    removed duplicate `IsIntegral`, `IsScalarType`, and `IsCollectionType` helpers; verified callers are `RelationalBindingPlan` and `RelationalStore.Schema` (`InvestigateCore`).
    Line counts: `RelationalStoredCodecs` `1,137` → **1,120**, `RelationalBindingPlan` `1,034` → **1,019**, `RelationalColumnsMapping` `1,283` → **1,298**, `RelationalColumnCodecs` **374**, `RelationalColumnNames` **270**.
    `Koan.sln` **0e**; `aot-lint.ps1` **0 hazards** (`2,824` files); `AotRelational` **0w/0e**; `Relational.Tests` **398/398**; `Koan.Tests.Data.Core` **1,048/1,048**;
    Columns/Legacy/StoredEncoding specs: Sqlite **65/65**, Postgres **9/9**, Firebird **8/8**; `forge-verify`: `Sqlite` **33/33 GREEN**, `Postgres` **33/33 GREEN**, `Firebird` **33/33 GREEN**.
- **Resume at `X1` (Phase 3 Document):** `CouchDB rebuilt` per
  `docs/initiatives/adapter-convergence/tasks/phase-3-document.md#x1--couchdb-rebuilt`.
  Followed by `X2` (Couchbase), `X3` (`Koan.Mongo`), `X4` (Mongo store), Phase 3 Vector (`V1`–`V16`), and Phase 5 (remove bridges:
  `LegacyPath`, `LegacyStoreAmbient`, `CurrentDataOperation`, `IRecordStoreFactory` slimming R78, full matrix run).
- Known pre-existing failures (not regressions): Milvus skipped.
- Keep untracked `AGY-Q01-Trial2.ps1` in the repo root untouched and unstaged.
