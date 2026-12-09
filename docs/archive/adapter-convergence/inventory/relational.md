---
type: ASSESSMENT
domain: data
title: "Adapter inventory: relational family"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: merged answers of eight read-only worker reports (raw/relational-*.md) for the seven relational adapters
    and the Npgsql sub-layer; three rows per report checked against source; facts only, candidates are not decisions
---

# Adapter inventory: relational family

Method: [README](README.md). Raw reports: `raw/relational-{sqlite,duckdb,npgsql,postgres,cockroach,sqlserver,mysql,firebird}.md`.
Decision this feeds: [ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md).

Abbreviations in cells: **RRB** = `RelationalRepositoryBase` (`src/Koan.Data.Relational/Execution`),
**NR** = the Npgsql sub-layer (`src/Koan.Data.Relational.Npgsql`), **Orch** = `RelationalSchemaOrchestrator`.
Adapter paths are relative to `src/Connectors/Data/<Adapter>/` unless they start with `src/`.

| Column | Directory | `.cs` lines | Chain |
|---|---|---|---|
| SQLite | `src/Connectors/Data/Sqlite` | 3,018 | data → relational → SQLite |
| DuckDB | `src/Connectors/Data/DuckDb` | 3,583 (≈700 analytics sink) | data → relational → DuckDB |
| Npgsql | `src/Koan.Data.Relational.Npgsql` | 1,689 | sub-layer |
| PG | `src/Connectors/Data/Postgres` | 758 | data → relational → Npgsql → PostgreSQL |
| CRDB | `src/Connectors/Data/Cockroach` | 671 | data → relational → Npgsql → CockroachDB |
| MSSQL | `src/Connectors/Data/SqlServer` | 1,965 | data → relational → SQL Server |
| MySQL | `src/Connectors/Data/MySql` | 2,387 | data → relational → MySQL |
| FB | `src/Connectors/Data/Firebird` | 2,085 | data → relational → Firebird |

## Layer today

What the relational layer already offers (signature level; `src/Koan.Data.Relational*`).

**Abstractions** (`src/Koan.Data.Relational.Abstractions`)

| Type | Path | One line |
|---|---|---|
| `ILinqSqlDialect` | `Linq/ILinqSqlDialect.cs` | `QuoteIdent`, `EscapeLike`, `Parameter`, JSON-array contains/length/element-like, `MemberOf`, `StringMatch`; limits `MaximumInListMembers`, `MaximumParameters`, `PrefersSetParameters` |
| `IRelationalMappingDialect` | `Mapping/IRelationalMappingDialect.cs` | extends the above with `Read(PhysicalPath, shape, type)`, `DocumentOperand/Comparand`, `ForeignValues` |
| `RelationalCommandPlan`, `RelationalPathBinding`, `RelationalValue`, `RelationalForeignValueRules` | `Mapping/` | planned write commands and their value bindings |
| `IRelationalDdlExecutor` | `Orchestration/IRelationalDdlExecutor.cs` | `Describe`, `DescribeCatalog`, `Create`, `AddColumn`, `CreateIndex`, `ColumnMatches` (adapter supplies the DDL) |
| `IRelationalStoreFeatures` | `Orchestration/IRelationalStoreFeatures.cs` | eight `Supports*` booleans + `CanIndexKey(Type)` |
| `RelationalTableDefinition/ColumnDefinition/IndexDefinition/IndexPart/LexicalDefinition/TableShape/ColumnState/IndexState` | `Orchestration/` | schema model the orchestrator hands the executor |
| `RelationalDdlPolicy`, `RelationalSchemaPolicy`, `RelationalSchemaMatchingMode`, `RelationalTableOwnership`, `RelationalStorageShape`, `RelationalColumnFamily` | `Orchestration/` | policy enums/records |

**Implementation** (`src/Koan.Data.Relational`)

