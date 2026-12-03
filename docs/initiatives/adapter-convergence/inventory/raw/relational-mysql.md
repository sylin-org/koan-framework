MySQL — src/Connectors/Data/MySql — 2387 .cs lines (bin and obj excluded)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(498) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:18 | MySqlRepository<TEntity,TKey> : RelationalRepositoryBase<TEntity,TKey>; no interfaces of its own; nested dialect at :497 |
| A1 | OWN(628) | src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:19 | MySqlDdlExecutor : IRelationalDdlExecutor; largest type; Describe and DescribeCatalog both present |
| A1 | OWN(209) | src/Connectors/Data/MySql/MySqlAdapterFactory.cs:27 | MySqlAdapterFactory; no base class; seven interfaces including IDisposable and IAsyncDisposable |
| A1 | OWN(121) | src/Connectors/Data/MySql/Runtime/MySqlLexical.cs:15 | static MySqlLexical; no base or interfaces; lexical column, stamp and query sanitizer |
| A1 | OWN(117) | src/Connectors/Data/MySql/Runtime/MySqlInspector.cs:7 | MySqlInspector : IDataSourceInspectorAdapter; container listing, describe and sample |
| A2 | MIX | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:18 | Base RelationalRepositoryBase is shared; overrides ProviderName, Describe, OpenConnection, OpenReadOnlySession, Provision, ValidateSchema, UpsertCore, Insert, BuildUpdateSet and 8 more |
| A2 | N/A | src/Connectors/Data/MySql/MySqlAdapterFactory.cs:27 | Factory has no base class and overrides nothing; it implements its interfaces directly |
| A3 | OWN(9) | src/Connectors/Data/MySql/MySqlAdapterFactory.cs:27 | Factory implements IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup, IAtomicCommitProvider, IHeldTransactionProvider |
| A3 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:497 | Nested MySqlRepositoryDialect implements IRelationalRepositoryDialect |
| A3 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlInspector.cs:7 | MySqlInspector implements IDataSourceInspectorAdapter |
| A3 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:19 | MySqlDdlExecutor implements IRelationalDdlExecutor |
| A3 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlDialect.cs:6 | MySqlDialect implements IRelationalMappingDialect |
| A3 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlStoreFeatures.cs:6 | MySqlStoreFeatures implements IRelationalStoreFeatures |
| A3 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlFullTextDialect.cs:10 | MySqlFullTextDialect implements IRelationalFullTextDialect |
| A3 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlTransactionDriver.cs:16 | MySqlTransactionDriver implements IRelationalTransactionDriver |
| A3 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlFailureClassifier.cs:11 | MySqlFailureClassifier implements IDataFailureClassifier |
| A3 | OWN(1) | src/Connectors/Data/MySql/MySqlConnectionFactory.cs:7 | MySqlConnectionFactory implements IDataProviderConnectionFactory |
| A3 | OWN(1) | src/Connectors/Data/MySql/MySqlHealthContributor.cs:9 | Health contributor extends DataAdapterHealthContributorBase (shared) |
| A3 | OWN(1) | src/Connectors/Data/MySql/Discovery/MySqlDiscoveryAdapter.cs:10 | Discovery adapter extends ServiceDiscoveryAdapterBase (shared) |
| A3 | OWN(1) | src/Connectors/Data/MySql/MySqlOptionsConfigurator.cs:12 | Configurator extends AdapterOptionsConfigurator<MySqlOptions> (shared) |
| A3 | OWN(1) | src/Connectors/Data/MySql/Initialization/MySqlModule.cs:21 | MySqlModule extends KoanModule |
| A4 | OWN(12) | src/Connectors/Data/MySql/Runtime/MySqlFeatures.cs:11 | Declares Persistency, Query.Linq/String/Filter/Lexical, Write.BulkUpsert/BulkDelete/AtomicBatch/AtomicCommit/HeldTransaction/FastRemove/ConditionalDelete/InsertOnly, Isolation.* |
| A4 | OWN(12) | src/Connectors/Data/MySql/Runtime/MySqlFeatures.cs:33 | Describe adds Schema.Investigation, Schema.ColumnsLayout, Query.Filter with MaximumSetMembers 10000, Query.FilterExecution Native |
| A4 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlFeatures.cs:37 | Describe removes Write.ConditionalReplace when UseAffectedRows is true |
| A4 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:50 | SupportsConditionalWrite = !UseAffectedRows (also :42) |
| A4 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:53 | GuardDeletesWithManagedScope = true |
| A4 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:59 | JsonTextColumnsQueryable = true |
| A4 | OWN(6) | src/Connectors/Data/MySql/Runtime/MySqlStoreFeatures.cs:14 | JsonFunctions, PersistedComputedColumns, MappedIndexes, RewriteFreeExpressionIndexes, LexicalIndex true; NativeTtl false |
| A4 | OWN(4) | src/Connectors/Data/MySql/MySqlAdapterFactory.cs:64 | DescribeSource: RegisteredRecords, RegisteredScalar, four inspection flags, EnforcesReadLanes true |
| A4 | OWN(12) | src/Connectors/Data/MySql/MySqlAdapterFactory.cs:161 | StorageNamingCapability: Casing AsIs, PartitionSeparator #, Partition GUID N lowercase, MaxIdentifierBytes 64 |
| A4 | OWN(4) | src/Connectors/Data/MySql/Runtime/MySqlInspector.cs:9 | Inspector Capabilities: ListContainers, ResolveAddress, DescribeContainer, SampleRecords |
| A4 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlFullTextDialect.cs:16 | HasNativeSnippet = false |
| B1 | OWN(40) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:228 | Generated key: INSERT then LAST_INSERT_ID. Otherwise INSERT ... ON DUPLICATE KEY UPDATE. Managed scope reads then writes in a transaction. |
| B2 | OWN(41) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:269 | Duplicate 1062 with identity present returns Conflict outcome; otherwise rethrows. Affected rows other than 1 throw InvalidOperationException. |
| B3 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlFeatures.cs:17 | No bulk method in adapter; BulkUpsert capability declared. Shared bulk path not read; chunk size unknown. |
| B4 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:18 | Delete one: no delete member in adapter files. Shared delete path not read. |
| B4 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:18 | Delete many by id: no member in adapter files. Shared path not read. |
| B4 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:18 | Delete by predicate: no member in adapter files. Shared path not read. |
| B4 | MIX | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:499 | Delete all: FastClearVerb = TRUNCATE TABLE (one line, own); the shared caller is not read. |
| B5 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:50 | Gate only: conditional write enabled when UseAffectedRows is false (:42). ReplaceIf and DeleteIf statements live in shared base, not read. |
| B6 | MIX | src/Connectors/Data/MySql/Runtime/MySqlAdapterFactory.cs:36 | SHARED RelationalTransactionHub; OWN MySqlTransactionDriver (94 lines): unpooled dedicated connection, GET_LOCK for held units. Session passed via session.WithTransaction (repo:249). |
| B7 | OWN(10) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:286 | Integer identity: AUTO_INCREMENT (DdlExecutor:329-331), read back with LAST_INSERT_ID. Guid is char(36) (DdlExecutor:622). Other keys are caller-assigned. |
| B8 | ABSENT | src/Connectors/Data/MySql/Runtime/MySqlStoreFeatures.cs:27 | SupportsNativeTtl => false. No expiry code in adapter files. |
| C1 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:500 | MaximumIdentityTerms = 10,000. No get-by-id code in adapter. Whether shared code chunks the id set was not read. |
| C2 | MIX | src/Connectors/Data/MySql/Runtime/MySqlDialect.cs:46 | Own JSON fragments (JsonArrayContains, JsonArrayLength, JsonArrayElementLike); predicate translation is shared. Unsupported-filter behavior is not in adapter files. |
| C3 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlDialect.cs:49 | Null and missing-field meaning not in adapter files. JSON element match uses JSON_SEARCH with binary collation (:49-54). |
| C4 | MIX | src/Connectors/Data/MySql/Runtime/MySqlDialect.cs:17 | JsonArrayOrderTerm: own JSON_TABLE MAX/MIN subquery; NULL order matches in-memory sorter (:35). Plain column sort is shared. |
| C5 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlFullTextDialect.cs:37 | LIMIT and OFFSET only in lexical search. Default and maximum page size, and paging for plain reads, are not in adapter files. |
| C6 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlInspector.cs:65 | No AllStream or QueryStream in adapter. Sample returns a neutral reader for container sampling only. |
| C7 | MIX | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:383 | Own Exists helper (SELECT 1 ... LIMIT 1 FOR UPDATE) used by scoped writes. Count and aggregates not in adapter; JsonArrayLength at Dialect.cs:48. |
| C8 | UNSURE | src/Connectors/Data/MySql/Runtime/MySqlFullTextDialect.cs:29 | Lexical select uses shared plan.Select. General projection or partial read is not in adapter files. |
| C9 | MIX | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:505 | ValidateRawRead: single-statement and balanced-parentheses checks (RawSql, shared); read-only batch fence inside a hold. Read-only session at :109-161. |
| C10 | OWN(200) | src/Connectors/Data/MySql/Runtime/MySqlFullTextDialect.cs:18 | FULLTEXT MATCH AGAINST in BOOLEAN MODE over generated __koan_lexical LONGTEXT; query sanitizer MySqlLexical.Match (Lexical.cs:53). |
| D1 | MIX | src/Connectors/Data/MySql/MySqlAdapterFactory.cs:161 | Name computed by shared resolver (Initialization/MySqlModule.cs:27). Adapter declares Casing AsIs and 64-byte limit; no truncation code. Qualifier from EntityPlan.cs:20. |
| D2 | MIX | src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:54 | Index names via shared IdentifierComposer with 64-byte limit (:54-55). Lexical index named LX_ plus table (MySqlLexical.cs:26-27). PRIMARY KEY inline (DdlExecutor:295). |
| D3 | OWN(1) | src/Connectors/Data/MySql/Runtime/MySqlDialect.cs:56 | Quote doubles backticks. Also a separate inline replace for the database name in CREATE DATABASE (repo:450). |
| D4 | OWN(12) | src/Connectors/Data/MySql/Runtime/MySqlFullTextDialect.cs:37 | Values bound as @params. Concatenated: LIMIT and OFFSET integers (:37), JSON path literal (repo:338), escaped COMMENT literal (DdlExecutor:446), escaped database name (repo:450). |
| D5 | SHARED(RelationalJsonPath.Literal) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:338 | Called with backslashEscapes: true; also used in MySqlDialect.cs:12 and :25. |
| D6 | OWN(2) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:502 | FormatWhereClause doubles backslash in the ESCAPE clause. Replace on database name at :450. |
| E1 | MIX | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:163 | Provision: OpenOrCreate creates the database on 1049 (:436-454); table via shared Schema.EnsureCreated and DdlExecutor.Create (DdlExecutor:292). Trigger lives in shared Ready path, not read. |
| E2 | OWN(64) | src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:342 | Plain and UNIQUE B-tree indexes; FULLTEXT via lexical (:426). Existing name with different uniqueness or column count throws InvalidOperationException (:369-378). |
| E3 | MIX | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:187 | Schema.Validate is shared. Adapter Describe and ColumnMatches compare type, charset, collation, projection stamp (DdlExecutor:276); InnoDB check at :135. |
| E4 | MIX | src/Connectors/Data/MySql/MySqlHealthContributor.cs:26 | Probe SELECT 1 own (8 lines); base DataAdapterHealthContributorBase shared. Readiness config in MySqlOptions.cs:19. |
| E5 | MIX | src/Connectors/Data/MySql/MySqlAdapterFactory.cs:36 | Only long-lived memo: transaction hub (shared), disposed at :118-119. Other state is static or per-call (unique path set in DdlExecutor:46). No eviction. |
| E6 | OWN(12) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:93 | New MySqlConnection per call, default pooling. Transactions use unpooled connection (TxDriver:30). No retry; FullText ShouldRetry returns false (:52). |
| F1 | MIX | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:246 | Reads ManagedFieldWriteScope.Current and CurrentTransactionUnit (ambient). UpsertScoped appends the managed guard to the predicate (:357); guard builder is shared. |
| F2 | MIX | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:246 | Managed guard applied only in scoped upsert. No soft-delete or classification code found in adapter files. |
| F3 | SHARED(RelationalEntityPlan.JsonParameter) | src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:337 | Nested values via inherited JsonParameter and NestedRoot. No serializer or own converters in adapter files. |
| F4 | OWN(24) | src/Connectors/Data/MySql/Runtime/MySqlFailureClassifier.cs:17 | Only 1062 classified, by number, to UniqueValueConflictException. Repo catches by number at :303 and :368. No message-text matching. |
| F5 | MIX | src/Connectors/Data/MySql/MySqlOptionsConfigurator.cs:24 | Connection from config, then ConnectionStrings:MySql, then discovery with 500 ms timeout (:34-55), else literal auto. Auto is rejected at MySqlAdapterFactory.cs:137. Shared base and resolver. |
| F6 | MIX | src/Connectors/Data/MySql/Initialization/MySqlModule.cs:37 | Report emits version and one note. Discovery.cs:41 passes the raw connection string to a shared reporter; what it logs is not read. Discovery warning logs exception type name only. |
| F7 | SHARED(KoanEnv.OrchestrationMode) | src/Connectors/Data/MySql/MySqlOptionsConfigurator.cs:43 | Only environment read. No IsDevelopment, IsProduction or environment-variable reads in adapter files. |

