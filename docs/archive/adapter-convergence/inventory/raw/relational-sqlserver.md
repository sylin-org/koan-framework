SQL Server (relational) | src/Connectors/Data/SqlServer | 1965 .cs lines (excluding obj/)

Paths below: R = src/Connectors/Data/SqlServer/Runtime/, F = src/Connectors/Data/SqlServer/. "Base" = RelationalRepositoryBase, declared outside this directory (using Koan.Data.Relational, SqlServerRepository.cs:8); its body was not read, so a SHARED row names the type only.

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(424) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:18 | SqlServerRepository<TEntity,TKey> : RelationalRepositoryBase<TEntity,TKey>; no own interfaces; lines 18-441. |
| A1 | OWN(65) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:443 | SqlServerRepositoryDialect : IRelationalRepositoryDialect; singleton; lines 443-507. |
| A1 | OWN(166) | src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:8 | SqlServerDialect : IRelationalMappingDialect; 166 lines. |
| A1 | OWN(151) | src/Connectors/Data/SqlServer/Runtime/SqlServerJsonSet.cs:17 | static class; binds an id/member set as one OPENJSON text parameter; contains nested Parameter : ISqlParameterValue (line 141). |
| A1 | OWN(267) | src/Connectors/Data/SqlServer/Runtime/SqlServerDdlExecutor.cs:11 | SqlServerDdlExecutor : IRelationalDdlExecutor (primary constructor); 267 lines. |
| A1 | OWN(249) | src/Connectors/Data/SqlServer/SqlServerAdapterFactory.cs:31 | SqlServerAdapterFactory : IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup, IAtomicCommitProvider, IHeldTransactionProvider, IDisposable, IAsyncDisposable; nested transaction driver line 165. |
| A1 | OWN(101) | src/Connectors/Data/SqlServer/Runtime/SqlServerInspector.cs:7 | SqlServerInspector : IDataSourceInspectorAdapter; 107-line file. |
| A2 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:46 | Overrides ProviderName, RepositoryDialect, Describe, JsonTextColumnsQueryable(52), DescribeCatalog(57), CreateEntityPlan(69), CurrentTransactionUnit(72), OpenConnection(75), OpenReadOnlySession(84), Insert(166), TryFastCount(220), UpsertCore(236), BuildUpdateSet(282), Provision(319), ValidateSchema(345). |
| A2 | MIX | src/Connectors/Data/SqlServer/SqlServerAdapterFactory.cs:31 | Factory has no base class; implements interfaces only. |
| A3 | OWN(1) | src/Connectors/Data/SqlServer/SqlServerAdapterFactory.cs:35 | IAtomicCommitProvider and IHeldTransactionProvider on the factory (BeginAtomicCommit 84, BeginHeld 91); IDataSourceIntegrationFactory line 33. |
| A3 | SHARED(RelationalRepositoryBase) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:18 | Repository capability interfaces (I*Repository) come from the base; none named in the adapter. |
| A4 | OWN(20) | src/Connectors/Data/SqlServer/Runtime/SqlServerFeatures.cs:11 | Declares Persistency, Query.{Linq,String,FastCount,ProviderBoundedPaging,Filter,FilterExecution}, Write.{BulkUpsert,BulkDelete,AtomicBatch,AtomicCommit,HeldTransaction,FastRemove,ConditionalReplace,ConditionalDelete,InsertOnly}, Isolation.{RowScoped,ContainerScoped,DatabaseScoped}. |
| A4 | OWN(5) | src/Connectors/Data/SqlServer/Runtime/SqlServerFeatures.cs:36 | Describe adds Schema.Investigation, Schema.ColumnsLayout, Filter with MaximumSetMembers=1900 (2000-100, line 31), FilterExecution Native. |
| A4 | OWN(15) | src/Connectors/Data/SqlServer/Runtime/SqlServerStoreFeatures.cs:14 | SupportsJsonFunctions, PersistedComputedColumns, MappedIndexes, RewriteFreeExpressionIndexes = true; SupportsNativeTtl = false (30). CanIndexKey rejects string and byte[] (40-44). |
| A4 | OWN(8) | src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:47 | PrefersSetParameters=true; MaximumParameters=2098 (Constants.cs:8). |
| A4 | OWN(6) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:449 | NormalizeParameter=SqlServerDateTime.Exact; CountExpression "COUNT_BIG(1)"; FastClearVerb "TRUNCATE TABLE"; ReleaseSavepointSql returns null (455). |
| A4 | OWN(8) | src/Connectors/Data/SqlServer/SqlServerAdapterFactory.cs:68 | DescribeSource: RegisteredRecords+RegisteredScalar, inspection flags, tool "sql", enforcesReadLanes true; ProviderPriority(15) line 23. |