| Type | Path | One line |
|---|---|---|
| `RelationalRepositoryBase<TEntity,TKey>` | `Execution/RelationalRepositoryBase*.cs` (≈2,250 over 7 partials) | owns Get/GetMany/Query/Count/Upsert(Many)/Delete(Many/All)/ReplaceIf/DeleteIf/Insert/batch/lexical/aggregates/analytics; implements 15 repository interfaces incl. `IDescribesCapabilities`; abstract `ProviderName`, `Describe`, `CreateEntityPlan`, `Provision`, `ValidateSchema`, `OpenConnection`, `UpsertCore`, `BuildUpdateSet` |
| `IRelationalRepositoryDialect` | `Execution/IRelationalRepositoryDialect.cs` | defaulted spelling: parameter prefix, row alias, `CountExpression`, `FastClearVerb`, savepoint SQL, `MaximumIdentityTerms`, `LimitOne`, `PageClause`, `FormatOrderTerm`, identity-set binding, `ValidateRawRead` |
| `IRelationalFullTextDialect` | `Execution/IRelationalFullTextDialect.cs` | lexical search SQL, `HasNativeSnippet`, `ShouldRetry` |
| `RelationalFeatures.Describe` | `Execution/RelationalFeatures.cs` | common capability list helper |
| `RelationalSession`, `RelationalOperationTransaction` | `Execution/RelationalSession.cs` | connection + transaction carried per call |
| `RelationalTransactionHub`, `IRelationalTransactionDriver` | `Transactions/` | ambient atomic/held units; adapter driver opens dedicated connection, begins, takes the hold lock |
| `RelationalEntityPlan<TEntity,TKey[,TDialect]>` | `RelationalEntityPlan.cs` (766) | compiled select/hydrate/filter/managed path; virtual `Project`, `EncodeScalar`, `ReadColumnValue`, `Hydrate` |
| `SqlFilterTranslator`, `RelationalFilterSupport.Default` | `Linq/` | predicate → SQL walk over the dialect |
| `RelationalCommandPlanner`, `RelationalPlanCache`, `RelationalPlanGuard` | `Mapping/` | write command plans, bounded plan cache |
| `RelationalJsonPath.Text/Literal/SqlLiteral` | `Mapping/RelationalJsonPath.cs` | JSON path and key escaping (DATA-0187) |
| `RelationalManagedMapping`, `RelationalMappingReads`, `RelationalDocumentText`, `RelationalEnumOrder`, `RelationalCollectionOrder`, `RelationalStructuredValueCodec` | `Mapping/`, root | managed fields, reads, document text, enum/collection order, structured values |
| internal codecs (`RelationalColumnCodecs`, `RelationalStoredCodecs`, `RelationalColumnsMapping`, `RelationalColumnNames`, `RelationalRowTransform`) | `Mapping/` | ≈3,300 lines of column/stored-value mapping |
| `IRelationalSchemaOrchestrator` / `RelationalSchemaOrchestrator` | `Orchestration/` (602) | ensure-created, validate, findings; composes scoped index names |
| `RelationalIndexNames.Name` | `Orchestration/RelationalIndexNames.cs` | derived/declared index names, partition hash, byte limit |
| `RelationalDdlGate.Magic/Allowed/MayCreate` | `Orchestration/RelationalDdlGate.cs` | production DDL gate via `KoanEnv.Gate` |
| `SchemaMismatchException`, `RelationalSchemaFinding/Plan/Validation` | `Orchestration/` | schema outcome types |
| `AdoCommands`, `RawSql`, `SqlParameters`, `SqlArrayParameter` | `Ado/` | ADO helpers; raw-read fences (`RequireSingleStatement`, `RequireReadOnlyBatchFence`, `RequireBalancedParentheses`) |
| `RelationalSourceIntegration`, `RelationalNeutralReader`, `RelationalContainerReference` | `SourceIntegration/` | source read lanes and neutral sampling |
| `RelationalModule`, `RelationalFacts` | `Initialization/`, `Infrastructure/` | module and facts |

## Matrix

Code only; the note and `path:line` are in each raw report. Cells marked † were `UNSURE` in the worker report
and are filled here from the base-class or sub-layer evidence named under Confidence.

### A. Shape

| Q | SQLite | DuckDB | Npgsql | PG | CRDB | MSSQL | MySQL | FB |
|---|---|---|---|---|---|---|---|---|
| A1 largest own types | OWN(590 repo, 518 ddl, 488 conn) | OWN(860 ddl, 698 sink, 517 repo, 465 conn) | OWN(597 repo, 354 ddl, 195 dialect) | OWN(279 factory, 142 inspector) | OWN(241 factory, 139 inspector) | OWN(424 repo, 267 ddl, 249 factory) | OWN(628 ddl, 498 repo, 209 factory) | OWN(551 ddl, 494 repo, 153 factory) |
| A2 repository base | SHARED(RRB) 19 overrides | SHARED(RRB) 19 overrides | SHARED(RRB) 16 overrides | SHARED(NR) constructed | SHARED(NR) constructed | SHARED(RRB) 15 overrides | SHARED(RRB) 17 overrides | SHARED(RRB) 14 overrides |
| A2 factory base | none | none | — | none | none | none | none | none |
| A3 capability interfaces | MIX: RRB's 15 + `IMutationOutcomeRepository` | SHARED(RRB) | SHARED(RRB) + `IMutationOutcomeRepository` | SHARED(NR) | SHARED(NR) | SHARED(RRB) | SHARED(RRB) | SHARED(RRB) |
| A4 by value | OWN(≈55) | OWN(≈55) | OWN(60) | OWN(≈40) + `NpgsqlFeatures.Declare` | OWN(≈40) + `NpgsqlFeatures.Declare` | OWN(≈55) | OWN(≈50) | OWN(≈50) |

### B. Writes

| Q | SQLite | DuckDB | Npgsql | PG | CRDB | MSSQL | MySQL | FB |
|---|---|---|---|---|---|---|---|---|
| B1 save one | MIX native `ON CONFLICT DO UPDATE` | OWN(60) native `ON CONFLICT` | OWN(26) native `ON CONFLICT`; xmax outcome | SHARED(NR) | SHARED(NR), xmax off | OWN(45) `UPDATE`; `INSERT` on 0 rows; retry on 2627 | OWN(40) `ON DUPLICATE KEY`; scoped = UPDATE+exists+INSERT | OWN(100) `UPDATE OR INSERT … MATCHING`; scoped = UPDATE+exists |
| B2 insert-only dup | OWN(35) Conflict, matches message | OWN(30) Conflict via DO NOTHING + exists | OWN(40) Conflict via DO NOTHING | SHARED(NR) | SHARED(NR)† | OWN(55) Conflict on 2627 + exists | OWN(41) Conflict on 1062 | OWN(49) Conflict on dup code + re-read |
| B3 save many | MIX multi-row VALUES, chunk min(4096, 30000/params) | MIX same shape and arithmetic | SHARED(RRB)† | SHARED(NR) | SHARED(NR)† | SHARED(RRB)† | SHARED(RRB)† | SHARED(RRB)† |
| B4 delete one/many | SHARED(RRB) | SHARED(RRB) | SHARED(RRB)† | SHARED(NR) | SHARED(NR) | SHARED(RRB)† | SHARED(RRB)† | SHARED(RRB) |
| B4 delete by predicate | SHARED(RRB) | MIX `Replace("koan_row.")` | SHARED(RRB)† | SHARED(NR) | SHARED(NR) | SHARED(RRB)† | SHARED(RRB)† | SHARED(RRB)† |
| B4 fast clear verb | `DELETE FROM` | `DELETE FROM` | `TRUNCATE TABLE` | SHARED(NR) | SHARED(NR) | `TRUNCATE TABLE` | `TRUNCATE TABLE` | `DELETE FROM` |
| B5 conditional write | MIX row alias | SHARED(RRB)† | MIX managed WHERE | SHARED(NR) | SHARED(NR)† | MIX | MIX, off when `UseAffectedRows` | SHARED(RRB)† |
| B6 transactions | MIX hub + `BEGIN IMMEDIATE` driver | MIX hub + driver, no hold lock, no savepoints | MIX hub + savepoint fence | MIX hub + advisory-lock driver (75) | MIX hub + driver (51), held = NotSupported | MIX hub + `sp_getapplock` driver (76) | MIX hub + `GET_LOCK` driver (94) | MIX hub + driver (60) |
| B7 key generation | MIX rowid `AUTOINCREMENT` | MIX `CREATE SEQUENCE` + nextval | MIX `GENERATED BY DEFAULT AS IDENTITY` | SHARED(NR) | SHARED(NR)† | OWN(10) `IDENTITY(1,1)` | OWN(10) `AUTO_INCREMENT` | OWN(15) `GENERATED BY DEFAULT AS IDENTITY` |
| B8 TTL | ABSENT | ABSENT | ABSENT | N/A (worker) | ABSENT | ABSENT | ABSENT | ABSENT |

