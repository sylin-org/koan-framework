---
type: GUIDE
domain: data
title: "Adapter convergence: phase 3 cards (relational)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: draft
  scope: task cards for the relational family (layer, Npgsql sub-layer, seven adapters); paths and counts are as of authoring (`edebecde8`, D3b1) and must be verified
---

# Phase 3: relational

Read [BOOTSTRAP.md](../BOOTSTRAP.md), then [specs/core.md](../specs/core.md), [specs/data.md](../specs/data.md) and
[specs/relational.md](../specs/relational.md) (**Rel spec**; "Rel 3" is its section 3), and the
[relational inventory](../inventory/relational.md). Phase 2 (D1 to D9) must be done, and key-value before this family
(README roadmap). Every card's proof also includes the acceptance contract in [README.md](../README.md),
`forge-verify -DockerFree`, docs-lint and skills-verify.

**Lanes.** RL0 to RL8 are layer cards: the relational lead runs them one at a time in the main checkout, one commit
each, titled "(adapter convergence phase 3, relational RLn)", with its entry in [LEDGER.md](../LEDGER.md). RL9 to RL13
are adapter cards: after RL8 they run in parallel, one Sonnet worker per card, each in its own worktree on
`adapter/relational-<adapter>`, touching only its connector project and its test projects; the lead checks each
result, records it and merges it. RL14 is the lead's, after the last of them. A worker that needs a layer change
stops and asks the lead.

**How the family moves.** A contract every adapter already has (dialect, filter, DDL, indexes, inspector) changes for
all seven at once, in a layer card, so the tree never holds two of them. The store itself (`RelationalStore` and the
tools that replace a repository's overrides) arrives with SQLite and PostgreSQL, then one adapter per card. Until its
card, an adapter keeps running on `RelationalRepositoryBase`: the old base is relational's share of the legacy
repository path listed in README (consultant ruling, 2026-12-03), not a new bridge. It takes no new member and is
deleted in RL14.

**Not here.** CouchDB's whole-corpus push-down failure belongs to the document cards (X1).

`RB` = `src/Koan.Data.Relational/Execution/RelationalRepositoryBase*.cs` (seven partial files, 2,251 lines).
`RA` = `src/Koan.Data.Relational.Abstractions`. `NP` = `src/Koan.Data.Relational.Npgsql`. `C/<X>` =
`src/Connectors/Data/<X>`. `T/<X>` = `tests/Suites/Data/Connector.<X>/Koan.Data.Connector.<X>.Tests`. `RT` =
`tests/Suites/Data/Relational/Koan.Data.Relational.Tests`.

**Tree against the spec (verified 2026-12-03, at `edebecde8`).** Adapter sizes match the spec within five lines:
SQLite 3,014; DuckDB 3,578 (with the 698-line analytics sink); Npgsql 1,686; PostgreSQL 761; CockroachDB 673; SQL
Server 1,970; MySQL 2,391; Firebird 2,089. The layer is 10,741 lines in 54 files, the abstractions 861 in 24. Every
type the spec removes is present. Differences to carry:
- Transaction drivers are seven, but only two are their own files (`C/MySql/Runtime/MySqlTransactionDriver.cs` 94,
  `C/Firebird/Runtime/FirebirdTransactionDriver.cs` 60); the others sit inside `SqliteConnections.cs`,
  `DuckDbConnections.cs` and the PostgreSQL, CockroachDB and SQL Server adapter factories.
- The store marker table `__koan_store` is `src/Koan.Data.Abstractions/StoreMarker.cs`, also written by Json and Mongo;
  Rel 3's stamp table extends the relational use only (`NP/NpgsqlStoreMarker.cs`, SQLite's connections and factory).
- SqliteVec and PgVector do not reference the SQLite or Npgsql connectors; they use `Microsoft.Data.Sqlite` and
  `Npgsql` directly (`SqliteVecRepository.cs:13`, `PgVectorRepository.cs:14`). The relational cards publish the
  connection tools (Rel 5); the vector cards adopt them.
- D3b1 left the relational base asking the provider catalog for its plan's adapter and calling `ResolveStorage`
  through the ambient binding (R60); D5 hands a store its binding in `Create`, so RL6 reads names from the binding.