## B. Writes

| Q | Code | Where | Note |
|---|---|---|---|
| B1 | OWN(45) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:267 | One T-SQL batch: UPDATE; IF @@ROWCOUNT=0 TRY INSERT; CATCH error 2627 reruns UPDATE. No MERGE. Generated-key rows plain INSERT with OUTPUT. |
| B2 | OWN(12) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:212 | Catches SqlException 2627; if IdentityExists then returns MutationOutcome.Conflict (NotCommitted); else rethrows. Error 2601 is not caught here. |
| B3 | SHARED(RelationalRepositoryBase) | src/Connectors/Data/SqlServer/Runtime/SqlServerFeatures.cs:16 | Declares BulkUpsert, AtomicBatch; adapter overrides no bulk method, so chunking, atomicity and per-item outcome are in the base (not read). |
| B4 | SHARED(RelationalRepositoryBase) | src/Connectors/Data/SqlServer/Runtime/SqlServerFeatures.cs:16 | Delete one / many by id / by predicate: BulkDelete declared; no adapter override; mechanism in base. |
| B4 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:451 | Delete all: base chooses; adapter supplies FastClearVerb "TRUNCATE TABLE"; FastRemove declared (Features:18). |
| B5 | UNSURE | src/Connectors/Data/SqlServer/Runtime/SqlServerFeatures.cs:18 | ConditionalReplace/ConditionalDelete declared; no adapter code implements them. Looked in repository for compare-and-set; only BuildManagedGuard call at SqlServerRepository.cs:260. |
| B6 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:72 | CurrentTransactionUnit from shared RelationalTransactionHub; own driver (factory:165-240) opens non-pooled connection, sp_getapplock held lock (219), 30s wait (167). Session carried via unit.Connection/Transaction (321-333). |
| B6 | OWN(55) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:84 | Read-only session: BEGIN TRAN rolled back on dispose, or SAVE TRANSACTION koan_raw_ro inside an ambient unit (91). |
| B7 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:189 | Unassigned key + Mapping.Identity.IsGenerated: store via IDENTITY(1,1) (DdlExecutor:174-176, numeric only) and OUTPUT INSERTED read back (192-198). Else caller assigns; unassigned non-generated throws NotSupportedException (172-175). |
| B8 | ABSENT | src/Connectors/Data/SqlServer/Runtime/SqlServerStoreFeatures.cs:30 | SupportsNativeTtl=false; adapter contains no sweep or expiry code (searched all .cs). |

## C. Reads