G1. Store-specific spelling
- INSERT ... ON DUPLICATE KEY UPDATE: src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:264
- SELECT LAST_INSERT_ID(): src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:241
- SET TRANSACTION READ ONLY with savepoints: src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:143
- information_schema columns, key_column_usage, check_constraints (MariaDB JSON alias): src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:80-104
- TRUNCATE TABLE fast clear: src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:499
- JSON_SET, JSON_EXTRACT, JSON_UNQUOTE, JSON_TYPE, CAST AS SIGNED or UNSIGNED: src/Connectors/Data/MySql/Runtime/MySqlDialect.cs:12-14, 67-83
- JSON_TABLE with JSON_TYPE guard for ordering: src/Connectors/Data/MySql/Runtime/MySqlDialect.cs:32-34
- JSON_CONTAINS, JSON_LENGTH, JSON_SEARCH: src/Connectors/Data/MySql/Runtime/MySqlDialect.cs:46-54
- GET_LOCK and RELEASE_LOCK, plus Pooling=false for held connections: src/Connectors/Data/MySql/Runtime/MySqlTransactionDriver.cs:30, 57-60, 86
- ALTER TABLE MODIFY COLUMN with GENERATED ALWAYS AS ... STORED and COMMENT stamp: src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:309-326
- CREATE FULLTEXT INDEX and MATCH AGAINST IN BOOLEAN MODE: src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:451-453 and src/Connectors/Data/MySql/Runtime/MySqlFullTextDialect.cs:29-34
- CONCAT_WS for lexical text: src/Connectors/Data/MySql/Runtime/MySqlLexical.cs:34
- ENGINE=InnoDB requirement: src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:298 and :135
- AUTO_INCREMENT, utf8mb4_bin, LONGTEXT with 255-character key prefix: src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:329-331, 628, 631
- Error numbers 1062 and 1049: src/Connectors/Data/MySql/Runtime/MySqlFailureClassifier.cs:13 and src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:442
- CREATE DATABASE IF NOT EXISTS: src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:449-450

