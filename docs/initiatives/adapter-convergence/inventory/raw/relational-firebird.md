Firebird | src/Connectors/Data/Firebird | 2085 .cs lines (excludes obj/ generated files)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(494) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:18 | FirebirdRepository<TEntity,TKey>; base RelationalRepositoryBase; no direct interfaces |
| A1 | OWN(551) | src/Connectors/Data/Firebird/Runtime/FirebirdDdlExecutor.cs:34 | FirebirdDdlExecutor; implements IRelationalDdlExecutor |
| A1 | OWN(153) | src/Connectors/Data/Firebird/FirebirdAdapterFactory.cs:27 | FirebirdAdapterFactory; no base class; seven interfaces (see A3) |
| A1 | OWN(106) | src/Connectors/Data/Firebird/Runtime/FirebirdInspector.cs:7 | FirebirdInspector; implements IDataSourceInspectorAdapter |
| A2 | SHARED(RelationalRepositoryBase) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:18 | 14 overrides: connection, session, schema, upsert, insert, update-set; Describe at :48 |
| A2 | OWN(153) | src/Connectors/Data/Firebird/FirebirdAdapterFactory.cs:27 | No base class; overrides Dispose and DisposeAsync (:122-123) only |
| A3 | SHARED(IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup, IAtomicCommitProvider, IHeldTransactionProvider) | src/Connectors/Data/Firebird/FirebirdAdapterFactory.cs:27-34 | Factory also implements IDisposable and IAsyncDisposable |
| A3 | SHARED(RelationalRepositoryBase) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:18 | No I*Repository declared here; capability interfaces inherited from base (base not read) |
| A3 | SHARED(IRelationalDdlExecutor) | src/Connectors/Data/Firebird/Runtime/FirebirdDdlExecutor.cs:34 | Schema executor for create, alter, index, describe |
| A3 | SHARED(IDataSourceInspectorAdapter) | src/Connectors/Data/Firebird/Runtime/FirebirdInspector.cs:7 | Containers, resolve, describe, sample |
| A3 | SHARED(IRelationalMappingDialect) | src/Connectors/Data/Firebird/Runtime/FirebirdDialect.cs:18 | Quoting, read path, JSON-function refusals |
| A3 | SHARED(IRelationalRepositoryDialect) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:491 | Nested FirebirdRepositoryDialect: limit, paging, order, raw-read check |
| A3 | SHARED(IRelationalStoreFeatures) | src/Connectors/Data/Firebird/Runtime/FirebirdStoreFeatures.cs:6 | Store feature flags |
| A3 | SHARED(IRelationalTransactionDriver) | src/Connectors/Data/Firebird/Runtime/FirebirdTransactionDriver.cs:13 | Dedicated connections for atomic and held units |
| A3 | SHARED(IDataFailureClassifier) | src/Connectors/Data/Firebird/Runtime/FirebirdFailureClassifier.cs:11 | Duplicate codes to unique-value conflict |
| A3 | SHARED(IDataProviderConnectionFactory) | src/Connectors/Data/Firebird/FirebirdConnectionFactory.cs:7 | Connection creation by provider name |
| A3 | SHARED(DataAdapterHealthContributorBase) | src/Connectors/Data/Firebird/FirebirdHealthContributor.cs:9 | Readiness probe base |
| A3 | SHARED(ServiceDiscoveryAdapterBase) | src/Connectors/Data/Firebird/Discovery/FirebirdDiscoveryAdapter.cs:10 | Discovery adapter base |
| A3 | SHARED(AdapterOptionsConfigurator) | src/Connectors/Data/Firebird/FirebirdOptionsConfigurator.cs:12 | Configurator for FirebirdOptions |
| A3 | SHARED(IAdapterOptions) | src/Connectors/Data/Firebird/FirebirdOptions.cs:9 | Options type |
| A3 | SHARED(KoanModule) | src/Connectors/Data/Firebird/Initialization/FirebirdModule.cs:20 | Module registration and provenance |
| A4 | SHARED(DataCaps) | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:16 | 18 capability values in the All list, declared via claims and Describe |
| A4 | OWN(9) | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:60 | Describe adds Schema.Investigation, Schema.ColumnsLayout, Query.Filter, FilterExecution Native |
| A4 | OWN(16) | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:38 | Scalar-only filter set; NestedPaths false; IgnoreCase false; no collection operators; MaximumSetMembers 1000 |
| A4 | OWN(10) | src/Connectors/Data/Firebird/Runtime/FirebirdStoreFeatures.cs:15 | SupportsJsonFunctions, PersistedComputedColumns, NativeTtl false; MappedIndexes, RewriteFreeExpressionIndexes, ManagedFieldIndexParts true |
| A4 | OWN(7) | src/Connectors/Data/Firebird/FirebirdAdapterFactory.cs:64 | DescribeSource: registered records and scalar; list, resolve, describe, sample; sql; read lanes enforced |
| A4 | OWN(3) | src/Connectors/Data/Firebird/Runtime/FirebirdInspector.cs:9 | Capabilities: list, resolve, describe, sample |
| A4 | OWN(3) | src/Connectors/Data/Firebird/Runtime/FirebirdInspector.cs:85 | Traits Records and Physical; operations Describe, Sample, Query, Write |
| B1 | OWN(100) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:370 | UpsertCore (:174-213) and BuildInsert emit UPDATE OR INSERT ... MATCHING in one statement; reads only under managed scope |
| B2 | OWN(49) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:215 | Plain INSERT; duplicate re-reads identity: Conflict/NotCommitted if present, else rethrows; unassigned key without Generated throws |
| B3 | UNSURE | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:24 | Declares Write.BulkUpsert; no SaveMany override or chunking in adapter; base bulk path not read |
| B4 | SHARED(RelationalRepositoryBase) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:46 | Delete one: no override; GuardDeletesWithManagedScope true |
| B4 | SHARED(RelationalRepositoryBase) | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:25 | Delete many by id: no override; Write.BulkDelete declared |
| B4 | UNSURE | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:31 | Delete by predicate: no override; ConditionalDelete declared; statement built in base (not read) |
| B4 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:493 | Delete all: SHARED base path; OWN(1) FastClearVerb "DELETE FROM" |
| B5 | UNSURE | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:30 | ReplaceIf declared (ConditionalReplace); no ReplaceIf in adapter; scoped write uses FOR UPDATE WITH LOCK (FirebirdRepository.cs:350), not a version fence |
| B6 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:67 | SHARED(RelationalTransactionHub) units; OWN(60) FirebirdTransactionDriver.cs:13-60; session joins held unit via savepoint (:88-115) |
| B7 | OWN(15) | src/Connectors/Data/Firebird/Runtime/FirebirdDdlExecutor.cs:323 | Store IDENTITY only for one generated integer key (:523); other keys app-assigned; RETURNING reads value |
| B8 | ABSENT | src/Connectors/Data/Firebird/Runtime/FirebirdStoreFeatures.cs:27 | SupportsNativeTtl false; no sweep code in adapter |
| C1 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:494 | Get path inherited from RelationalRepositoryBase; OWN(1) MaximumIdentityTerms 1000 (Infrastructure/Constants.cs:6); chunking not in adapter |
| C2 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdDialect.cs:32 | SHARED translator; OWN(35) Read maps one segment to shadow column; deeper paths throw (:36); collection ops excluded (FirebirdFeatures.cs:11-12) |
| C3 | UNSURE | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:49 | Case-sensitive declared (IgnoreCase false); null and missing-field equality not in adapter; comparands encoded at FirebirdEntityPlan.cs:34 |
| C4 | OWN(2) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:497 | Order pushed to SQL: DESC NULLS LAST, ASC NULLS FIRST; identity tie-break not in adapter |
| C5 | OWN(1) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:496 | Offset paging ROWS offset+1 TO offset+size; default and maximum page size not set here; ProviderBoundedPaging declared (FirebirdFeatures.cs:21) |
| C6 | ABSENT | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:8 | Streaming not announced; no AllStream or QueryStream code; rejection claimed in comment only |
| C7 | UNSURE | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:342 | No Count, aggregate or public Exists override; private Exists (:342) is write-path only |
| C8 | UNSURE | src/Connectors/Data/Firebird/Runtime/FirebirdInspector.cs:64 | No projection in repository path; SELECT * appears only in inspector describe and sample |
| C9 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:500 | SHARED RawSql.RequireSingleStatement, RequireReadOnlyBatchFence, RequireBalancedParentheses; OWN(10) ValidateRawRead hook |
| C10 | ABSENT | src/Connectors/Data/Firebird/Runtime/FirebirdFeatures.cs:44 | No lexical search code; StartsWith, EndsWith, Contains only |
| D1 | MIX | src/Connectors/Data/Firebird/FirebirdAdapterFactory.cs:166 | Table name supplied by orchestrator (FirebirdDdlExecutor.cs:327); OWN(13) naming capability: AsIs casing, 63-byte limit |
| D2 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdDdlExecutor.cs:44 | SHARED IdentifierComposer.Compose; OWN(3) "_" policy, 63-byte limit; primary key unnamed (:326) |
| D3 | OWN(2) | src/Connectors/Data/Firebird/Runtime/FirebirdDialect.cs:64 | Double-quote wrap; embedded quotes doubled; used by DDL and DML |
| D4 | OWN(5) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:496 | Values bound as parameters; only literal ints in SQL: ROWS clauses (FirebirdRepository.cs:495-496, FirebirdInspector.cs:76) |
| D5 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdEntityPlan.cs:49 | SHARED RelationalEntityPlan.NestedRoot writes document; OWN(8) shadow names from segment 0 (:49-56); multi-segment refused (FirebirdDdlExecutor.cs:504-508) |
| D6 | OWN(3) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:495 | String appends to built SQL: ROWS 1 (:495), RETURNING (:190, :234); EscapeLike replaces on a fragment, not query text (FirebirdDialect.cs:28-30) |
| E1 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:141 | SHARED Schema.EnsureCreated; OWN(~280) FirebirdDdlExecutor.cs:81-370: create database if absent (:114), CREATE TABLE, ALTER ADD; triggered by Ready on first use (:226) |
| E2 | OWN(~100) | src/Connectors/Data/Firebird/Runtime/FirebirdDdlExecutor.cs:372 | Plain and UNIQUE only (:490); probe, no drop; owner, unique or key-count mismatch throws (:469-482); multi-segment refused (:504-508) |
| E3 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:153 | SHARED Schema.Validate; OWN(18) UnsupportedMultiSegmentIndexes (:431-448); describe reads columns and key only, definitions not compared |
| E4 | MIX | src/Connectors/Data/Firebird/FirebirdHealthContributor.cs:26 | SHARED DataAdapterHealthContributorBase; OWN(9) SELECT 1 FROM RDB$DATABASE (:32) |
| E5 | ABSENT | src/Connectors/Data/Firebird/Runtime/FirebirdDdlExecutor.cs:42 | No cache or memo; static DdlGate is a lock; _transactions hub (FirebirdAdapterFactory.cs:36) holds live units |
| E6 | OWN(20) | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:70 | New FbConnection per operation; unpooled dedicated connections for transactions (FirebirdTransactionDriver.cs:26); no retry; conflicts Never (FirebirdFailureClassifier.cs:38) |
| F1 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:203 | Reads ambient ManagedFieldWriteScope.Current (:203) and .Effective (:403); OWN(~40) UpsertScoped (:304-340) adds managed guard; fields from ManagedFieldRegistry (FirebirdEntityPlan.cs:62-63) |
| F2 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdDdlExecutor.cs:535 | Managed discriminators are VARCHAR(255) shadow columns; managed values encoded (FirebirdRepository.cs:410); soft delete and classification not in adapter |
| F3 | SHARED(ComparableScalarEncoding.EncodeComparand, RelationalEntityPlan.NestedRoot) | src/Connectors/Data/Firebird/Runtime/FirebirdEntityPlan.cs:34 | Document serializer and its options not in adapter (not read); no own converters |
| F4 | OWN(25) | src/Connectors/Data/Firebird/Runtime/FirebirdFailureClassifier.cs:16 | Matches ErrorCode and Errors[].Number to 335544665 and 335544349; no message-text matching; absent database by code 335544344 (FirebirdDdlExecutor.cs:554) |
| F5 | MIX | src/Connectors/Data/Firebird/Runtime/FirebirdAdapterFactory.cs:132 | SHARED AdapterConnectionResolver, IServiceDiscoveryCoordinator; OWN(~60): "auto" default (FirebirdOptions.cs:12), discovery fallback (FirebirdOptionsConfigurator.cs:36-48), "auto" throws at resolve (FirebirdAdapterFactory.cs:140-143) |
| F6 | OWN(3) | src/Connectors/Data/Firebird/FirebirdOptionsConfigurator.cs:52 | Logs exception type name only; provenance note is static text (FirebirdModule.cs:39); no connection string logged |
| F7 | SHARED(KoanEnv.OrchestrationMode) | src/Connectors/Data/Firebird/FirebirdOptionsConfigurator.cs:43 | No IsDevelopment, IsProduction or environment-variable reads in directory (grep) |