| Q | Code | Where | Note |
|---|---|---|---|
| C1 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:468 | Get/GetMany in base. Adapter: id set over one root binds as one OPENJSON param (FormatIdentitySet 481-503) when members same type; else null and base chunks; Constants.MaximumParameters=2000 (Constants.cs:6). |
| C2 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:57 | Dialect hooks to shared Koan.Data.Relational.Linq translator (using line 3): MemberOf 57, CollectionMemberOf 71, StringMatch 127, DocumentOperand 92, JsonArray* 108-122. Unsupported-filter behaviour (throw/fallback) lives in translator; not seen. |
| C3 | UNSURE | src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:123 | Null equality and not-equal over null are in the shared translator (not read). Strings: LIKE under column collation (comment 123-126). |
| C3 | OWN(3) | src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:145 | Array element LIKE forced COLLATE Latin1_General_BIN2 because default collation folds case; id columns BIN2 (Constants.cs:14). |
| C4 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:466 | Pushed down: FormatOrderTerm emits "expr ASC/DESC" with no NULLS clause (store: NULL first asc). Identity tie-break not in adapter. JsonArrayOrderTerm aggregates over OPENJSON (SqlServerDialect.cs:20-36). |
| C5 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:462 | PageClause "OFFSET n ROWS FETCH NEXT m ROWS ONLY"; ProviderBoundedPaging declared (Features:15). Default and max page size not in adapter. |
| C6 | SHARED(RelationalRepositoryBase) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:18 | No AllStream/QueryStream override in adapter; method (cursor or paged) not read in base. Inspector samples via RelationalNeutralReader (Inspector:71). |
| C7 | OWN(15) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:220 | TryFastCount: SUM(row_count) from sys.dm_db_partition_stats, exact CountExactCore when estimate 0, returns CountResult.Estimate. Exact count expression COUNT_BIG(1) (450). |
| C7 | OWN(4) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:457 | Exists: LimitOne rewrites "SELECT " into "SELECT TOP (1) "; IdentityExists uses SELECT TOP (1) 1 (371). Aggregates: UNSURE, none in adapter. |
| C8 | UNSURE | src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:10 | Dialect.Read gives per-path JSON_VALUE/JSON_QUERY reads; no partial-read/projection API in adapter. Looked for Select/Project overrides; none. |
| C9 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:505 | ValidateRawRead -> shared RawSql.RequireReadOnlyBatchFence; read-only fenced session OpenReadOnlySession (84). |
| C10 | ABSENT | src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:127 | No CONTAINS()/FREETEXT/full-text index anywhere in the adapter (grep). Only LIKE for StartsWith/EndsWith/Contains. |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerEntityPlan.cs:20 | Schema = mapping.Container.Namespace.LastOrDefault() ?? options.Schema; name from shared mapping/IStorageNameResolver (SqlServerModule.cs:26). Naming capability: Casing AsIs, MaxIdentifierBytes 128 (SqlServerAdapterFactory.cs:155,158). No change after. |
| D2 | SHARED(IRelationalDdlExecutor) | src/Connectors/Data/SqlServer/Runtime/SqlServerDdlExecutor.cs:195 | Index name comes in as index.Name from orchestrator; PK constraint left unnamed (149). Aliases fixed: koan_element, koan_set, koan_member, item, savepoint koan_raw_ro. |
| D3 | OWN(1) | src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:147 | Quote: [x] with ] doubled; QuoteIdent delegates (38). Also inline [..] for DB name (SqlServerRepository.cs:418). |
| D4 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:418 | Values parameterized (SqlParameters). Concatenated: CREATE DATABASE name (418), OFFSET/FETCH ints (src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:463), DDL identifiers/literals (DdlExecutor:151-154,194-196), OUTPUT column (192), JSON path literals, inspector table name (Inspector:58,69,103). |
| D5 | SHARED(RelationalJsonPath.Literal) | src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:14 | storedSpelling:true; also JsonArrayOrderTerm (27) and JSON_MODIFY (SqlServerRepository.cs:312). |
| D6 | OWN(12) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:193 | INSERT text surgery: IndexOf(" VALUES") then Insert(OUTPUT clause) (193-194, 250-251); LimitOne prefix rewrite (457-459); EscapeLike 3x Replace (SqlServerDialect.cs:39); Literal/Quote Replace. |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:319 | Provision: shared Schema.EnsureCreated with SqlServerDdlExecutor (own Create 146-156: CREATE SCHEMA, CREATE TABLE guarded by OBJECT_ID). Triggered by Ready(plan) on first write (177). Missing DB created on 4060/18456-38 (402-422). |
| E2 | OWN(12) | src/Connectors/Data/SqlServer/Runtime/SqlServerDdlExecutor.cs:186 | CreateIndex: IF NOT EXISTS then CREATE [UNIQUE] INDEX over persisted computed columns; no try/catch, so SQL errors propagate. Policy for failure in orchestrator, not seen. |
| E3 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:345 | ValidateSchema -> shared Schema.Validate; Describe reads column presence and PK only (DdlExecutor:24-60, comment 47-50); DescribeCatalog full types/nullability (66-119). |
| E4 | MIX | src/Connectors/Data/SqlServer/SqlServerHealthContributor.cs:9 | : DataAdapterHealthContributorBase; ProbeSource opens connection, SELECT 1 (26-33). Factory Probe also SELECT 1 (62). |
| E5 | OWN(0) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:445 | Adapter holds no cache; only singletons: SqlServerRepositoryDialect.Instance, SqlServerStoreFeatures.Instance (StoreFeatures:8), static type map SqlTypes (JsonSet:31). Plan memo (BoundPlan) is in base, not read. |
| E6 | OWN(14) | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:425 | New SqlConnection per open, default SqlClient pooling; held/atomic unit uses Pooling=false (SqlServerAdapterFactory.cs:187). No retry code in adapter. |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerEntityPlan.cs:15 | Receives finished DataScopePlan (passed from base Scope, Repository:70); BuildManagedGuard call (Repository:260); SourcePlan.Demand (176); no EntityContext reads (grep). Own cross-scope write check: THROW 50001 (270-271,276-278). |
| F1 | OWN(8) | src/Connectors/Data/SqlServer/SqlServerAdapterFactory.cs:125 | ResolveRoute: source name, per-source Schema, read lanes, registry plan. Partition token policy N/lowercase, separator '#' (156-157). |
| F2 | ABSENT | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:260 | Managed guard built by base BuildManagedGuard; no soft delete, classification or field transform code in adapter (grep). |
| F3 | MIX | src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:308 | Entity JSON via plan.JsonParameter / ComparableScalarEncoding.EncodeComparand (shared). Own: Utf8JsonWriter set encoding (JsonSet:95-126), DateTime exactness (SqlServerDateTime:15). No converters. |
| F4 | OWN(40) | src/Connectors/Data/SqlServer/Runtime/SqlServerFailureClassifier.cs:43 | IDataFailureClassifier by number: 1205 deadlock, 2601/2627 unique conflict; no message matching. Repository also matches 2627, 50001, 4060/18456 by number. |
| F5 | MIX | src/Connectors/Data/SqlServer/SqlServerOptionsConfigurator.cs:24 | AdapterOptionsConfigurator base; reads Koan:Data:SqlServer:ConnectionString or ConnectionStrings:SqlServer, else Discover() via IServiceDiscoveryCoordinator (30s timeout, 42). Default "auto" (SqlServerOptions.cs:12) returned when none; AdapterConnectionResolver (shared) resolves route (Factory:131). |
| F5 | OWN(45) | src/Connectors/Data/SqlServer/Discovery/SqlServerDiscoveryAdapter.cs:24 | Builds connection string from mssql:// URL (67-83), database/userId/password from parameters or config, TrustServerCertificate=true (38); localhost mapped to 127.0.0.1 (76). |
| F6 | MIX | src/Connectors/Data/SqlServer/SqlServerOptionsConfigurator.cs:50 | Logs exception type name only. Discovery calls ReportNormalizationFailure(baseUrl, error) (DiscoveryAdapter:43), baseUrl may carry credentials; shared method not read. Module notes (SqlServerModule.cs:40) carry none. |
| F7 | MIX | src/Connectors/Data/SqlServer/SqlServerOptionsConfigurator.cs:41 | Reads KoanEnv.OrchestrationMode; no IsDevelopment/IsProduction/GetEnvironmentVariable (grep). AllowProductionDdl option (SqlServerOptions.cs:18) passed to schema policy. |