- `Koan.Data.Analytics.csproj:14` references `Koan.Data.Relational` and uses none of it (seen; RL14).
- Seven health contributors (one per connector), five discovery adapters (all but SQLite and DuckDB), and the
  `"auto"` sentinel in all seven options types remain (R17, R21, R22, R26, R31). DuckDB also anchors a temp path
  under `.koan` in `DuckDbConnections.cs:158` (R18).
- `MaximumSetMembers` is data's (`src/Koan.Data.Abstractions/Filtering/FilterSupport.cs:32`, read by the pipeline);
  five relational `*Features` set it by hand.

| Card | Title | Files (est.) | Needs from phase 2 | Merge point |
|---|---|---|---|---|
| RL0 | Relational conformance class; every relational project derives it | ~16 | D8 | |
| RL1 | Provider type and one dialect | ~25 | D6 | |
| RL2 | `SqlFilterSpelling` on data's walker | ~10 | D7 (walker) | |
| RL3 | Schema at one depth: `IRelationalDdl.Describe`, `SchemaValidation` | ~20 | D3 | |
| RL4 | Indexes from the variant's plan; drift by stamp | ~22 | D7 (index plan) | |
| RL5 | Inspector paging and `SqlLiteral` | ~12 | | |
| RL6 | `RelationalStore`, statement compiler and slots, on SQLite | ~24 | D4, D5, D6, D7 | |
| RL7 | Connection, units of work and the source node, on SQLite | ~20 | D4, D9 | |
| RL8 | Npgsql sub-layer and PostgreSQL | ~22 | D4 to D7, D9 | after RL8 |
| RL9 | CockroachDB | ~14 | RL8 | |
| RL10 | DuckDB | ~22 | RL8 | |
| RL11 | SQL Server | ~22 | RL8 | |
| RL12 | MySQL | ~24 | RL8 | |
| RL13 | Firebird | ~22 | RL8 | |
| RL14 | Close: the old base and contracts deleted | ~20 | RL9 to RL13 | after RL14 |
| RL15 | Relational mapping measured and cut to what only it states | ~8 | RL14 | after RL15 |

## RL0 · Relational conformance class; every relational project derives it

**Spec.** Rel 9; data 9; core 9.
**Start here.** Data's conformance class (D8), `src/Koan.Testing/AdapterConformance.cs`; the seven `*AodbConformanceSpec`
classes under `T/<X>/` and their fixtures; `RT/MappingConformanceSpec.cs`.
**Deliver.** One family class, `RelationalConformance<TFixture>`, in a new test project
`tests/Suites/Data/Relational/Koan.Data.Relational.TestKit` (ruling: relational specs need relational types), deriving
data's class, with the relational mandate
methods pinned before implementation: `SchemaValidation`, `IndexDrift`, `FailureClassification` with primary-key,
unique and transient cases, and the structural spec that fails when a connector assembly holds DML text outside its
dialect (in the shape of `AsyncSuffixConformanceSpec`). Capability methods bind to the relational interfaces once
they exist (Rel 4); until RL1 they bind to data's. Each relational test project derives it once, in place of data's
class. CockroachDB moves from 3 shared specs to the full set.
**Record, do not fix.** Every failure, by adapter and method, in `BASELINE.md` beside D8's matrix: the list this
family clears. A method that cannot run before its card (for example `IndexDrift` before RL4) fails, and is recorded.
**Proof.** Build; `RT`; every relational suite runs the same method count (SQLite and DuckDB docker-free, the five
Docker suites); the matrix in `BASELINE.md`.

## RL1 · Provider type and one dialect