### C. Reads

| Q | SQLite | DuckDB | Npgsql | PG | CRDB | MSSQL | MySQL | FB |
|---|---|---|---|---|---|---|---|---|
| C1 get / id sets | MIX 500 terms or `json_each` | SHARED(RRB), 4096 terms | MIX 30,000 terms, `= ANY` | SHARED(NR) | SHARED(NR)† | MIX `OPENJSON` set | SHARED(RRB)†, 10,000 terms | MIX 1,000 terms |
| C2 filter translation | SHARED(RRB/plan) + dialect hooks | MIX | MIX; set translators return null → fallback | SHARED(NR) | SHARED(NR)† | OWN(≈80) hooks; unknown string op throws | MIX | MIX; scalar-only, deep path throws |
| C3 filter meaning | MIX ordinal, `instr`/`substr` | SHARED(RRB)† | MIX `LIKE` case-sensitive, `COLLATE "C"` | SHARED(NR) | SHARED(NR)† | OWN(3) column collation; JSON LIKE BIN2; null meaning RRB† | SHARED(RRB)†; JSON_SEARCH binary | SHARED(RRB)†; `IgnoreCase=false` |
| C4 sort | SHARED(RRB)† | MIX `NULLS FIRST/LAST` | MIX `NULLS FIRST/LAST` | SHARED(NR) | SHARED(NR)† | MIX engine default nulls; JSON-array order own | MIX | OWN(2) `NULLS FIRST/LAST` |
| C5 paging | SHARED(RRB)† `LIMIT/OFFSET` default | SHARED(RRB)† | SHARED(RRB)† | SHARED(NR) | SHARED(NR)† | MIX `OFFSET/FETCH` | SHARED(RRB)† | OWN(1) `ROWS a TO b` |
| C6 streaming | not in RRB † | not in RRB † | not in RRB † | not in RRB | not in RRB † | not in RRB † | not in RRB † | ABSENT |
| C7 count/exists/agg | SHARED(RRB)† + FTS count | SHARED(RRB)† | MIX own Exists | SHARED(NR) | SHARED(NR)† | OWN(15) `dm_db_partition_stats` fast count, `TOP (1)` exists | MIX own Exists `FOR UPDATE` | SHARED(RRB)† |
| C8 projection | MIX `json_extract` | SHARED(RRB)† | OWN(3) `::text` | SHARED(NR) | SHARED(NR)† | SHARED(RRB)† | SHARED(RRB)† | SHARED(RRB)† |
| C9 raw query | MIX `PRAGMA query_only` | MIX `BEGIN TRANSACTION READ ONLY` | MIX `SET TRANSACTION READ ONLY` + savepoint | MIX | SHARED(RelationalSourceIntegration) | MIX savepoint session (≈80) | MIX savepoint session (≈75) | MIX savepoint session (≈52) |
| C10 lexical search | MIX FTS5 | ABSENT | OWN(24) tsvector | SHARED(NR) | ABSENT | ABSENT (LIKE only) | OWN(200) FULLTEXT | ABSENT |

### D. Names and text

| Q | SQLite | DuckDB | Npgsql | PG | CRDB | MSSQL | MySQL | FB |
|---|---|---|---|---|---|---|---|---|
| D1 storage name | SHARED(`INamingProvider`) | MIX | MIX | MIX | SHARED | MIX | MIX | MIX |
| D2 index names | SHARED(`RelationalIndexNames`) | from Orch (`index.Name`) | MIX `RelationalIndexNames` + own 63-byte cut + collision claim | SHARED(NR) | SHARED(NR) | from Orch (`index.Name`) | MIX `IdentifierComposer` direct | MIX `IdentifierComposer` direct |
| D2 other names | OWN FTS `__koan_lexical`, `_ai/_au/_ad` | OWN `koan_seq_<t>_<c>`, `mat_`/`stg_` | OWN `LX_<table>` | — | — | — | OWN `LX_<table>` | — |
| D3 quoting | OWN(2) `"` | OWN(2) `"` ×2 copies | OWN(1) `"` ×2 copies | OWN(3) inspector | OWN(3) inspector | OWN(1) `[ ]` | OWN(1) backtick | OWN(2) `"` |
| D4 literals in text | MIX ints, PRAGMAs, tokenizer | OWN sequence name in `nextval('…')` unescaped | OWN regconfig, stamp comment | OWN `lock_timeout` int | OWN | OWN DDL literals, db name | OWN JSON path, comment, db name | OWN ints in `ROWS` |
| D5 JSON path | SHARED(`RelationalJsonPath.Literal`) | SHARED(`Literal`, `SqlLiteral`) | MIX own segment quoting + `SqlLiteral` | SHARED(NR) | SHARED(NR)† | SHARED(`Literal`) | SHARED(`Literal`, backslash) | MIX one-segment shadow columns |
| D6 surgery on finished SQL | OWN(40) | OWN (splice, `Replace`, ≈370 tokenizer) | OWN(3) | OWN(1) | ABSENT | OWN(6) `IndexOf(" VALUES")` | OWN(2) | OWN(3) |

