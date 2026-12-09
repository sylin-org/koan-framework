DuckDb | src/Connectors/Data/DuckDb (DuckDb.Native excluded) | 3583 .cs lines (obj/ excluded)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 DuckDbDdlExecutor 860 | OWN(860) | Runtime/DuckDbDdlExecutor.cs:25 | Primary ctor; IRelationalDdlExecutor, IAsyncDisposable; about 370 lines are an index-SQL tokenizer. |
| A1 DuckDbAnalyticsProjectionSink 698 | OWN(698) | Runtime/DuckDbAnalyticsProjectionSink.cs:15 | IAnalyticsProjectionSink, IAnalyticsChangeTracking, IAnalyticsParquetExport; no base class. |
| A1 DuckDbRepository 517 | MIX | Runtime/DuckDbRepository.cs:20 | Base RelationalRepositoryBase<TEntity,TKey>; no interfaces on the type itself. |
| A1 DuckDbConnections 465 | OWN(465) | Runtime/DuckDbConnections.cs:23 | IDisposable, IAsyncDisposable; embeds DuckDbTransactionDriver (IRelationalTransactionDriver) and ExtensionLoadingConnection. |
| A1 DuckDbAdapterFactory 170 | OWN(170) | DuckDbAdapterFactory.cs:28 | IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup, IAtomicCommitProvider, IHeldTransactionProvider. |
| A1 DuckDbInspector 154 | OWN(147) | Runtime/DuckDbInspector.cs:8 | IDataSourceInspectorAdapter, IDataSourceStatusInspector. Over 100 lines; no base class. |
| A1 DuckDbOptionsSetup 103 | OWN(100) | DuckDbOptionsSetup.cs:9 | IConfigureOptions<DuckDbOptions>; no base class. |
| A2 repository base and overrides | MIX | Runtime/DuckDbRepository.cs:50 | Overrides ProviderName, RepositoryDialect, Describe, JsonTextColumnsQueryable, DescribeCatalog, Insert, ResolveTableName, DefaultStorageAddress, ValidateDeclaredMapping, CreateEntityPlan, CurrentTransactionUnit, OpenConnection, OpenReadOnlySession, Provision, ValidateSchema, Validate, UpsertCore, UpsertManyCore, BuildUpdateSet. |
| A2 factory type | OWN(170) | DuckDbAdapterFactory.cs:28 | No base class (sealed, interfaces only). Members: Probe, DescribeSource, CreateSource, BeginAtomicCommit, BeginHeld, Create, ResolveStoreIdentity, ResolveRoute, GetNamingCapability. |
| A2 plan and dialect bases | MIX | Runtime/DuckDbEntityPlan.cs:14 | DuckDbEntityPlan : RelationalEntityPlan<TEntity,TKey,DuckDbDialect>; overrides Project, EncodeScalar, ReadColumnValue, Hydrate. DuckDbDialect : IRelationalMappingDialect. |
| A3 capability interfaces | OWN(0) | DuckDbAdapterFactory.cs:28-33 | Factory: IAtomicCommitProvider, IHeldTransactionProvider, IDataSourceIntegrationFactory, IDataAdapterSetup. Repository type declares none; any come through the base (UNSURE which). |
| A3 other contracts | OWN | Runtime/DuckDbRepository.cs:486; DuckDbStoreFeatures.cs:6; DuckDbFailureClassifier.cs:12 | Nested DuckDbRepositoryDialect : IRelationalRepositoryDialect; DuckDbStoreFeatures : IRelationalStoreFeatures; DuckDbFailureClassifier : IDataFailureClassifier. |
| A4 declared caps | OWN(20) | Runtime/DuckDbFeatures.cs:11-31 | Persistency, Query.{Linq,String,ProviderBoundedPaging,Filter,FilterExecution}, Write.{BulkUpsert,BulkDelete,AtomicBatch,AtomicCommit,HeldTransaction,FastRemove,ConditionalReplace,ConditionalDelete,InsertOnly}, Isolation.{RowScoped,ContainerScoped,DatabaseScoped}. |
| A4 Describe extras | OWN(8) | Runtime/DuckDbFeatures.cs:45-49 | Adds Schema.Investigation, Schema.ColumnsLayout; Filter with MaximumSetMembers=30000; FilterExecutionKind.Native. |
| A4 store features | OWN(8) | Runtime/DuckDbStoreFeatures.cs:14-32 | SupportsJsonFunctions=true, SupportsMappedIndexes=true; PersistedComputedColumns, RewriteFreeExpressionIndexes, NativeTtl all false. |
| A4 dialect values | OWN | Runtime/DuckDbRepository.cs:489-495 | ParameterPrefix "$", StripParameterSigil true, RowAlias koan_row, FastClearVerb "DELETE FROM", SupportsSavepoints false, MaximumIdentityTerms 4096. |
| A4 source integration | OWN | DuckDbAdapterFactory.cs:83-88 | RegisteredRecords|RegisteredScalar; List/Resolve/Describe/Sample; language "sql"; enforcesReadLanes true. |
| A4 naming capability | OWN(10) | DuckDbAdapterFactory.cs:158-169 | Casing AsIs, PartitionSeparator '#', Partition=Default; Style and Separator from options (FullNamespace, "."). |
| B1 save one | OWN(60) | Runtime/DuckDbRepository.cs:422-426 | Native INSERT ... ON CONFLICT (keys) DO UPDATE SET (DO NOTHING if no value columns). Generated id: plain INSERT ... RETURNING. |
| B2 insert-only duplicate | OWN(30) | Runtime/DuckDbRepository.cs:283-290 | ON CONFLICT DO NOTHING; affected 0 plus IdentityExists returns MutationOutcome.Conflict / NotCommitted; no throw. Default id without Generated throws NotSupportedException (:77). |
| B3 save many | MIX | Runtime/DuckDbRepository.cs:206-225 | Chunk = min(4096 rows, 30000 / params per item). Native multi-row INSERT...ON CONFLICT per chunk; per-row loop with RETURNING when generated ids or managed-field guards. No per-item outcome returned; atomicity comes from caller unit (UNSURE). |
| B4 delete one / many by id | SHARED(RelationalRepositoryBase) | Runtime/DuckDbRepository.cs:20 | Not overridden. Adapter supplies only MaximumIdentityTerms=4096 (:495). Statement shape unread. |
| B4 delete by predicate | MIX | Runtime/DuckDbRepository.cs:502-503 | Shared base builds it; adapter rewrites "koan_row." to the qualified table via string Replace for write conditions. |
| B4 delete all | MIX | Runtime/DuckDbRepository.cs:493 | FastClearVerb "DELETE FROM"; base chooses when to use it. No TRUNCATE. |
| B5 conditional write | UNSURE | Runtime/DuckDbFeatures.cs:25-26 | ConditionalReplace/ConditionalDelete declared; no implementation in adapter directory; looked for ReplaceIf/DeleteIf/version overrides. Managed-field guard is a native WHERE on upsert (DuckDbRepository.cs:427-439). |
| B6 transaction / unit | MIX | Runtime/DuckDbConnections.cs:41,357-372 | RelationalTransactionHub + own DuckDbTransactionDriver; ambient unit via CurrentUnit(connection,source); repository reads it in CurrentTransactionUnit. Held tx has no lock (ReleaseLock null, :415). Savepoints false. |
| B7 key generation | MIX | Runtime/DuckDbDdlExecutor.cs:250-256 | Single generated key: CREATE SEQUENCE koan_seq_<table>_<col> + DEFAULT nextval; store generates; RETURNING read back, plan.AssignGenerated. Non-generated key supplied by caller. |
| B8 expiry / TTL | ABSENT | Runtime/DuckDbStoreFeatures.cs:32 | SupportsNativeTtl=false; no sweep code in adapter. |
| C1 get / get many | SHARED(RelationalRepositoryBase) | Runtime/DuckDbRepository.cs:20 | Not overridden. IdentityExists builds identity predicate with shared BuildIdentityPredicate (:300). Id-set chunk size: MaximumIdentityTerms 4096 (:495). |
| C2 filter translation | MIX | Runtime/DuckDbFeatures.cs:49 | Dialect supplies JSON read/array/like fragments; FilterExecutionKind.Native, MaximumSetMembers 30000, sliced by Koan (:38). Behavior for untranslatable filter not in adapter. |
| C3 filter meaning | UNSURE | Runtime/DuckDbDialect.cs:22-25 | Only fact in adapter: array-element LIKE is case-sensitive (comment). Null equality and not-equal over missing fields not in adapter; looked in dialect and repository. |
| C4 sort | MIX | Runtime/DuckDbRepository.cs:499-500 | Pushed down; term is "ASC NULLS FIRST" / "DESC NULLS LAST" to match framework sorter. Array order term repeats it (DuckDbDialect.cs:76). Tie-break not in adapter. |
| C5 paging | UNSURE | Runtime/DuckDbFeatures.cs:16 | ProviderBoundedPaging declared; no paging code in the repository or dialect. Defaults and maximum are in shared layer. |
| C6 streaming | UNSURE | Runtime/DuckDbRepository.cs:20 | No AllStream/QueryStream override. Inspector.Sample uses a reader (DuckDbInspector.cs:113) for a different surface. |
| C7 count / exists / aggregates | UNSURE | Runtime/DuckDbRepository.cs:20 | No override; json array aggregate MIN/MAX order term is own (DuckDbDialect.cs:75). |
| C8 projection / partial read | UNSURE | Runtime/DuckDbRepository.cs:20 | No override or select-list code found in adapter. |
| C9 raw query | MIX | Runtime/DuckDbRepository.cs:505-515 | ValidateRawRead: held unit uses RawSql.RequireReadOnlyBatchFence; else RequireSingleStatement + RequireBalancedParentheses; read-only session via BEGIN TRANSACTION READ ONLY (:123-148). |
| C10 text / lexical search | ABSENT | Runtime/DuckDbFeatures.cs:15 | Query.String capability only; no FTS, regex or ILIKE code in adapter. |
| D1 storage name | MIX | Runtime/DuckDbRepository.cs:86-87 | Calls factory ResolveStorage(type, EntityContext.Current?.Partition) via INamingProvider; naming capability own (DuckDbAdapterFactory.cs:158). No post-change in adapter; Casing AsIs. |
| D2 secondary names | MIX | Runtime/DuckDbDdlExecutor.cs:251 | Index name arrives from orchestrator (index.Name). Sequence koan_seq_{table}_{col} own. Analytics tables mat_{stem40}_{sha12}, stg_ prefix own (Sink:615-648). Index names are schema-wide (:341). |
| D3 identifier quoting | OWN(2) | Runtime/DuckDbDialect.cs:79 | Double quotes with "" escape. Same function duplicated in Sink :650. |
| D4 values in query text | OWN | Runtime/DuckDbDdlExecutor.cs:256 | Values are parameters except: sequence name in nextval('..') unescaped (:256); LIMIT/OFFSET ints (Sink:415,504,448,476); extension names in INSTALL/LOAD, identifier-checked (Connections:300,328); COPY target path with '' escape (Sink:687); json_merge_patch '{}' literal. |
| D5 field / JSON path | SHARED(RelationalJsonPath.Literal, SqlLiteral) | Runtime/DuckDbDialect.cs:41 | Dialect.Read wraps it in -> / ->> with CAST; patch objects use SqlLiteral (Repository:477). Dictionary keys: not handled in adapter. |
| D6 string surgery | OWN | Runtime/DuckDbRepository.cs:372-393 | MultiRowUpsert IndexOf/slice on built INSERT text; Replace("koan_row.") at Repository:436,503 and DdlExecutor:286; connection string Replace at Connections:121; index SQL tokenizer DdlExecutor:460-831. |
| E1 provisioning | MIX | Runtime/DuckDbRepository.cs:150-156 | Provision calls Schema.EnsureCreated(plan, ddl, features, policy); Insert calls Ready(plan) before write (:81). Executor steps: CREATE SEQUENCE/TABLE IF NOT EXISTS, ADD COLUMN IF NOT EXISTS, CREATE INDEX. Startup trigger not in adapter. |
| E2 index creation | OWN(80) | Runtime/DuckDbDdlExecutor.cs:277-356 | Unique and plain expression indexes. Compares normalized SQL via duckdb_indexes(); stale -> DROP+CREATE in one batch; other-table owner throws InvalidOperationException; failures not caught. |
| E3 existing container validation | MIX | Runtime/DuckDbRepository.cs:168-183 | Schema.Validate shared; adapter throws CreateSchemaMismatchException for unreachable DB or non-serviceable shape. Describe lists column names only (types null, DdlExecutor:113). |
| E4 readiness / health | MIX | DuckDbHealthContributor.cs:10,30-48 | Base DataAdapterHealthContributorBase; ProbeSource SELECT 1 non-creating; managed file absent under existing directory is not a fault. Inspector.Status separate probe (:18). |
| E5 caches and memos | OWN | Runtime/DuckDbConnections.cs:32,151 | _keepers: per source+string, cap 256, freed on dispose. Plans cap 512 passed to base (Repository:42). Sink _ensuredRecipes unbounded, no invalidation (:35). AsyncLocal index metrics (DdlExecutor:33). |
| E6 connection lifetime / retry | OWN | Runtime/DuckDbConnections.cs:59-73 | New DuckDBConnection per operation, no pool (Pooling/Cache keys stripped :203); engine shared per path in process. Keeper holds scratch DB open. No retry. Hold wait 30 s (:25). |
| F1 scoping | MIX | Runtime/DuckDbRepository.cs:87,93,202,318 | Reads EntityContext.Current?.Partition (table name), Scope.For(type), ManagedFieldRegistry, ManagedFieldWriteScope.Current; route.Policy Access/StorageLifecycle; DataScopePlan into plan (:100). |
| F2 managed fields etc. | MIX | Runtime/DuckDbRepository.cs:427-440 | Managed-field write guard: "WHERE path = $value" appended to ON CONFLICT; affected 0 throws "cross-scope write". Explicit mapping with managed fields rejected (:94). Soft delete, classification: none in adapter. |
| F3 serialization | MIX | Runtime/DuckDbRepository.cs:245,416 | Structured roots bound as json($p) text via plan.Parameter/JsonParameter; EnumStorageEncoding, ComparableScalarEncoding shared. Own: BLOB stream drain (EntityPlan:50), TimestampTz read (EntityPlan:80). STJ for constraint names (DdlExecutor:130). |
| F4 failure mapping | OWN(15) | Runtime/DuckDbFailureClassifier.cs:16 | DuckDBException ErrorType.Constraint -> UniqueValueConflictException code, Conflict, NotCommitted. No message matching there; other native errors unmapped in adapter. |
| F5 options, resolution, auto | MIX | DuckDbAdapterFactory.cs:142 | AdapterConnectionResolver.ResolveRoutedConnection shared; OptionsSetup (:11-69) own, "auto" -> Data Source=.koan/data/Koan.duckdb. Relative paths anchored to content root. No discovery probe. |
| F6 logs / facts / provenance | OWN | Runtime/DuckDbConnections.cs:277 | Only log: LogWarning on connection parse failure, both fields passed through Redaction.DeIdentify. Module provenance connection string MustSanitize (DuckDbModule.cs:27). Inspector reason uses hash of error message (:42). |
| F7 environment reads | ABSENT | Runtime/DuckDbConnections.cs:39 | No IsDevelopment/IsProduction/env var reads; IHostEnvironment used only for ContentRootPath. AllowProductionDdl = DdlPolicy==AutoCreate (OptionsSetup:43). |

