---
type: GUIDE
domain: data
title: "Layer spec: relational (with the Npgsql sub-layer)"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: proposal for the relational layer of ARCH-0151 under the accepted core and data specs, written from the
    relational inventory of 2026-12-02; nothing is implemented; statements about today's code cite the inventory,
    which cites source
---

# Layer spec: relational (with the Npgsql sub-layer)

Method: [README](README.md). Parents: [data](data.md) (**D**), [core](core.md) (**C**). Evidence:
[relational inventory](../inventory/relational.md) (**Rel**; "Rel 3" is row 3 of *Same question, different
meaning*, "Rel C9" is candidate 9). Decision: [ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md).

## 1. Scope and chain

Beneath this layer: SQLite, DuckDB, SQL Server, MySQL, Firebird directly; PostgreSQL and CockroachDB through the
Npgsql sub-layer (section 2). Parent: data, whose parent is core. Everything those two decide is taken as given
and cited, not restated: from core the adapter shape, probe, failure map, memo, routes and clients, names; from
data the pipeline as owner of every operation, the five primitives, issued names, finished scope and guards,
`StoreProfile`, the filter walk, the index plan, and typed slots on binding and variant.

This layer adds one SQL plan per variant, one dialect and one DDL contract, the schema orchestrator, and the
tools in section 5.

**Inventory candidates** (Rel "Candidates"), disposed:

| Accepted here | 3 guarded write · 4 drift by stamp · 5 validation depth · 6 fast clear · 8 bulk upsert · 9 transaction driver · 10 read-only session · 11 hold lock · 12 savepoints · 13 conditional write always on · 14 lexical flag removed · 15 `Supports*` removed · 16 database creation · 20 inspector · 21 literal type · 22 no SQL surgery |
|---|---|
| **Decided by a parent** | 1 index names (D §6 index plan) · 2 unique conflict (D §4) · 7 naming style (D §12.2) · 17 unreachable database (C §5.3 reach) · 18 store identity (C §5.4) · 19 discovery (C §5.4) · 23 probe (C §3) · 24 deadlock (C §5.8, D §4) |

## 2. What an adapter is, after

`RelationalRepositoryBase` stops being a base class. It becomes `RelationalStore<TEntity,TKey>` (new name,
sealed): the layer's one implementation of `IDataStore` and of the data capability interfaces relational can
back. It is constructed over the adapter's **provider**: one type per adapter that implements core's adapter
contract, the relational contracts, and the optional relational capability interfaces it has. Core's
`CapabilityBinding` reads the provider type once (C §4); `RelationalStore` implements a data capability only when
the provider has the relational interface behind it.

```csharp
sealed class SqliteProvider : IAdapter, IAdapterProbe,          // from core: identity, AdapterProfile, FailureMap
    IRelationalDialect, IRelationalDdl, IRelationalConnector,   // required
    IRelationalHoldLock, IRelationalSavepoints, IRelationalSetParameter,
    IRelationalJsonPaths, IRelationalFullText, IRelationalMutationOutcome   // what SQLite has
{ public StoreProfile Store { get; } }                          // from data

public interface IRelationalDialect          // replaces ILinqSqlDialect, IRelationalMappingDialect,
{                                            // IRelationalRepositoryDialect, IRelationalStoreFeatures
    SqlName Quote(ContainerName name); SqlName Quote(ColumnName name); SqlName Quote(IndexName name);
    string Parameter(int ordinal);           // "@p0", "$1": the only way a value enters text
    SelectShape Select { get; }              // Limit | Top | Rows
    UpsertShape Upsert { get; }              // OnConflict | OnDuplicateKey | UpdateOrInsertMatching | UpdateThenInsert
    ReturnShape Return { get; }              // ReturningTail | OutputBeforeValues | LastInsertId
    bool OrdersNullsFirstAscending { get; }  // false: the layer spells NULLS FIRST/LAST
    string StringMatch(SqlOperand column, FilterOperator op, string parameter);
    string ReadOnlyBegin { get; }            // SET TRANSACTION READ ONLY, PRAGMA query_only, ...
    string StoreType(RelationalColumnDefinition column);
    RelationalColumnFamily FamilyOf(string nativeType);
    object? Bind(object? value, Type physicalType);   // replaces NormalizeParameter, EncodeScalar
    object? Read(object? raw, Type physicalType);     // replaces ReadColumnValue and Hydrate overrides
}

public interface IRelationalDdl              // narrows IRelationalDdlExecutor
{
    Task<RelationalTableShape?> Describe(DbConnection c, ContainerName table, CancellationToken ct); // columns, key, indexes
    IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table);  // with sequences where needed
    SqlStatement AddColumn(ContainerName table, RelationalColumnDefinition column);
    SqlStatement CreateIndex(RelationalIndexPlan index);   // the variant's index plan entry (D §6)
    SqlStatement DropIndex(ContainerName table, IndexName index);
}

public interface IRelationalConnector        // the driver's connection tool (section 5)
{
    ValueTask<DbConnection> Open(RelationalRoute route, ConnectionUse use, CancellationToken ct); // Shared | Dedicated
    void OnOpen(RelationalRoute route, Func<DbConnection, CancellationToken, ValueTask> initializer); // paired stores
}
```