### E. Schema and lifecycle

| Q | SQLite | DuckDB | Npgsql | PG | CRDB | MSSQL | MySQL | FB |
|---|---|---|---|---|---|---|---|---|
| E1 provisioning | MIX `Schema.EnsureCreated` + own DDL | MIX | MIX + create database | MIX store marker | SHARED(NR) | MIX + create database | MIX + create database | MIX + create database (≈280) |
| E2 indexes | OWN(60) drift → drop+create | OWN(80) drift → drop+create | OWN(50) verify, throw | SHARED(NR) | SHARED(NR)† | OWN(13) `IF NOT EXISTS` | OWN(64) mismatch throws | OWN(≈100) no drop, mismatch throws |
| E3 validate existing | MIX; `Describe` returns null types | MIX; types null | MIX; presence-only describe | MIX | SHARED(NR) | MIX; presence-only describe | MIX; type+charset+collation compared | MIX; columns+key only |
| E4 health | MIX base + `SELECT 1`, journal mode | MIX base + `SELECT 1` | — | MIX base + `SELECT 1` | MIX base + `SELECT 1` | MIX base + `SELECT 1` | MIX base + `SELECT 1` | MIX base + `SELECT 1 FROM RDB$DATABASE` |
| E5 caches | OWN keepers (256), 2 unbounded sets | OWN keepers (256), sink set unbounded | OWN per-executor claim dict | ABSENT | ABSENT | ABSENT | MIX | ABSENT; static process-wide DDL semaphore |
| E6 connections | MIX pooled; PRAGMAs per open | OWN no pool, engine per path | OWN new per op | OWN; held unpooled | OWN; atomic unpooled | OWN; held unpooled | OWN; tx unpooled | OWN; tx unpooled |

### F. Cross-cutting

| Q | SQLite | DuckDB | Npgsql | PG | CRDB | MSSQL | MySQL | FB |
|---|---|---|---|---|---|---|---|---|
| F1 reads ambient scope | MIX partition, managed scope | MIX partition, managed scope | MIX partition | OWN(25) route only | MIX route only | MIX finished `DataScopePlan`; route (8) | MIX managed scope | MIX managed scope |
| F2 managed fields | MIX native guard | MIX native guard | MIX native guard | SHARED(NR)† | SHARED(NR)† | ABSENT (RRB guard used in T-SQL) | MIX update+exists | MIX update+exists |
| F3 serialization | MIX own JSON-array writer | MIX | SHARED(plan JSON)† | SHARED(NR)† | SHARED(NR)† | OWN(32) `Utf8JsonWriter` set | SHARED(plan JSON) | SHARED |
| F4 failure mapping | OWN(45) codes + message suffix | OWN(15) any `Constraint` error | OWN(29) SQLSTATE 23505 | SHARED(NR) | MIX NR + 3D000 | OWN(73) 1205/2601/2627 | OWN(24) 1062 | OWN(25) two codes |
| F5 options / auto | MIX `auto` → file | MIX `auto` → file | (options record) | MIX discovery, `auto` rejected | MIX discovery, `auto` rejected | OWN(46) discovery | MIX discovery, `auto` rejected | MIX discovery, `auto` rejected |
| F6 logs/facts | MIX redacted | OWN redacted | ABSENT | OWN(4) | OWN(5) | OWN(4) | MIX | OWN(3) |
| F7 env reads | ABSENT | ABSENT | ABSENT | ABSENT | OWN(1) `OrchestrationMode` | ABSENT | `OrchestrationMode` | `OrchestrationMode` |

## Same question, different meaning

Rows where two adapters behave differently, not just spell differently.

1. **Upsert under a managed-field scope.** SQLite, DuckDB and Npgsql put the guard in one native statement
   (`Sqlite/Runtime/SqliteRepository.cs:505`, `DuckDb/Runtime/DuckDbRepository.cs:427`,
   `src/Koan.Data.Relational.Npgsql/NpgsqlRepository.cs:440`). MySQL and Firebird run UPDATE, then an existence
   check, then INSERT (`MySql/Runtime/MySqlRepository.cs:346`, `Firebird/Runtime/FirebirdRepository.cs:304`).
   SQL Server does it in one T-SQL batch with `THROW 50001` (`SqlServer/Runtime/SqlServerRepository.cs:267`).
   Atomicity under concurrency differs.
2. **Unique-conflict classification.** DuckDB maps every `ErrorType.Constraint` (not only unique) to
   `UniqueValueConflictException` (`DuckDb/Runtime/DuckDbFailureClassifier.cs:16`). SQLite insert-only matches
   code 1555 **and** a message suffix (`Sqlite/Runtime/SqliteRepository.cs:367-375`). Npgsql, MySQL, SQL Server
   and Firebird match codes only (`src/Koan.Data.Relational.Npgsql/PostgresFailureClassifier.cs:15`,
   `MySql/Runtime/MySqlFailureClassifier.cs:13`, `SqlServer/Runtime/SqlServerFailureClassifier.cs:17-23`,
   `Firebird/Runtime/FirebirdFailureClassifier.cs:13`). SQL Server also classifies deadlock 1205; no other does.