### G. What is left

G1 Store-specific spelling:
- Upsert/insert shapes: INSERT ... VALUES ... ON CONFLICT DO UPDATE/NOTHING, RETURNING, excluded alias: Runtime/DuckDbRepository.cs:395-442
- json_merge_patch / json_object / json_extract for nested merges, no json_set: Runtime/DuckDbRepository.cs:227-261,444-479
- NULLS FIRST/LAST ordering term: Runtime/DuckDbRepository.cs:499; Runtime/DuckDbDialect.cs:76
- json_each EXISTS fragments, ->, ->>, json_type, json_array_length: Runtime/DuckDbDialect.cs:19-77
- CAST AS DOUBLE/BOOLEAN reads: Runtime/DuckDbDialect.cs:46-52
- Type mapping CLR to DuckDB (JSON, BLOB, REAL, DOUBLE, SMALLINT, INTEGER, BIGINT, TIMESTAMP, VARCHAR): Runtime/DuckDbDdlExecutor.cs:833-846
- Catalog reads: information_schema.columns, duckdb_constraints(), duckdb_indexes(): Runtime/DuckDbDdlExecutor.cs:104,125,427
- Family map of DuckDB type names: Runtime/DuckDbDdlExecutor.cs:213-239
- Sequence identity: CREATE SEQUENCE + DEFAULT nextval + RETURNING: Runtime/DuckDbDdlExecutor.cs:250-256
- BEGIN TRANSACTION READ ONLY fence and shim: Runtime/DuckDbRepository.cs:133; Runtime/ReadOnlyDuckDbTransaction.cs:12
- Constraint ErrorType classification: Runtime/DuckDbFailureClassifier.cs:16
- BLOB UnmanagedMemoryStream drain; TimestampTz as DateTimeOffset: Runtime/DuckDbEntityPlan.cs:50-85
- Scratch-file in-memory emulation, per-path engine instance, extension LOAD per connection: Runtime/DuckDbConnections.cs:148,290
- Engine settings in connection string (memory_limit, threads, access_mode, autoinstall): Runtime/DuckDbConnections.cs:124-139
- Appender bulk path and COPY ... FORMAT PARQUET: Runtime/DuckDbAnalyticsProjectionSink.cs:325,687