**Spec.** Rel 2 (the provider, `IRelationalDialect`, the overrides table), 3 (Statements), 4; data 5.
**Start here.** `RA/Linq/ILinqSqlDialect.cs`, `RA/Mapping/IRelationalMappingDialect.cs`,
`RA/Orchestration/IRelationalStoreFeatures.cs`, `src/Koan.Data.Relational/Execution/IRelationalRepositoryDialect.cs`,
`RelationalFeatures.cs`; each adapter's `*Dialect.cs`, `*StoreFeatures.cs`, `*Features.cs` and the nested repository
dialect (`SqliteRepository.cs:547`).
**Deliver.** `IRelationalDialect` with the members Rel 2 lists, and the shape enums `SelectShape`, `UpsertShape`,
`ReturnShape`; `SqlName`. Each adapter's factory becomes its provider (ruling): one type per adapter, a partial class
split across files by contract (`SqliteProvider.Dialect.cs`, later `.Ddl.cs`, `.FullText.cs`), implementing it; the
Npgsql helper set serves the PostgreSQL and CockroachDB providers. The provider grows in later cards. The relational capability interfaces of Rel 4, each with its member, declared on the providers
that have them; data's capability binding reads them. There is no `IRelationalPartialWrite` (ruling: it would have
no member): `RelationalStore` implements data's `IPartialWrite` when the provider has `IRelationalJsonPaths`.
**Spec amendment, in this card's commit.** Rel 4: delete the `IRelationalPartialWrite` row and say the above in its
place. The parameter count moves to `StoreProfile` (one value per
adapter) and the slice sizes derive from it. `RB` reads the dialect and the binding, never a `Supports*` flag.
**Delete.** `ILinqSqlDialect`, `IRelationalMappingDialect`, `IRelationalRepositoryDialect`, `IRelationalStoreFeatures`
and every `*StoreFeatures`; what D6 left of `RelationalFeatures` and the adapter `*Features`; `MaximumIdentityTerms`,
`MaximumInListMembers`, `PrefersSetParameters` and the per-store slice constants; relational stores stop setting
`FilterSupport.MaximumSetMembers` by hand: it derives from the parameter count (Rel 2, Profiles).
**Proof.** Build; aot-lint; `RT`; SQLite and DuckDB suites; the five Docker suites (Postgres, Cockroach, SqlServer,
MySql, Firebird) with no new failure against RL0's matrix.
**Not here.** Removing `UpsertCore`, `Insert`, `Hydrate` overrides (each adapter's card).

## RL2 · `SqlFilterSpelling` on data's walker

**Spec.** Rel 5 (SQL filter spelling), 3 (String match); data 6 (Filter walk).
**Start here.** `src/Koan.Data.Relational/Linq/SqlFilterTranslator.cs` (542), `RelationalFilterSupport.cs`,
`RB` query path (`RelationalRepositoryBase.Queries.cs`); `RT/SqlFilterNullSemanticsSpec.cs`,
`SqlFilterSetMembershipSpec.cs`.
**Deliver.** `SqlFilterSpelling : IFilterSpelling<SqlFragment>`, one for every relational store: the leaf spellings and
parameter allocation kept from the translator, the row qualifier an input. `FilterSupport` follows from the provider's
interfaces. `RB` queries through `FilterWalker` and the spelling. SQL Server's scalar `Contains` honours ordinal match
(Rel 3).
**Delete.** The translator's walk (`Visit`, `Combine`, `Disjoin`, `Conjoin`, `Translate`), `RefuseControlCharacters`,
`RelationalFilterSupport`, `QualifyConditionForWrite`, `RowAlias`.
**Proof.** `FilterConvergence`, `SetMembershipConvergence`, `CollectionSetConvergence`, `DictionaryKeyConvergence` on
every relational suite (docker-free and Docker); `RT`.

## RL3 · Schema at one depth: `IRelationalDdl.Describe`, `SchemaValidation`

**Spec.** Rel 3 (Column validation), 7 (Validate), 2 (`IRelationalDdl`).
**Start here.** `RA/Orchestration/IRelationalDdlExecutor.cs` (150), `RelationalTableShape.cs`,
`src/Koan.Data.Relational/Orchestration/RelationalSchemaOrchestrator.cs` (605), `RelationalSchemaValidation.cs`; the
seven `*DdlExecutor.cs` (`NP/Runtime/NpgsqlDdlExecutor.cs` for two).
**Deliver.** `IRelationalDdl` on each provider with `Describe` reporting presence, `RelationalColumnFamily`,
nullability and key membership; `CreateTable`, `AddColumn`. The orchestrator compares at that one depth; a store
requirement (MySQL key collation) is read back through `FamilyOf`. The three "open or mark unreachable" copies leave
the executors (the orchestrator reaches through the node). `ValidateDeclaredMapping` becomes one layer rule.
**Delete.** The presence-only `Describe`, `ColumnMatches`, the duplicated `Describe`/`DescribeCatalog` (DuckDB, MySQL),
SQLite's and DuckDB's copies of `ValidateDeclaredMapping`, `CreateSchemaMismatchException` overrides.
**Proof.** `SchemaValidation` green on SQLite, DuckDB and the five Docker suites; `RT`; brownfield specs
(`*ColumnsBrownfieldSpec`) unchanged.

## RL4 · Indexes from the variant's plan; drift by stamp

**Spec.** Rel 3 (Index DDL, Index drift), 7 (Provision, Verify); data 6 (Index plan), 12 decision 4; register R55.
**Start here.** `src/Koan.Data.Relational/Orchestration/RelationalIndexNames.cs`, `NP/Runtime/NpgsqlIndexNames.cs`;
drift handling in five executors; DuckDB's index-SQL tokenizer and `*ForTest` hooks in `DuckDbDdlExecutor.cs`;
`NP/NpgsqlStoreMarker.cs`; `C/MySql/Runtime/MySqlDdlExecutor.cs:22`, `MySqlLexical.cs:21`.
**Deliver.** `CreateIndex`/`DropIndex` spell the variant's index plan entry; existing indexes come back in `Describe`;
no adapter names an index. The stamp table, created by the orchestrator in every relational database: equal stamp,
nothing; different and the gate allows, drop and create in one step; gate closed, degraded, unavailable only for a
`Required` index. Lexical objects are stamped the same way. Compose checks each entry against
`IRelationalJsonPaths.MaxDepth`.
**Delete.** `RelationalIndexNames`, `NpgsqlIndexNames`, the executors' drift code and SQL text comparison, DuckDB's
tokenizer and hooks, MySQL's two restated 64-byte limits (R55 closes).
**Proof.** `IndexDrift` and `NameLimits` green on SQLite, DuckDB and the Docker suites; `UniqueIndexTenancy`;
`RT/NpgsqlIndexNamesSpec` becomes the issuer's `NameLimits` (Rel 9); `*MappedIndexSpec`, `*LexicalSearchSpec`.

## RL5 · Inspector paging and `SqlLiteral`

**Spec.** Rel 5 (Inspector, Literal).
**Start here.** `src/Koan.Data.Relational/SourceIntegration/`, the seven `*Inspector.cs`;
`src/Koan.Data.Relational/Mapping/RelationalJsonPath.cs` (`SqlLiteral`); the four literal sites of Rel C21.
**Deliver.** The inspector in `SourceIntegration`: container paging with continuation, descriptor traits, sampling
through `RelationalNeutralReader`; each adapter gives its catalog listing query. `SqlLiteral` as the only way text that
cannot be a parameter enters a statement.
**Delete.** The seven take-one-more paging loops; the hand-built literals (DuckDB `nextval`, Npgsql stamp comment, SQL
Server and MySQL database names).
**Proof.** `*SourceIntegrationSpec` on SQLite and PostgreSQL; the inspector specs of each suite; `RT`.

## RL6 · `RelationalStore`, statement compiler and slots, on SQLite

**Spec.** Rel 2, 3 (Guarded write, Conditional write, Failure map), 4, 5 (compiler, bulk upsert, guarded write), 8;
data 4, 5, 6; register R8, R51, R52.
**Start here.** `RB`; `src/Koan.Data.Relational/RelationalEntityPlan.cs` (778), `Mapping/RelationalPlanCache.cs`,
`Mapping/RelationalCommandPlanner.cs`; `C/Sqlite/Runtime/SqliteRepository.cs`, `SqliteEntityPlan.cs`,
`SqliteFailureClassifier.cs`; D5's InMemory store for the primitive shape.
**Deliver.** `RelationalStore<TEntity,TKey>` (sealed): `IDataStore` and the data capabilities whose relational
interface the provider has. `RelationalBindingPlan` on the binding (provider references, column set, hydrator) and
`RelationalRoutePlan` on the variant (qualified table, the compiled statements of Rel 8, guards in a bounded memo).
The statement compiler, bulk upsert (rows per statement from the parameter count) and guarded write in both shapes.
SQLite's provider supplies `UpsertShape`, `ReturnShape`, `Bind`/`Read` and its `FailureMap` (1555 and 2067 as codes,
busy and locked as transient). Names come from the binding D5 hands to `Create`. The binding plan reads
`[RowConverter]` (R51) and `[Stored]` with enum codes (R52) from the descriptor: both are folded into it here, as a type
declaration and a member declaration, with their reflective readers (`DataService.cs:138`,
`RelationalRepositoryBase.Schema.cs:232`, `RelationalColumnsMapping.cs:944`, `RelationalStoredCodecs.cs:726`) moved.
**Review.** That fold is a data-layer change: the ledger entry marks those paths for the consultant's review.
**Closes.** R51, R52.
**Delete.** `SqliteRepository`, `SqliteEntityPlan`, `SqliteFailureClassifier`, SQLite's `INSERT OR ABORT` and
`Replace("koan_row.", …)` surgery; `RelationalPlanCache`. `RelationalEntityPlan` keeps only what the six remaining
subclasses read.
**Proof.** SQLite derives `RelationalConformance`, all green, with `AdapterConformance`'s three specs; whole
`T/Sqlite`; `RT`; Web AdapterSurface Sqlite, Identity Sqlite, Jobs Adapter Sqlite, Axes, Cutover, Tenancy,
SoftDelete; `aot-lint` with `tests/Fixtures/AotRelational`; SQLite lines before and after (target ≈480).
**Not here.** Units of work and the connection (RL7).