3. **Index names.** SQLite and Npgsql call `RelationalIndexNames.Name` (partition hash for declared names, byte
   limit) (`Sqlite/Runtime/SqliteDdlExecutor.cs:291`, `src/Koan.Data.Relational.Npgsql/Runtime/NpgsqlIndexNames.cs:30`).
   MySQL and Firebird call `IdentifierComposer.Compose(index.Name, [], …)` with no partition qualifier
   (`MySql/Runtime/MySqlDdlExecutor.cs:55`, `Firebird/Runtime/FirebirdDdlExecutor.cs:78`). DuckDB and SQL Server
   use `index.Name` as received, no byte fit (`DuckDb/Runtime/DuckDbDdlExecutor.cs:277-356`,
   `SqlServer/Runtime/SqlServerDdlExecutor.cs:187`). A declared index name on a partition table differs by store.
4. **Index drift.** SQLite and DuckDB drop and recreate (`Sqlite/Runtime/SqliteDdlExecutor.cs:311`,
   `DuckDb/Runtime/DuckDbDdlExecutor.cs:277-356`); Npgsql, MySQL and Firebird verify and throw
   (`src/Koan.Data.Relational.Npgsql/Runtime/NpgsqlIndexNames.cs:73-97`, `MySql/Runtime/MySqlDdlExecutor.cs:369-378`,
   `Firebird/Runtime/FirebirdDdlExecutor.cs:469-482`); SQL Server creates `IF NOT EXISTS` by name and does not compare
   (`SqlServer/Runtime/SqlServerDdlExecutor.cs:187`).
5. **Existing-column validation.** MySQL compares type, charset, collation and stamp
   (`MySql/Runtime/MySqlDdlExecutor.cs:276`); SQLite and DuckDB `Describe` return null types
   (`Sqlite/Runtime/SqliteDdlExecutor.cs:76-78`, `DuckDb/Runtime/DuckDbDdlExecutor.cs:113`); Npgsql and SQL Server
   are presence-only (`src/Koan.Data.Relational.Npgsql/Runtime/NpgsqlDdlExecutor.cs:70-72`,
   `SqlServer/Runtime/SqlServerDdlExecutor.cs:24-61`); Firebird reads columns and key without comparing definitions.
6. **Fast clear.** `TRUNCATE TABLE` on Npgsql, MySQL, SQL Server; `DELETE FROM` on SQLite, DuckDB, Firebird
   (`IRelationalRepositoryDialect.FastClearVerb`). TRUNCATE skips triggers (SQLite's FTS triggers are not in this
   set) and is non-transactional on MySQL. `RRB.DeleteAll` always uses `DELETE FROM`
   (`src/Koan.Data.Relational/Execution/RelationalRepositoryBase.cs:262`).
7. **Conditional write availability.** MySQL turns `ReplaceIf` off when `UseAffectedRows` is true
   (`MySql/Runtime/MySqlRepository.cs:42,50`, `MySql/Runtime/MySqlFeatures.cs:37`); all others always on.
8. **Held transactions.** PostgreSQL holds an advisory lock with `lock_timeout`
   (`Postgres/PostgresAdapterFactory.cs:290`); MySQL `GET_LOCK`; SQL Server `sp_getapplock`; SQLite `BEGIN IMMEDIATE`;
   DuckDB returns no lock and ignores the wait timeout (`DuckDb/Runtime/DuckDbConnections.cs:408-420`); CockroachDB
   throws `NotSupportedException` (`Cockroach/CockroachAdapterFactory.cs:228`).
9. **Identity-set size.** `MaximumIdentityTerms`: SQLite 500, Firebird 1,000, DuckDB 4,096, MySQL 10,000, Npgsql
   30,000; SQL Server binds one `OPENJSON` parameter, SQLite `json_each` when possible
   (`Sqlite/Infrastructure/Constants.cs:14`, `DuckDb/Infrastructure/Constants.cs:11`,
   `src/Koan.Data.Relational.Npgsql/NpgsqlRepository.cs:27`). Filter `MaximumSetMembers`: 30,000 (SQLite, DuckDB),
   10,000 (MySQL), `MaximumParameters - 100` (SQL Server), 1,000 (Firebird), layer default (Npgsql).
10. **Filter reach.** Firebird declares scalar-only filters, no nested paths, and throws on a deeper path
    (`Firebird/Runtime/FirebirdFeatures.cs:38`, `Firebird/Runtime/FirebirdDialect.cs:36`); the others push JSON paths
    down. Npgsql's set translators return null to fall back (`src/Koan.Data.Relational.Npgsql/Runtime/NpgsqlDialect.cs:88`);
    SQL Server throws on an unknown string operator (`SqlServer/Runtime/SqlServerDialect.cs:135`).
11. **Case sensitivity of string match.** SQLite ordinal via `instr`/`substr` (`Sqlite/Runtime/SqliteDialect.cs:130`);
    Npgsql `LIKE` (case-sensitive) and `COLLATE "C"` for dates; SQL Server follows the column collation for scalars
    and BIN2 only inside JSON arrays (`SqlServer/Runtime/SqlServerDialect.cs:137,145`); text keys are
    `nvarchar(450) COLLATE Latin1_General_BIN2`. MySQL keys `utf8mb4_bin`. Scalar `Contains` on SQL Server can be
    case-insensitive where the other stores are not.