### G. What is left

G1 (store-specific spelling):
- UPDATE/IF @@ROWCOUNT/TRY-CATCH 2627 upsert batch: src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:262-271
- OUTPUT INSERTED identity capture spliced before VALUES: src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:192-194
- JSON_MODIFY/COALESCE(N'{}') partial update of nested paths: src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:303-312
- sys.dm_db_partition_stats estimated count: src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:225-229
- SAVE/ROLLBACK TRANSACTION savepoints, TRUNCATE TABLE, COUNT_BIG, TOP (1), OFFSET/FETCH: src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:449-463
- JSON_VALUE/JSON_QUERY reads and TRY_CONVERT type casts: src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:10-18,149-162
- OPENJSON array contains/length/set-membership/order: src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:57-122
- DateTime ISO-text operand in T-SQL (LEFT/SUBSTRING/zone): src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:99-106
- LIKE bracket escaping, no ESCAPE clause: src/Connectors/Data/SqlServer/Runtime/SqlServerDialect.cs:39,127-138
- datetime2(7) parameter binding: src/Connectors/Data/SqlServer/Runtime/SqlServerDateTime.cs:17-23
- OPENJSON WITH(...) typed set binding, real as mantissa/exponent: src/Connectors/Data/SqlServer/Runtime/SqlServerJsonSet.cs:23-29,83-87
- CREATE SCHEMA/TABLE/INDEX, persisted computed columns, type map: src/Connectors/Data/SqlServer/Runtime/SqlServerDdlExecutor.cs:146-198,238-258
- sys.* catalog queries and type families: src/Connectors/Data/SqlServer/Runtime/SqlServerDdlExecutor.cs:26-34,68-85,121-141
- Error numbers 1205/2601/2627/4060/18456/8003: src/Connectors/Data/SqlServer/Runtime/SqlServerFailureClassifier.cs:17-23
- sp_getapplock held transaction: src/Connectors/Data/SqlServer/SqlServerAdapterFactory.cs:217-221