## RL7 · Connection, units of work and the source node, on SQLite

**Spec.** Rel 2 (`IRelationalConnector`), 5 (transaction driver, read-only session, probe, connection tools), 4
(`IRelationalHoldLock`, `IRelationalSavepoints`), 7; core 5.3, 5.4; data 3, 8; register R18, R22, R26. Needs D9 (the
data source as a full node: route, probe, the data 8 tiers, the provision gate, election's "required").
**Start here.** `C/Sqlite/Runtime/SqliteConnections.cs` (488), `SqliteRoute.cs`, `SqliteOptionsSetup.cs`,
`SqliteHealthContributor.cs`; `src/Koan.Data.Relational/Transactions/`, `Execution/RelationalSession.cs`,
`Ado/RawSql.cs` (fences).
**Deliver.** `IRelationalConnector` (`Open` shared or dedicated, `OnOpen`); the route's holder keeps the normalized
connection string, and SQLite's named in-memory `LocalRoute` lives with the holder's lease. The transaction driver
(unit key, dedicated connection, begin, hold, wait timeout) and the read-only session, once, in the layer; the unit
of work read from the operation context. The driver retries only what it owns (begin, the hold, commit); a transient
failure inside the unit's body reaches the caller classified `Transient`, with `RetrySafe` as the call declares
(ruling). The probe once over the connector, on D9's source node.
**Tiers (ruling).** Reach asks whether the store answers, not whether the database exists. For a file store (SQLite,
DuckDB) reach is the directory; a missing file is found by Validate and created by Provision through the gate.
**Publishes.** SQLite's connector, for SqliteVec: the vector card adopts it (SqliteVec uses `Microsoft.Data.Sqlite`
directly today).
**Delete.** SQLite's driver and session, `SqliteHealthContributor`, the options code that resolves and anchors a path,
`CurrentTransactionUnit`.
**Proof.** `HeldTransaction`, `RawSqlReadOnlyFenceSpec`, `MultiNodeContention`, Identity Sqlite holds; whole
`T/Sqlite`; core conformance on SQLite; SqliteVec suite unchanged.