12. **Savepoints.** DuckDB `SupportsSavepoints = false` (`DuckDb/Runtime/DuckDbRepository.cs:494`); all others use
    savepoints for the read-only fence inside a held unit.
13. **Default table naming style.** `FullNamespace` on SQLite, DuckDB, SQL Server; `HashedNamespace` on PostgreSQL,
    CockroachDB, MySQL, Firebird (`<Adapter>Options.cs:13-14`). The same entity gets a different table name per store.
14. **Missing database.** Npgsql, MySQL, SQL Server and Firebird create it on first use
    (`src/Koan.Data.Relational.Npgsql/NpgsqlRepository.cs:491-525`, `MySql/Runtime/MySqlRepository.cs:436-454`,
    `SqlServer/Runtime/SqlServerRepository.cs:402-423`, `Firebird/Runtime/FirebirdDdlExecutor.cs:114`); Firebird's
    health probe treats it as a fault while its discovery treats it as healthy
    (`Firebird/FirebirdHealthContributor.cs:26-34`, `Firebird/Discovery/FirebirdDiscoveryAdapter.cs:57-62`).
15. **Null ordering** is the same everywhere (ascending nulls first), but three adapters spell it
    (`NULLS FIRST/LAST`: Npgsql, DuckDB, Firebird) and three rely on the engine default; listed for the spec, not a defect.

## Offered and not used

| Shared tool | Used by | Written again by |
|---|---|---|
| `RelationalIndexNames.Name` | SQLite, Npgsql (PG, CRDB) | MySQL, Firebird (direct `IdentifierComposer`); DuckDB, SQL Server take `index.Name` raw |
| `RelationalJsonPath.Literal/SqlLiteral` | SQLite, DuckDB, SQL Server, MySQL, Npgsql (partly) | Npgsql own segment quoting (`NpgsqlDialect.cs:165-173`); Firebird one-segment shadow columns |
| `RelationalTransactionHub` + `IRelationalTransactionDriver` | all | each driver re-implements: unit key, dedicated unpooled connection, begin, hold lock, timeout (51–94 lines each) |
| `RawSql` read fences | DuckDB, Npgsql, MySQL, Firebird, SQL Server, SQLite | the read-only session around them is own in each: savepoint join or owned read-only transaction (45–80 lines each) |
| `RRB.UpsertManyCore` (default loop) | Npgsql, SQL Server, MySQL, Firebird | SQLite and DuckDB override with identical chunk arithmetic and multi-row statement splicing |
| `RRB.CreateSchemaMismatchException` / orchestrator validation | all | SQLite, DuckDB, Firebird add own "database unreachable" handling three times per executor |
| `DataAdapterHealthContributorBase` | all | each writes the same `SELECT 1` probe, and repeats it in factory `Probe` and discovery (MySQL ×3, DuckDB ×3) |
| `AdapterOptionsConfigurator` + `ServiceDiscoveryAdapterBase` | PG, CRDB, MSSQL, MySQL, FB | each writes the discover-or-`auto` fallback and URI normalisation (≈40–60 lines) |
| Inspector container listing | — (no shared one) | every adapter pages containers with take+1 and an offset continuation (22–28 lines each) |
| `IRelationalRepositoryDialect.QuoteIdent` equivalent | dialect | second copies: DuckDB sink, Npgsql repository, PG and CRDB inspectors |

## Irreducible per adapter

The merged G1: what a thin adapter for that store would still contain.

- **SQLite**: `ON CONFLICT` and `INSERT OR ABORT … RETURNING`; `json_set/json_extract/json_each`; PRAGMAs
  (`query_only`, `table_xinfo`, `journal_mode`, `busy_timeout`); `BEGIN IMMEDIATE`; rowid `AUTOINCREMENT`; affinity
  type map; FTS5 external content, triggers, `bm25`, `snippet`; shared in-memory keeper; error codes 1555/2067.
- **DuckDB**: `ON CONFLICT`, `json_merge_patch`; `CREATE SEQUENCE`/`nextval`; `duckdb_indexes()`/`duckdb_constraints()`;
  type map; `BEGIN TRANSACTION READ ONLY`; `ErrorType.Constraint`; BLOB and `TimestampTz` reads; engine settings and
  extension `LOAD`; Appender and `COPY … PARQUET` (analytics sink).
- **Npgsql**: `ON CONFLICT`, `xmax`; `jsonb` cast/merge, `#>`/`#>>`; `= ANY(@ids)`; `NULLS FIRST/LAST`;
  `pg_indexes`/`pg_attribute` catalog; `GENERATED … STORED tsvector` + GIN; `ts_rank_cd`, `ts_headline`,
  `websearch_to_tsquery`; SQLSTATE 23505/3D000/42P04; `CREATE DATABASE`; advisory-lock proof; marker table.
- **PostgreSQL**: advisory lock key and `lock_timeout`; `information_schema.tables` listing; `postgres://` URI, port
  5432; container image; 63-byte limit.
- **CockroachDB**: `crdb_internal` exclusion; held transactions unsupported; xmax off; `cockroach://` URI, port 26257;
  container image; 63-byte limit.
- **SQL Server**: UPDATE-then-INSERT with `TRY/CATCH` 2627; `OUTPUT INSERTED`; `JSON_MODIFY`/`OPENJSON WITH`;
  `TRY_CONVERT`; `sp_getapplock`; `sys.*` catalog; `IDENTITY(1,1)`, NONCLUSTERED PK, `BIN2` key collation;
  `dm_db_partition_stats` fast count; `[ ]` quoting and bracket LIKE escape; 4060/18456 codes.