G2 (reads as generic):
- Read-only session with savepoint-or-transaction rollback (about 80 lines): src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:84-164
- Insert-only flow with identity checks and conflict mapping (about 55 lines): src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:166-218
- Create-database-on-missing fallback (about 25 lines): src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:402-423
- Estimate-then-exact count fallback (about 15 lines): src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:231-233
- Same-type check and set encoding for id sets (about 25 lines): src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:468-503
- Group values by physical root for insert and update (about 30 lines): src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:289-316,377-397
- Transaction driver: unit key from datasource|catalog, dedicated connection (about 30 lines): src/Connectors/Data/SqlServer/SqlServerAdapterFactory.cs:165-199
- Route resolution, read-lane dictionary (about 22 lines): src/Connectors/Data/SqlServer/SqlServerAdapterFactory.cs:125-146
- Container list paging with take+1 and offset continuation (about 25 lines): src/Connectors/Data/SqlServer/Runtime/SqlServerInspector.cs:13-35,104-106
- Connection open/dispose-on-failure helper, repeated 3x: src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:425-438
- Discovery fallback to "auto" with try/catch (about 20 lines): src/Connectors/Data/SqlServer/SqlServerOptionsConfigurator.cs:32-53
- mssql:// URL to connection string with credential defaults (about 40 lines): src/Connectors/Data/SqlServer/Discovery/SqlServerDiscoveryAdapter.cs:24-46,67-83
- Generic same-type member check duplicated in Supports and Select: src/Connectors/Data/SqlServer/Runtime/SqlServerJsonSet.cs:44-54,57-62

G3 (surprises):
- Default credentials literal "Your_password123" and "sa" used when none configured: src/Connectors/Data/SqlServer/Discovery/SqlServerDiscoveryAdapter.cs:37
- Two parameter caps: MaximumParameters 2000 and StatementParameters 2098: src/Connectors/Data/SqlServer/Infrastructure/Constants.cs:6-8
- Repository catches UniqueConstraintViolation (2627) only; classifier also maps 2601: src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs:212
- Stray "///" line inside a doc comment: src/Connectors/Data/SqlServer/Runtime/SqlServerDdlExecutor.cs:183
- Describe() and Declare() both enumerate the same capability array: src/Connectors/Data/SqlServer/Runtime/SqlServerFeatures.cs:25,35
- Schema constant in Constants.Configuration (Constants.cs:23) is not read by the configurator; schema comes via GetSourceSetting "Schema" (Factory:133).