## RL8 · Npgsql sub-layer and PostgreSQL

**Spec.** Rel 2 (The Npgsql sub-layer), 4, 9 (Sub-layer); core 5.4; register R8, R17, R21, R22, R26, R31.
**Start here.** `NP/NpgsqlRepository.cs` (594), `NpgsqlRepositoryOptions.cs`, `NpgsqlDialect.cs`, `NpgsqlFeatures.cs`,
`PostgresFailureClassifier.cs`; `C/Postgres/` (9 files); `RT/Connectors/NpgsqlWriteCapabilitiesSpec.cs`.
**Deliver.** The sub-layer as Rel 2 states it: implementations a provider delegates to (`NpgsqlDialect`, `NpgsqlDdl`,
the SQLSTATE map with 40001 and 40P01 transient, `= ANY`, `jsonb`, `TRUNCATE`, database creation), optional helpers
(`NpgsqlXmaxOutcome`, `NpgsqlFullText`, `NpgsqlAdvisoryLock`), and the connection tool with one `NpgsqlDataSource` per
route. `PostgresProvider` over them. Discovery folds into the node's probe on D9's source node; the `auto`
configurator goes.
**Tiers (ruling).** The probe connects to the server through the maintenance database, so reach asks only whether
the server answers. A missing database is found by Validate and created by Provision through the gate
(`IRelationalDatabaseCreation`), in tier order; CockroachDB (RL9) and the server stores (RL11 to RL13) follow the same
rule, each probing its own maintenance database or no database.
**Publishes.** The Npgsql connection tool (data source, `OnOpen`, quoting), for PgVector: the vector card adopts it
(PgVector uses `Npgsql` directly today).
**Fix here.** The document filter-convergence failure: `PostgresColumnsFilterConvergenceSpec` and
`PostgresFilterConvergenceSpec` meet in one table, so the result depends on order (ledger, C5b "Seen, not done").
Each spec gets its own container; no expectation changes.
**Delete.** `NpgsqlRepository`, `NpgsqlRepositoryOptions`' three switches, `NpgsqlEntityPlan`, `NpgsqlFeatures`,
`PostgresFailureClassifier`, `PostgresHealthContributor`, `PostgresDiscoveryAdapter`'s probe, the Postgres row of the
probe list (R21).
**Proof.** Whole `T/Postgres`, all green (77/78 today); `RelationalConformance` and core conformance on PostgreSQL;
`RT` sub-layer specs; Web AdapterSurface Postgres; Jobs Adapter Postgres; Cutover CrossProvider; PgVector suite
unchanged. **Merge point** after this card: the layer is proved on two adapters; the fan-out starts.