G2. Generic logic (approximate lines)
- Describe and ColumnMatches schema comparison: src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:57-142, 276-290 (about 100)
- Index validation and reuse when name exists: src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:352-398 (about 47)
- Lexical stamp compare and recreate: src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:426-466 (about 40)
- Read-only session with savepoint rollback: src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:109-161, 456-479 (about 75)
- Managed-scope upsert: update, exists check, retry on duplicate: src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:346-381 (about 36)
- Insert outcome mapping with duplicate check: src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:269-309 (about 41)
- OpenOrCreate database provisioning: src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:436-454 (about 19)
- Connection string normalization from mysql:// URI: src/Connectors/Data/MySql/MySqlConnectionStrings.cs:7-53 (about 47)
- Held-transaction lock acquire, begin, release: src/Connectors/Data/MySql/Runtime/MySqlTransactionDriver.cs:47-93 (about 47)
- Lexical query sanitizer: src/Connectors/Data/MySql/Runtime/MySqlLexical.cs:53-135 (about 83)
- Nested JSON_SET update expression: src/Connectors/Data/MySql/Runtime/MySqlRepository.cs:311-344 (about 34)
- Database precedence across sources: src/Connectors/Data/MySql/MySqlAdapterFactory.cs:185-235 (about 50)
- Discovery treats 1049 as healthy: src/Connectors/Data/MySql/Discovery/MySqlDiscoveryAdapter.cs:46-63 (about 18)
- Container paging by offset continuation: src/Connectors/Data/MySql/Runtime/MySqlInspector.cs:13-36 (about 24)
- Same SELECT 1 probe in three places: src/Connectors/Data/MySql/MySqlAdapterFactory.cs:53-61, src/Connectors/Data/MySql/MySqlHealthContributor.cs:26-33, src/Connectors/Data/MySql/Discovery/MySqlDiscoveryAdapter.cs:50-55 (about 10 each)

G3. Surprises
- DescribeCatalog repeats Describe almost line for line (src/Connectors/Data/MySql/Runtime/MySqlDdlExecutor.cs:57-142 and :149-240); it differs by extra columns and the family mapping.
- Describe reads the JSON flag with Convert.ToBoolean without culture (DdlExecutor.cs:121); DescribeCatalog passes InvariantCulture (:207).
- Module.Report takes configuration and environment parameters that its body does not use (src/Connectors/Data/MySql/Initialization/MySqlModule.cs:37-41).
- MySqlOptions.Readiness (MySqlOptions.cs:19) is not referenced in adapter files; the consumer is in the shared base.
- A comment block at src/Connectors/Data/MySql/Runtime/MySqlStoreFeatures.cs:35-38 describes behavior with no member attached.
- No TODO, HACK or FIXME found in the adapter directory.