## G. What is left

G1 Store-specific spelling
- UPDATE OR INSERT ... MATCHING on identity columns (src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs:425-427)
- INSERT ... RETURNING for the generated identity (FirebirdRepository.cs:190, :234)
- FOR UPDATE WITH LOCK row probe (FirebirdRepository.cs:350)
- ROWS n and ROWS a TO b paging (FirebirdRepository.cs:495-496; FirebirdInspector.cs:26, :64, :76)
- DESC NULLS LAST and ASC NULLS FIRST order terms (FirebirdRepository.cs:498)
- Transaction behaviours Concurrency|Read (FirebirdRepository.cs:123) and Concurrency|Write|Wait (FirebirdTransactionDriver.cs:51)
- Savepoint SQL on the held connection (FirebirdRepository.cs:97, :456)
- RDB$RELATIONS, RDB$RELATION_FIELDS, RDB$FIELDS, RDB$RELATION_CONSTRAINTS, RDB$INDEX_SEGMENTS, RDB$INDICES reads (FirebirdDdlExecutor.cs:146-151, :209-223, :256-262, :428-434)
- RDB$FIELD_TYPE codes with subtype and scale mapping (FirebirdDdlExecutor.cs:273-314)
- GENERATED BY DEFAULT AS IDENTITY (FirebirdDdlExecutor.cs:523)
- FbConnection.CreateDatabase with pageSize 16384 and forcedWrites (FirebirdDdlExecutor.cs:114)
- Type spellings BLOB SUB_TYPE TEXT, CHAR CHARACTER SET OCTETS, VARCHAR(8191), DECIMAL(38, 10) (FirebirdDdlExecutor.cs:564-583)
- Error codes 335544665, 335544349, 335544344 (FirebirdFailureClassifier.cs:13-14; FirebirdDdlExecutor.cs:554)
- SELECT 1 FROM RDB$DATABASE probe (FirebirdHealthContributor.cs:32; FirebirdAdapterFactory.cs:59)
- Double-quote identifiers and @p parameter prefix (FirebirdDialect.cs:21, :64-65)