## RL9 · CockroachDB

**Spec.** Rel 2 (sub-layer table); register R17, R21, R22, R31.
**Start here.** `C/Cockroach/` (10 files), RL8's `PostgresProvider` as the reference.
**Deliver.** `CockroachProvider` over the Npgsql helpers: no hold lock, no `xmax`, no full text; `crdb_internal`
excluded in `Describe`; route form and port. Discovery into the probe; the source a node.
**Delete.** `CockroachHealthContributor`, the driver in `CockroachAdapterFactory.cs`, the `auto` configurator, the
probe-list row.
**Proof.** Whole `T/Cockroach` (full set; 3 shared specs today); core conformance; lines before and after (≈70).

## RL10 · DuckDB

**Spec.** Rel 2, 4 (no hold lock, no savepoints), 12 question 1; register R18.
**Start here.** `C/DuckDb/` (20 files), `DuckDbConnections.cs` (465), `ReadOnlyDuckDbTransaction.cs`,
`DuckDbFailureClassifier.cs`; RL6 and RL7 (SQLite) as the reference.
**Deliver.** `DuckDbProvider` with `json_merge_patch`, sequence identity, engine settings and extension `LOAD` on
`OnOpen`; `LocalRoute`. Hold lock and savepoints absent: the fallbacks and their warnings. The constraint code settled
by measurement (Rel 12 question 1, recommendation (a)), recorded in the ledger.
**Delete.** `DuckDbRepository`, `DuckDbEntityPlan`, `DuckDbFeatures`, `DuckDbHealthContributor`, the driver and session,
the options path code, the "fast" `DELETE FROM` verb.
**Publishes.** DuckDB's connector, read by the analytics engine and projection sink (`DuckDbAnalyticsEngine.cs`,
`DuckDbAnalyticsProjectionSink.cs`, 698 lines), which stay in the package and are otherwise unchanged: they are not a
data-adapter part (Rel 2).
**Proof.** Whole `T/DuckDb`; Analytics suite; lines (≈370 plus the sink).

## RL11 · SQL Server

**Spec.** Rel 2, 3 (Guarded write: update-then-insert), 4 (`IRelationalFastCount`); register R17, R21, R22, R31.
**Start here.** `C/SqlServer/` (19 files); the `THROW 50001` batch in `SqlServerRepository.cs`; the driver in
`SqlServerAdapterFactory.cs`.
**Deliver.** `SqlServerProvider`: `OUTPUT INSERTED`, `JSON_MODIFY`, `OPENJSON` set binding, `sp_getapplock`, BIN2 key
collation, partition-stats estimate, 1205 transient.
**Delete.** `SqlServerRepository`, `SqlServerRepositoryOptions`, `SqlServerEntityPlan`, `SqlServerFeatures`,
`SqlServerFailureClassifier`'s message use, `SqlServerHealthContributor`, the driver, the `THROW 50001` batch.
**Proof.** Whole `T/SqlServer`; Web AdapterSurface SqlServer; Jobs Adapter SqlServer; lines (≈430).