**Profiles.** Relational facts go to the profile that owns their kind:

| `AdapterProfile` (core: route, credential, timeouts, name grammar, C §5.7) | `StoreProfile` (data: keys, physical limits, D §4) |
|---|---|
| route form: connection string, or `LocalRoute` for SQLite and DuckDB, including SQLite's named in-memory form (C §5.4); credential expectation; command timeout; hold-wait timeout (30 s today in DuckDB, SQL Server); longest identifier in bytes (63 PostgreSQL, CockroachDB, Firebird; 64 MySQL; 128 SQL Server); allowed characters and case rule | largest indexable key (MySQL 255-character prefix, SQL Server `nvarchar(450)`); **largest parameter count per statement** (SQLite 32,766, PostgreSQL 65,535, SQL Server 2,098; others from their drivers); other physical limits |

The parameter count is the one size the layer reads: identity-set slices, rows per bulk statement and set
members all derive from it. `MaximumIdentityTerms`, `MaximumInListMembers`, `PrefersSetParameters`,
`MaximumSetMembers` and the per-store 500/1,000/4,096/10,000/30,000 constants go (Rel 9).

Today's overrides (14 to 19 per adapter, Rel A2), after:

| Override today | After |
|---|---|
| `ProviderName`, `Describe(ICapabilities)`, `StoreFeatures`, `JsonTextColumnsQueryable`, `SupportsConditionalWrite`, `GuardDeletesWithManagedScope` | gone: identity from the assembly (C §2), capabilities from interfaces, scope on every mutation (D §4) |
| `RepositoryDialect`, `FullTextDialect` | the provider implements `IRelationalDialect`, `IRelationalFullText` |
| `ResolveTableName`, `DefaultStorageAddress`, `PlanCacheKey`, `CreateEntityPlan` and its `Project`, `EncodeScalar`, `ReadColumnValue`, `Hydrate` | gone: issued names and the variant slot (D §2); value spelling is `Bind`/`Read` |
| `ValidateDeclaredMapping` | layer (one rule, SQLite and DuckDB carry copies) |
| `CurrentTransactionUnit` | gone: the operation context carries the ambient unit of work (D §3) |
| `OpenConnection`, `OpenReadOnlySession`, `BeginLocalTransaction` | `IRelationalConnector`; the read-only session and transaction driver tools |
| `Provision`, `ValidateSchema`, `Validate`, `DescribeCatalog`, `CreateSchemaMismatchException` | orchestrator steps (section 7) over `IRelationalDdl` |
| `Insert`, `UpsertCore`, `UpsertManyCore`, `BuildUpdateSet` | statement compiler, bulk and guarded-write tools; the provider gives `UpsertShape`, `ReturnShape` |
| `TryFastCount`, `HasLexicalIndexCore` | `IRelationalFastCount`, `IRelationalFullText` |

**Irreducible per adapter** (Rel "Irreducible") and estimated `.cs` lines kept:

| Adapter | Keeps | Today → kept |
|---|---|---|
| SQLite | `json_set/json_extract/json_each`, set binding with driver text forms, affinity type map, `table_xinfo` describe, PRAGMAs and journal posture, `BEGIN IMMEDIATE`, in-memory keeper, FTS5 objects with `bm25` and `snippet`, codes 1555/2067 and busy/locked; publishes its connector for SqliteVec | 3,018 → ≈480 |
| DuckDB | `json_merge_patch`, `->`/`->>`, sequence identity, `duckdb_*()` describe, type map, constraint code, BLOB and `TimestampTz` reads, engine settings, extension `LOAD` | 2,885 (plus the 698-line analytics sink, not a data-adapter part) → ≈370 |
| Npgsql | `ON CONFLICT`, `xmax`, `jsonb` operators, `= ANY`, `pg_*` describe, type map, `tsvector` + GIN, `ts_*` functions, SQLSTATE map, `CREATE DATABASE`, advisory-lock spelling; publishes its connector and quoting | 1,689 → ≈550 |
| PostgreSQL | provider composing the Npgsql helpers, advisory hold lock with `lock_timeout`, route form and port, container image | 758 → ≈100 |
| CockroachDB | provider composing the Npgsql helpers without hold lock, `xmax` or full text; `crdb_internal` exclusion, route form and port, container image | 671 → ≈70 |
| SQL Server | `OUTPUT INSERTED`, `JSON_MODIFY`, `OPENJSON WITH` set binding, `TRY_CONVERT`, `sp_getapplock`, `sys.*` describe, `IDENTITY`, BIN2 key collation, partition-stats fast count, bracket quoting and LIKE escape, codes | 1,965 → ≈430 |
| MySQL | `ON DUPLICATE KEY`, `LAST_INSERT_ID`, `JSON_*`, `GET_LOCK`, generated `STORED` lexical column, `MATCH … AGAINST` with its query sanitizer, InnoDB, `utf8mb4_bin`, codes | 2,387 → ≈420 |
| Firebird | `UPDATE OR INSERT … MATCHING`, `ROWS`, transaction behaviours, `RDB$*` describe and field-type codes, `CreateDatabase`, type spellings, one-segment shadow columns, ISC codes | 2,085 → ≈380 |

### The Npgsql sub-layer

PostgreSQL and CockroachDB share the driver, the wire and most of the SQL. The sub-layer
(`src/Koan.Data.Relational.Npgsql`) has no repository and no provider of its own. It offers:

- **Implementations a provider delegates to** for the required contracts: `NpgsqlDialect`, `NpgsqlDdl`, the
  SQLSTATE `FailureMap` entries, `IRelationalSetParameter` (`= ANY`), `IRelationalJsonPaths` (`jsonb`),
  `IRelationalFastClear` (`TRUNCATE`), `IRelationalDatabaseCreation` (maintenance database).
- **Optional helpers** a provider implements an interface over or leaves out: `NpgsqlXmaxOutcome`
  (`IRelationalMutationOutcome`), `NpgsqlFullText` (`IRelationalFullText`), `NpgsqlAdvisoryLock`
  (`IRelationalHoldLock`).
- **The connection tool**: the route's holder keeps one `NpgsqlDataSource` per route (C §5.4); the tool exposes
  it, `OnOpen` and the quoting function. PostgreSQL, CockroachDB and PgVector read it (D §14, vector 6).

| Interface on the provider | PostgreSQL | CockroachDB |
|---|---|---|
| `IRelationalMutationOutcome` | yes, over `NpgsqlXmaxOutcome` | no: read before write (D §5) |
| `IRelationalFullText` | yes | no |
| `IRelationalHoldLock` | yes, advisory lock with `lock_timeout` | no |
| catalog filter in `Describe` | — | excludes `crdb_internal` |

`NpgsqlRepository`, `NpgsqlRepositoryOptions` and its `SupportsXmax`, `SupportsHeldTransaction`,
`SupportsLexicalIndex` switches go. The sub-layer's 63-byte cut and collision claim go to the name issuer via
`StoreProfile` (Rel D2). Its two limits (30,000 identity terms, 65,535 parameters) become the one profile value.

## 3. Mandates

Required: every member of `IRelationalDialect`, `IRelationalDdl` and `IRelationalConnector`; core's
`IAdapterProbe` and `FailureMap`; data's `StoreProfile`. Behaviours beyond data's:

| Mandate | Decision | Adapters that change | Proved by |
|---|---|---|---|
| **Index DDL** | From D §6, the variant's index plan decides names, members, uniqueness and scope-leading members. The provider spells `CreateIndex`/`DropIndex` and reports existing indexes in `Describe`; it names nothing. | DuckDB, SQL Server (raw name), MySQL, Firebird (own composer call), Npgsql (own cut and claim) (Rel 3) | `NameLimits`, `UniqueIndexTenancy` |
| **Index drift** | From D §12.4, a reserved stamp table in each database: one stamp per framework-owned index and lexical object. Equal: nothing. Different and the DDL gate (C §7) allows: drop and create in one step. Gate closed: degraded; unavailable only when the index is `Required`. No adapter compares SQL text. The table is the store marker of today (`__koan_store`, SQLite and Npgsql) extended, created by the orchestrator on every relational store. | Npgsql, MySQL, Firebird (throw); SQL Server (no compare); SQLite, DuckDB (text compare) (Rel 4) | `IndexDrift` (new) |
| **Column validation** | One depth: presence, `RelationalColumnFamily`, nullability, key membership. `Describe` reports all four; the presence-only describe goes. A store requirement such as MySQL's key collation is part of that store's `StoreType`, read back through `FamilyOf`. | SQLite, DuckDB (null types), Npgsql, SQL Server (presence only), MySQL (deeper), Firebird (no compare) (Rel 5) | `SchemaValidation` (new) |
| **Guarded write** | Applies to the row in scope, inserts a new row, or raises `CrossScopeWriteException` (D §4). Shape by `UpsertShape`: a native guarded conflict clause, or the layer's update-then-insert inside the operation transaction with one update retry on a unique conflict. No `THROW 50001`, no message. | SQL Server, MySQL, Firebird (Rel 1) | `ManagedFieldNoLeak`, `ScopedDeleteRace` |
| **Failure map** | From C §5.8 and D §4: one core `FailureMap`, codes only, yielding a core kind or a kind data adds. The provider's map names primary-key and unique codes for data's unique conflict, and its deadlock and serialization codes as core's transient (SQL Server 1205, PostgreSQL 40001 and 40P01, MySQL 1213, SQLite busy and locked); the transaction driver retries a transient unit by the schedule (C §5.9). | SQLite (drops its message suffix: 1555 and 2067 are distinct codes); DuckDB (Open question 1); every adapter but SQL Server gains transient codes (Rel 2, C24) | `FailureClassification` |
| **Conditional write** | Always available: one `UPDATE … WHERE identity AND (guard)`, counted by rows found. A driver that would count rows changed (MySQL `UseAffectedRows`) is set to found rows by its connector. | MySQL (Rel 7) | conformance base |
| **Statements** | Built by the layer's compiler from dialect members; an adapter assembly holds no DML text. | all | structural spec (section 9) |
| **String match** | From D §4: ordinal, case-sensitive; each `StringMatch` honours it whatever the column collation. | SQL Server scalar `Contains` (Rel 11) | `FilterConvergence` |

## 4. Capabilities

Every interface below has the member that does the work; none is empty (D §5).