G2 Generic logic
- Upsert: generated versus keyed branch, managed-scope fallback (FirebirdRepository.cs:174-213, ~40 lines)
- Insert: duplicate detection, identity re-read, outcome mapping (FirebirdRepository.cs:215-263, ~49 lines)
- Scoped write: update, existence, cross-scope check, duplicate retry (FirebirdRepository.cs:304-340, ~37 lines)
- Insert column, parameter, shadow and managed assembly (FirebirdRepository.cs:370-429, ~60 lines)
- Update set grouping and nested root replacement (FirebirdRepository.cs:265-302, ~38 lines)
- Read-only session: savepoint join or owned transaction (FirebirdRepository.cs:88-139, ~52 lines)
- Multi-segment index validation finding (FirebirdRepository.cs:431-448, ~18 lines)
- Index probe, no-drop policy, mismatch refusal (FirebirdDdlExecutor.cs:442-493, ~52 lines)
- Column type classification by RDB$FIELD_TYPE (FirebirdDdlExecutor.cs:273-314, ~42 lines)
- CLR-to-store type mapping (FirebirdDdlExecutor.cs:564-583, ~20 lines)
- Shadow column derivation from mapping bindings (FirebirdEntityPlan.cs:44-67, ~24 lines)
- Connection and database resolution (FirebirdAdapterFactory.cs:132-164, ~33 lines)
- Discovery configuration and auto fallback (FirebirdOptionsConfigurator.cs:24-55, ~32 lines)
- URI to key-value connection string normalization (FirebirdConnectionStrings.cs:11-52, ~42 lines)
- Container paging with opaque numeric continuation (FirebirdInspector.cs:13-39, ~27 lines)
- DDL serialization gate and create-if-absent database (FirebirdDdlExecutor.cs:81-118, ~38 lines)

G3 Surprises
- DatabaseUnreachable is set at FirebirdDdlExecutor.cs:92 and :115 and read nowhere in this directory; the comment at :131 says callers read it.
- DdlGate (FirebirdDdlExecutor.cs:42) is a process-wide static semaphore, so schema work on every Firebird database serializes.
- Rollback helpers swallow DbException and InvalidOperationException without logging (FirebirdRepository.cs:470-472, :481-486).
- Health probe does not catch an absent database (FirebirdHealthContributor.cs:26-34); discovery treats the same error as healthy (FirebirdDiscoveryAdapter.cs:57-62).
- Discovery parameter application catches every exception and returns the base URL (FirebirdDiscoveryAdapter.cs:39-43).
- Sync-over-async on discovery: GetAwaiter().GetResult() (FirebirdOptionsConfigurator.cs:39-45).
- Describe and DescribeCatalog return null on any FbException at open, not only an absent database (FirebirdDdlExecutor.cs:127-133, :192-198).
- FirebirdDialect.JsonArrayOrderTerm returns null (FirebirdDialect.cs:42-47); grep finds no TODO, HACK or FIXME in the directory.