## RL12 · MySQL

**Spec.** Rel 2, 3 (Guarded write, Conditional write: found rows); register R17, R21, R22, R31, R55.
**Start here.** `C/MySql/` (22 files), `MySqlTransactionDriver.cs`, `MySqlConnectionStrings.cs` (`UseAffectedRows`),
`MySqlLexical.cs`.
**Deliver.** `MySqlProvider`: `ON DUPLICATE KEY`, `LAST_INSERT_ID`, `GET_LOCK`, the generated lexical column and its
query sanitizer, `utf8mb4_bin`, 1213 transient; the connector sets found rows.
**Delete.** `MySqlRepository`, `MySqlRepositoryOptions`, `MySqlEntityPlan`, `MySqlFeatures`, `MySqlTransactionDriver`,
`MySqlHealthContributor`, `UpsertScoped`.
**Proof.** Whole `T/MySql`; lines (≈420).

## RL13 · Firebird

**Spec.** Rel 2, 4 (`IRelationalJsonPaths` with `MaxDepth = 1`), 7 (Compose); register R17, R21, R22, R31, R57.
**Start here.** `C/Firebird/` (21 files), `FirebirdTransactionDriver.cs`, `FirebirdDdlExecutor.cs`;
`T/Firebird/Specs/Columns/FirebirdColumnsBrownfieldSpec.cs:20`, `Specs/FirebirdLegacyMappingSpec.cs:17`.
**Deliver.** `FirebirdProvider`: `UPDATE OR INSERT … MATCHING`, `ROWS`, `RDB$*` describe, one-segment shadow columns
as its `IRelationalJsonPaths.Read`, `CreateDatabase`, ISC codes.
**Fix here (R57).** The F2 collection refusal, the compact legacy-map test and the table-in-use lock that leaks into
the next tests: diagnose first (the dedicated connection's disposal and the orchestrator's one write lock per database
are the likely owners) and record the cause.
**Delete.** `FirebirdRepository`, `FirebirdRepositoryOptions`, `FirebirdEntityPlan`, `FirebirdFeatures`,
`FirebirdTransactionDriver`, `FirebirdHealthContributor`, `UpsertScoped`.
**Proof.** Whole `T/Firebird`, all green (23/27 today; R57 closes); lines (≈380).

## RL14 · Close: the old base and contracts deleted

**Spec.** Rel 10.
**Start here.** Readers of `RB`, `IRelationalDdlExecutor`, `RelationalEntityPlan`, `IRelationalTransactionDriver`'s
adapter implementations, `RT/Columns/ColumnsSpecSupport.cs`, `RelationalEntityPlanAotSourceSpec.cs`.
**Deliver.** The relational users of the legacy repository path at zero, recorded in the bridge row.
**Delete.** `RelationalRepositoryBase` and its partials, `RelationalEntityPlan`, `IRelationalDdlExecutor`, whatever of
Rel 10 a card left; the unused `Koan.Data.Relational` reference in `Koan.Data.Analytics.csproj`.
**Proof.** Build; aot-lint; `RT`; every relational suite; relational lines against Rel 2's targets in the ledger; the
register rows R8 (relational classifiers), R17, R21, R22, R26 and R31 closed for this family.
**Merge point** after this card.

## RL15 · Relational mapping measured and cut to what only it states

**Spec.** Rel 8 (`RelationalBindingPlan`); data 2 (the member table); register row (new, from this card).
**Start here.** `src/Koan.Data.Relational/Mapping/RelationalColumnsMapping.cs` (1,283),
`RelationalStoredCodecs.cs` (1,135), `RelationalColumnCodecs.cs`, `RelationalColumnNames.cs`; their readers after RL14,
which must be the binding plan alone.
**Deliver.** A measurement first: for each part of the two files, whether the descriptor, the member table or the
binding plan already states it (identity, column names, flags, expiry, converters and stored codes after RL6, the
Columns layout, legacy and external maps). Delete what is restated; keep what only the mapping states, as the binding
plan's column source.
**Record.** Lines before and after, and for each kept part the reason. If the measurement finds nothing that can go,
the card closes with that evidence and no code change.
**Proof.** `RT` (columns, ownership, codec specs); brownfield and legacy-map specs on SQLite, PostgreSQL and Firebird;
aot-lint with `tests/Fixtures/AotRelational`.
**Merge point** after this card.