| Interface | Kind | Member, and limit members | When absent | Has it |
|---|---|---|---|---|
| `IRelationalHoldLock` (new) | guarantee, behind `IHeldTransactionProvider` | `Acquire(DbConnection, UnitKey, TimeSpan, ct)` | held unit not offered: warn (D §5) | PostgreSQL (advisory), MySQL (`GET_LOCK`), SQL Server (`sp_getapplock`), SQLite (`BEGIN IMMEDIATE`), Firebird (wait transaction). Not DuckDB, which declares it today with no lock (Rel 8); not CockroachDB |
| `IRelationalSavepoints` (new) | mechanism | `Save(name)`, `RollbackTo(name)`, `Release(name)` | a raw read inside a unit uses the `RawSql` read-only batch fence (exists) | all but DuckDB (Rel 12) |
| `IRelationalSetParameter` (new) | mechanism, behind `IBulkRead` and set filters | `SetPredicate(column, parameter, elementType)`, `BindSet(values)`; limit `CanBind(Type)` | slices sized from the profile's parameter count | SQLite `json_each`, Npgsql `= ANY`, SQL Server `OPENJSON` |
| `IRelationalJsonPaths` (new) | mechanism | `Read(column, FieldName path, shape)`, array contains, length, element-like, order term, `Patch(column, path, parameter)`; limit `MaxDepth` | nested paths not pushed; the walker leaves them to the pipeline (D §6) | all but Firebird; Firebird's one-segment shadow columns are its own `Read` with `MaxDepth = 1` (Rel 10) |
| `IRelationalFullText` (exists as `IRelationalFullTextDialect`) | mechanism, behind `ILexicalSearchRepository` | search SQL, snippet, lexical object DDL | not offered (D §5) | SQLite, Npgsql, MySQL |
| `IRelationalFastCount` (new) | mechanism, behind `IFastCount.Count` | `Estimate(ContainerName)` statement | exact count | SQL Server |
| `IRelationalFastClear` (new) | mechanism, behind `IFastClear.ClearFast` | `Clear(ContainerName)` statement | `DELETE FROM` | Npgsql, MySQL, SQL Server (`TRUNCATE`); SQLite, DuckDB, Firebird stop declaring a `DELETE FROM` "fast" verb (Rel 6) |
| `IRelationalDatabaseCreation` (new) | mechanism, a provision step | `CreateDatabase(route, ct)` | a missing database stays a reach failure with its correction | Npgsql, SQL Server, MySQL, Firebird (Rel 14) |
| `IRelationalMutationOutcome` (new) | guarantee, behind `IMutationOutcomeRepository` | outcome column or clause on the upsert | read before write (D §5) | Npgsql over `xmax` (PostgreSQL only) |
| `IRelationalPartialWrite` (new) | mechanism, behind data's `IPartialWrite` | satisfied by `IRelationalJsonPaths.Patch` plus the compiled update | read, merge, write (D §5) | all with JSON paths |

Fast clear means what D `IFastClear.ClearFast` says; relational adds: not transactional, fires no triggers, used only when
the clear carries no scope values. Key generation stays data's `IStoreGeneratedIdentity`; relational stores
generate integer keys only (`CanGenerate`).

## 5. Tools