- **MySQL**: `ON DUPLICATE KEY UPDATE`, `LAST_INSERT_ID`; `JSON_SET/JSON_TABLE/JSON_SEARCH`; `GET_LOCK`;
  generated `STORED` column with stamp comment; `FULLTEXT … MATCH AGAINST`; InnoDB; `AUTO_INCREMENT`,
  `utf8mb4_bin`, 255-char key prefix; 1062/1049.
- **Firebird**: `UPDATE OR INSERT … MATCHING`; `RETURNING`; `ROWS a TO b`; `FOR UPDATE WITH LOCK`; transaction
  behaviours; `RDB$*` catalog and field-type codes; `CreateDatabase(pageSize, forcedWrites)`; type spellings;
  ISC codes 335544665/335544349/335544344.

## Candidates

Observations for the consultant, tagged per ARCH-0151. Not decisions.

| # | Tag | Candidate | Adapters |
|---|---|---|---|
| 1 | tool | Index name from one owner: the orchestrator issues the final name (partition hash, byte fit, collision claim); executors receive a name type | DuckDB, MSSQL, MySQL, FB (bypass); Npgsql (own cut and claim) |
| 2 | mandate | Unique-conflict meaning: which native failures count as a unique conflict; no message-text matching | DuckDB (all constraints), SQLite (message suffix), all |
| 3 | mandate | Managed-scope write semantics in one statement or under a stated isolation | MySQL, FB (multi-statement), MSSQL |
| 4 | mandate | Index drift policy (drop+create, verify+throw, or ignore) | SQLite, DuckDB vs Npgsql, MySQL, FB vs MSSQL |
| 5 | mandate | Existing-column validation depth | all |
| 6 | mandate | Fast-clear meaning (trigger and transaction behaviour of `TRUNCATE`) | Npgsql, MySQL, MSSQL |
| 7 | mandate | Default storage naming style, or record that it is per store | all |
| 8 | tool | Multi-row bulk upsert: chunk arithmetic from parameter limits and statement assembly in RRB; adapter supplies only the row spelling | SQLite, DuckDB (now); Npgsql, MSSQL, MySQL, FB (would gain it) |
| 9 | tool | Transaction driver skeleton (unit key, dedicated unpooled connection, begin, timeout) with the hold lock as the adapter's hook | all 7 |
| 10 | tool | Read-only raw-read session (savepoint join or owned read-only transaction) in RRB; adapter supplies the `READ ONLY` spelling | SQLite, DuckDB, Npgsql, MSSQL, MySQL, FB |
| 11 | capability | Held transaction as an interface (CRDB and DuckDB cannot hold a lock) | CRDB, DuckDB |
| 12 | capability | Savepoints as an interface rather than `SupportsSavepoints` | DuckDB |
| 13 | capability | Conditional write as an interface; MySQL `UseAffectedRows` is a configuration that removes it | MySQL |
| 14 | capability | Lexical search: `IRelationalFullTextDialect` exists; `SupportsLexicalIndex` flag duplicates it | SQLite, Npgsql, MySQL |
| 15 | capability | Replace `IRelationalStoreFeatures` `Supports*` and per-adapter `Describe` lists with interfaces | all |
| 16 | init step | Create-missing-database step with a store hook | Npgsql, MSSQL, MySQL, FB |
| 17 | init step | Database-unreachable handling once, before executor `Describe` | SQLite, DuckDB, FB |
| 18 | contribution point | Store marker / store identity resolution (server, port, database, schema) | PG, CRDB, SQLite |
| 19 | tool | Connection-string discovery: discover-or-`auto` fallback and URI-to-builder normalisation in the discovery base | PG, CRDB, MSSQL, MySQL, FB |
| 20 | tool | Container listing (paging, continuation, descriptor traits) in the source-integration layer; adapter supplies the catalog query | all 7 |
| 21 | tool | A literal/name type for DDL text: sequence name in `nextval('…')`, comments, database names are concatenated | DuckDB, Npgsql, MSSQL, MySQL |
| 22 | mandate | Post-build SQL surgery (`Replace("koan_row.")`, `IndexOf(" VALUES")`, tokenizer) replaced by plan hooks | SQLite, DuckDB, MSSQL, Npgsql |
| 23 | tool | Health probe: one `SELECT 1` spelling consumed by health, factory probe and discovery | all |
| 24 | mandate | Unique conflict includes deadlock retry classification, or not | MSSQL only today |

## Spec adoption

Shared kit bases and oracles referenced by each connector test suite (`tests/Suites/Data/Connector.<Adapter>`,
names from `tests/Suites/Data/AdapterSurface`). `Koan.Data.Relational.Tests` (23 files) covers the layer and the Npgsql
sub-layer (`NpgsqlIndexNamesSpec`, `NpgsqlWriteCapabilitiesSpec`, `NpgsqlDocumentComparisonSpec`, options binding for
PG and CRDB).

| Spec | SQLite | DuckDB | PG | CRDB | MSSQL | MySQL | FB | Count |
|---|---|---|---|---|---|---|---|---|
| `AodbConformanceSpecsBase` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | 7 |
| `PushdownGuard` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | 7 |
| `SortPushdownConvergence` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | 7 |
| `FilterConvergence` | ✓ | ✓ | ✓ | | ✓ | ✓ | ✓ | 6 |
| `DictionaryKeyConvergence` | ✓ | ✓ | ✓ | | ✓ | ✓ | | 5 |
| `OrdinaryValueConvergence` | ✓ | | ✓ | | ✓ | ✓ | | 4 |
| `TemporalConvergence` | ✓ | ✓ | ✓ | | ✓ | | | 4 |
| `IdentityValueConvergence`, `HasContainsProbe` | ✓ | ✓ | ✓ | | | | | 3 |
| `CollectionSetConvergence`, `SetMembershipConvergence`, `LargeIdentitySets` | ✓ | | ✓ | | ✓ | | | 3 |
| `IdentitySeekConvergence`, `ScopedDeleteRace`, `UniqueIndexTenancySpecsBase` | ✓ | | ✓ | | | | | 2 |
| `FieldTransformRoundTrip`, `ManagedFieldNoLeak` | | | ✓ | | ✓ | | | 2 |
| `ConformanceTenancy` | ✓ | | | | | | | 1 |
| polymorphism fixtures (`PolyMedia` …) | ✓ | ✓ | | | | | | 2 |
| Own `KoanDataSpec` test classes | 34 | 14 | 30 | 5 | 19 | 8 | 6 | |