G2 Logic that reads as generic:
- Row chunking by min(rows, params/perItem): Runtime/DuckDbRepository.cs:206-225 (~20)
- Multi-row upsert assembled by splicing built statements: Runtime/DuckDbRepository.cs:372-393 (~22)
- Insert-only conflict detection (affected 0 then existence check): Runtime/DuckDbRepository.cs:263-303 (~40)
- Upsert/insert assembly with managed guards: Runtime/DuckDbRepository.cs:395-470 (~75)
- Describe and DescribeCatalog unreachable-database handling, duplicated: Runtime/DuckDbDdlExecutor.cs:71-210 (~140)
- Index ensure: owner check, equivalence, drop-and-create, metrics: Runtime/DuckDbDdlExecutor.cs:277-383 (~105)
- Tokenizer and canonical form for index SQL: Runtime/DuckDbDdlExecutor.cs:460-831 (~370)
- Connection string splitting, key stripping, validation: Runtime/DuckDbConnections.cs:185-281 (~100)
- Awaiting-provisioning check, repeated in factory probe, health, inspector: DuckDbHealthContributor.cs:57-75; DuckDbAdapterFactory.cs:60-71; Runtime/DuckDbInspector.cs:20-24 (~50)
- Extension allow-list wrapper connection: Runtime/DuckDbConnections.cs:290-344 (~55)
- Options setup helpers First/ReadEnum/ReadList: DuckDbOptionsSetup.cs:71-99 (~30)
- Unit key resolution and held-transaction driver: Runtime/DuckDbConnections.cs:374-421 (~48)
- Paged container listing with continuation: Runtime/DuckDbInspector.cs:50-75 (~26)
- Staging swap, chunked INSERT (500), ledger trim, facets/delta paging: Runtime/DuckDbAnalyticsProjectionSink.cs:174-299,391-559 (~290)
- Analytics table naming (slug + sha256): Runtime/DuckDbAnalyticsProjectionSink.cs:615-648 (~35)