| Tool | Replaces (Rel) | The provider still supplies |
|---|---|---|
| **SQL filter spelling** `SqlFilterSpelling : IFilterSpelling<SqlFragment>` (new), one for all relational stores: data's `FilterWalker` decides what pushes, splits sets over null, folds empty groups and keeps the residual (D §6); this spelling turns each leaf and combinator into SQL with allocated parameters and a row qualifier | From `SqlFilterTranslator` (542 lines) it keeps the leaf spellings (`VisitScalar`, `Compare`, `InList`, `Membership`, `CollectionSet`, `Negate`) and parameter allocation and encoding (`AddParam`, `Bind`, `Encode`). It deletes the walk (`Visit`, `Combine`, `Disjoin`, `Conjoin`), `Translate`, `RefuseControlCharacters` (an issued `FieldName` cannot carry one), `RelationalFilterSupport` (`FilterSupport` follows from the provider's interfaces) and the `QualifyConditionForWrite`/`RowAlias` pair (the qualifier is an input) | `StringMatch`, `IRelationalJsonPaths`, `IRelationalSetParameter` |
| **Statement compiler** (new): builds the variant's statements once (section 8) | Per-write column lists, quoting and parameter naming in every `UpsertCore` and `BuildInsert`; `IndexOf(" VALUES")` splicing (SQL Server, SQLite), `INSERT OR ABORT` insertion, `Replace("koan_row.", table)` (SQLite, DuckDB) (Rel C22) | `SelectShape`, `UpsertShape`, `ReturnShape`, `Parameter`, `Quote` |
| **Bulk upsert**, behind `IBulkWrite`: repeats the compiled row fragment; rows per statement = parameter count ÷ parameters per row, capped by `MaxItems`; per-row returning only for generated keys or guarded rows | SQLite and DuckDB's identical chunk arithmetic and splicing (≈40 lines each); the per-row default loop of four adapters (Rel C8) | nothing beyond the shapes |
| **Guarded write**: section 3 in either shape | MySQL `UpsertScoped` (≈36), Firebird `UpsertScoped` (≈37), the SQL Server T-SQL batch, three native-guard builders (Rel 1) | `UpsertShape` |
| **Transaction driver** (implements `IRelationalTransactionDriver` once): unit key, dedicated connection, begin, hold, wait timeout, transient retry | Seven drivers of 51 to 94 lines (Rel C9) | `IRelationalHoldLock`; `ConnectionUse.Dedicated` |
| **Read-only session**: joins a held unit with a savepoint, or opens a read-only transaction; applies the `RawSql` fences | Six sessions of 45 to 80 lines (Rel C10) | `ReadOnlyBegin`; `IRelationalSavepoints` |
| **Schema orchestrator** (exists, `RelationalSchemaOrchestrator`): describe, compare at the mandated depth, stamp, create, add, drop, through core's DDL gate, one write lock per database | Three "open or mark unreachable" copies per executor (SQLite, DuckDB, Firebird); drift handling in five executors; DuckDB's ≈370-line index-SQL tokenizer; duplicated `Describe`/`DescribeCatalog` (DuckDB, MySQL) | `IRelationalDdl` |
| **Probe**: implements core's `IAdapterProbe` once over the connector, with a probe statement; a missing database reports core's "missing dependency" reason | Three `SELECT 1` copies per adapter (health, factory probe, discovery; Rel "Offered and not used") | the probe statement (`SELECT 1`, `SELECT 1 FROM RDB$DATABASE`) and the missing-database code |
| **Connection tools** published by a driver package: one holder per route (C §5.4) keeps the driver's per-route object where there is one (`NpgsqlDataSource`), otherwise the normalized connection string the driver pools by (SqlClient, MySqlConnector, Firebird, Microsoft.Data.Sqlite); SQLite's named in-memory `LocalRoute` lives as long as the holder's lease, which keeps the keeper connection; quoting; `OnOpen` registers a per-connection initializer that runs on every connection the route opens, shared or dedicated (SqliteVec loads `vec0` this way) | `SqliteConnections` (488), `DuckDbConnections` (465), per-call connections in the rest | Npgsql: its data source (read by PgVector); SQLite: its connector (read by SqliteVec); the others keep theirs private |
| **Inspector** (new, in `SourceIntegration`): container paging with continuation, descriptor traits, sampling through `RelationalNeutralReader` | Seven take-one-more paging loops of 22 to 28 lines (Rel C20) | the catalog listing query |
| **Literal** (`SqlLiteral`, new; generalizes `RelationalJsonPath.SqlLiteral`): the only way text that cannot be a parameter enters a statement | DuckDB `nextval('…')`, Npgsql stamp comment, SQL Server and MySQL database names (Rel C21) | nothing |

## 6. Contribution points

From data (D §7); index scope is answered there and arrives through the index plan. Relational adds none.

## 7. Initialization steps

Over core's compose and reach tiers (C §5.3) and data's steps (D §8):

| Tier | Relational step |
|---|---|
| Compose | Build the binding slot (section 8); check each index plan entry against `IRelationalJsonPaths.MaxDepth` (Firebird refuses multi-segment indexes here, Rel E2) |
| Validate | `Describe`; compare at the mandated depth; compare stamps; findings on the variant |
| Provision | Create database (capability), create table, add columns as nullable, replace drifted indexes and lexical objects, write stamps; through the DDL gate |
| Verify | Stamps match; `Required` indexes exist |

## 8. Catalog slot

**Source binding** (`RelationalBindingPlan`, new; replaces the column half of `RelationalEntityPlan`): the
provider's typed references; the column set (name, physical type, codec, family, identity, generated, managed);
the row hydrator.

**Variant** (`RelationalRoutePlan`, new; replaces `RelationalPlanCache` and the six adapter plan classes): the
qualified table `SqlName`, the stamp table name, the index plan's DDL, and the compiled statements:

| Statement | Fixed text |
|---|---|
| Select list and `FROM` | quoted columns, qualified table |
| Get and exists by id | identity predicate; `SelectShape` for one row |
| Insert, insert-only | column list, parameters `@c0…@cn` by column ordinal, `ReturnShape` |
| Upsert, guarded upsert | `UpsertShape` with the update set; a guard slot |
| Update by id, conditional update | `SET` list and identity predicate; a guard slot |
| Delete by id, delete all, fast clear | |
| Bulk row fragment | one row of placeholders, repeated with offset ordinals |