CockroachDB runs the fewest shared oracles (3) and none of the value-meaning oracles; it relies on PostgreSQL's
through the Npgsql sub-layer only where the layer specs in `Koan.Data.Relational.Tests` reach.

## Confidence

**Spot-checked rows (three or more per report, against source):**

| Report | Rows checked | Result |
|---|---|---|
| SQLite | B2/F4 message-suffix match (`SqliteRepository.cs:367-375`), B7 rowid `AUTOINCREMENT` (`SqliteDdlExecutor.cs:213-218`), C1 500 terms (`Constants.cs:14`) | correct |
| DuckDB | A4 dialect values (`DuckDbRepository.cs:489-495`, 4,096), B7 sequence + unescaped `nextval` (`DuckDbDdlExecutor.cs:250-256`), F4 `Constraint` (`DuckDbFailureClassifier.cs:16`) | correct |
| Npgsql | B1 `ON CONFLICT` (`NpgsqlRepository.cs:234,437`), F4 SQLSTATE 23505 (`PostgresFailureClassifier.cs:15`), C4 `NULLS` (`NpgsqlRepository.cs:549`) | correct |
| PostgreSQL | A4 option flags (`PostgresAdapterFactory.cs:133-135`), D4 `lock_timeout` (`:290`), D1 `HashedNamespace` (`PostgresOptions.cs:14`) | correct |
| CockroachDB | A4 63 bytes (`CockroachAdapterFactory.cs:175`), E6 `Pooling=false` (`:206`), B6 held NotSupported (`:228`), F4 3D000 | correct |
| SQL Server (first run) | B1 UPDATE/TRY/2627 (`SqlServerRepository.cs:260-271`), F4 codes, C1 citation | facts correct; C1 and A3 cite the wrong file; C10 counted LIKE as lexical → **redone on Sonnet** |
| SQL Server (redo) | A3 factory interfaces (`SqlServerAdapterFactory.cs:35`), C4 no `NULLS` clause (`SqlServerRepository.cs:466`), C7 `TOP (1)` exists (`:371`), C5 `PageClause` (`:462`) | correct |
| MySQL | B7 `AUTO_INCREMENT` (`MySqlDdlExecutor.cs:329`), B1 scoped UPDATE+exists (`MySqlRepository.cs:346`), A4 64 bytes and 10,000 set members | correct |
| Firebird | B1 `UPDATE OR INSERT … MATCHING` (`FirebirdRepository.cs:425`), C5 `ROWS a TO b` (`:496`), F4 codes, G3 static DDL semaphore (`FirebirdDdlExecutor.cs:42`) | correct |

**Redone:** SQL Server (Sonnet); the raw file now holds the redo (3 `UNSURE`: B5, C3, C8, all RRB-owned) and the SQL Server column follows it.

**UNSURE rows, and how the merge treats them.** Workers were told not to read the shared layer, so most `UNSURE`
rows are behaviour that lives in RRB or NR. Cells marked † were resolved from these base signatures, not by a worker:

- B3 save many: `RRB.UpsertMany` opens one operation transaction and calls `UpsertManyCore` (default per-row) or
  `SaveOne` per model when keys are generated; returns a count, no per-item outcome
  (`src/Koan.Data.Relational/Execution/RelationalRepositoryBase.cs:198-226`).
- B4 delete: `RRB.DeleteMany` slices ids by `MaximumIdentityTerms` (`:228-253`, slicing `:843-844`);
  `DeleteAll` is always `DELETE FROM` (`:262`); `FastClearVerb` is used only by `RemoveAll(Fast)` (`:265`).
- B5 conditional write: `RRB.ReplaceCore` is one `UPDATE … WHERE identity AND (guard)`, native compare-and-set
  (`:306-330`).
- C1 id sets: `RRB.GetMany` slices by `IdentitySlices` (`:160-175`).
- C4/C5/C7/C8: `Query`, `Count`, `TryFastCount` hook in `RelationalRepositoryBase.Queries.cs:13-36`; paging and sort
  via the dialect's `PageClause`/`FormatOrderTerm` defaults (`IRelationalRepositoryDialect.cs:31-33`).
- C6 streaming: no `AllStream`/`QueryStream` in RRB or any adapter; the operation is not in the relational layer
  (Firebird reports it ABSENT; the others UNSURE). Who answers it today is outside this family's directories.

Remaining `UNSURE` not resolved here: C3 null equality and not-equal over missing values (lives in
`SqlFilterTranslator`, not read); F3 serializer owner (plan `JsonParameter`, not traced to its options); E4 and F5
for Npgsql (they live in PG and CRDB, answered there). Worker counts before merge: SQLite 4, DuckDB 6, Npgsql 8,
PostgreSQL 6, CockroachDB 16 (all delegated to NR), SQL Server 4 (first run) then 3 (redo), MySQL 10, Firebird 6.

**Known worker inconsistencies kept as reported:** PostgreSQL B8 `N/A` where the others say `ABSENT`; A4 line counts
are estimates.