G3 Surprises:
- Describe and DescribeCatalog repeat the same open/connection/PK logic: Runtime/DuckDbDdlExecutor.cs:71-134 vs 142-210
- Quote duplicated: Runtime/DuckDbDialect.cs:79 and Runtime/DuckDbAnalyticsProjectionSink.cs:650; DataSourceOf duplicated: Runtime/DuckDbConnections.cs:85 and Sink:600 (the Sink one is not quote-aware); BLOB stream drain duplicated: DuckDbEntityPlan.cs:50 and Sink:566
- JsonArrayElementLike ignores its literalParameter argument: Runtime/DuckDbDialect.cs:24
- BeginHeldTransaction ignores unitKey and waitTimeout and returns no lock, yet a hold-timeout exception factory exists: Runtime/DuckDbConnections.cs:408-420
- AllowProductionDdl is overwritten from DdlPolicy, so the public option cannot be set independently via configuration: DuckDbOptionsSetup.cs:43
- Sink EnsureCore creates koan_analytics_refresh, then EnsureBookkeeping creates it again: Runtime/DuckDbAnalyticsProjectionSink.cs:136-149 vs 86-100
- Inspector.Status reason uses error.Message.GetHashCode(), which varies per process: Runtime/DuckDbInspector.cs:42
- Test hooks in production type (EquivalentForTest, NormalizeIndexSqlForTest, EnsureIndexForTest): Runtime/DuckDbDdlExecutor.cs:62-64,301
- Sequence name interpolated into nextval('...') unescaped: Runtime/DuckDbDdlExecutor.cs:256
- Comments record unproven state: SupportsRewriteFreeExpressionIndexes false "while unproven" (Runtime/DuckDbStoreFeatures.cs:26); persisted computed columns never built (:17)
- DuckDbOptions.Readiness has no reader inside this directory: DuckDbOptions.cs:18
- DuckDbDdlExecutor.IndexCreations / IndexRebuilds counters: no reader inside this directory: Runtime/DuckDbDdlExecutor.cs:43-44