Per write the layer binds values and fills the guard slot. Translated guards are kept in a bounded per-variant
memo from core's `BoundedMemo` (D §14), keyed by guard shape. A partial write's `SET` term is built from
`IRelationalJsonPaths.Patch` over issued `FieldName`s and memoized the same way.

## 9. Specs

- **Mandate, every relational adapter**: data's mandate set, plus `IndexDrift` (new), `SchemaValidation` (new),
  `FailureClassification` with primary-key, unique and transient cases, and a structural spec that fails when a
  connector assembly holds DML text outside its dialect (in the shape of `AsyncSuffixConformanceSpec`).
- **Capability, bound to the interface**: `HeldTransaction` (`IRelationalHoldLock`), `LargeIdentitySets` and
  `SetMembershipConvergence` (`IRelationalSetParameter`), `DictionaryKeyConvergence` and
  `CollectionSetConvergence` (`IRelationalJsonPaths`), the lexical oracles (`IRelationalFullText`).
- **Fallback**: each mechanism with the interface hidden from the binding, compared to the native answer.
- **Sub-layer**: `Koan.Data.Relational.Tests` keeps `NpgsqlWriteCapabilitiesSpec` and
  `NpgsqlDocumentComparisonSpec`; `NpgsqlIndexNamesSpec` becomes the name issuer's `NameLimits`.
- CockroachDB runs the full set; today it runs 3 shared specs (Rel "Spec adoption").

## 10. Removed

`RelationalRepositoryBase` as a base class and its virtual members; `IRelationalRepositoryDialect`;
`ILinqSqlDialect` and `IRelationalMappingDialect` (merged into `IRelationalDialect`); `IRelationalStoreFeatures`
and its eight `Supports*` members; `RelationalFeatures.Describe` and every adapter `*Features`;
`RelationalFilterSupport`; `SqlFilterTranslator`'s walk; `RelationalEntityPlan` and its six adapter subclasses;
`RelationalPlanCache`; `RelationalIndexNames` and `NpgsqlIndexNames`; the presence-only
`IRelationalDdlExecutor.Describe` and `ColumnMatches`; the seven adapter transaction drivers; adapter health
contributors and factory probes; `NpgsqlRepository` and `NpgsqlRepositoryOptions`' three switches; DuckDB's
index-SQL tokenizer and its `*ForTest` hooks; `FastClearVerb`, `RowAlias`, `MaximumIdentityTerms`,
`CountExpression` as adapter members; the options-setup code SQLite and DuckDB use to resolve and anchor a path.

## 11. Order of work

1. From core and data: their order of work through D §11 step 7 (memo, failure map, probe, `LocalRoute`, client
   memo, catalog with slots, operation context, issued names, index plan, `FilterWalker`, `IDataStore`, binding).
2. Contracts: `IRelationalDialect`, `IRelationalDdl`, `IRelationalConnector`, the capability interfaces.
3. `SqlFilterSpelling` and the statement compiler; `RelationalStore` over them; the binding and variant slots.
4. Orchestrator at the mandated depth with the stamp table.
5. Tools: probe, transaction driver, read-only session, bulk upsert, guarded write, inspector, connection tools.
6. **Prove on SQLite and PostgreSQL.** SQLite has every native shape (guarded conflict clause, set parameter,
   FTS5, `LocalRoute`) and runs 16 shared specs; PostgreSQL runs the most (17) and proves the sub-layer split, its
   published data source, and capability-by-interface across two providers over one helper set.
7. CockroachDB (a provider over the same helpers), DuckDB (no hold lock, no savepoints: the fallbacks), SQL Server
   and MySQL (update-then-insert guarded write; `OUTPUT` and `LAST_INSERT_ID` returns), Firebird last (no JSON
   paths, shadow columns, `ROWS`).

## 12. Open questions

| # | Question | Options | Recommendation |
|---|---|---|---|
| 1 | DuckDB reports every constraint failure as one `ErrorType.Constraint` (Rel 2). Codes alone cannot tell a unique violation from NOT NULL or CHECK, and a unique conflict is classified from codes only (D §4). | (a) the failure map marks the code ambiguous and the layer confirms a unique conflict by an identity-exists read in the same transaction; (b) map it to a generic failure, and DuckDB loses the `Conflict` outcome | (a): DuckDB's insert-only path already makes that read (Rel B2), so nothing new runs on the success path |
