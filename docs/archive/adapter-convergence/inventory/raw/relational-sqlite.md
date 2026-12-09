SQLite | src/Connectors/Data/Sqlite | 3018 .cs lines (20 files excl. obj; R=Runtime/SqliteRepository.cs, F=SqliteAdapterFactory.cs, C=Runtime/SqliteConnections.cs, D=Runtime/SqliteDdlExecutor.cs, X=Runtime/SqliteDialect.cs, L=Runtime/SqliteLexical.cs, FT=Runtime/SqliteFullTextDialect.cs, K=Infrastructure/Constants.cs; all under src/Connectors/Data/Sqlite/). Shared base types were not read; "inherited" means no override in the directory.

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(590) | R:21 | SqliteRepository: RelationalRepositoryBase; IMutationOutcomeRepository. Nested SqliteRepositoryDialect (R:547, ~55 lines) is below 100. |
| A1 | OWN(518) | D:27 | SqliteDdlExecutor: IRelationalDdlExecutor, IAsyncDisposable. |
| A1 | OWN(488) | C:21 | SqliteConnections: IDisposable, IAsyncDisposable; nested SqliteTransactionDriver : IRelationalTransactionDriver (C:218). |
| A1 | OWN(240) | X:10 | SqliteDialect: IRelationalMappingDialect. |
| A1 | OWN(213) | F:28 | SqliteAdapterFactory: IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup, IAtomicCommitProvider, IHeldTransactionProvider. |
| A1 | OWN(162) | Runtime/SqliteInspector.cs:8 | SqliteInspector: IDataSourceInspectorAdapter, IDataSourceStatusInspector. |
| A1 | OWN(114) | Initialization/SqliteModule.cs:19 | SqliteModule : KoanModule. |
| A1 | OWN(110) | SqliteHealthContributor.cs:12 | SqliteHealthContributor : DataAdapterHealthContributorBase. |
| A2 | MIX | R:21-59 | Repository overrides: Describe, JsonTextColumnsQueryable, DescribeCatalog, Insert, ResolveTableName, DefaultStorageAddress, ValidateDeclaredMapping, CreateEntityPlan, CurrentTransactionUnit, OpenConnection, OpenReadOnlySession, BeginLocalTransaction, Provision, ValidateSchema, Validate, HasLexicalIndexCore, UpsertCore, UpsertManyCore, BuildUpdateSet; supplies ProviderName, RepositoryDialect, StoreFeatures, FullTextDialect. |
| A2 | OWN(213) | F:28 | Factory has no base class; implements five interfaces; (INamingProvider)_factory cast at R:118 while F lists no INamingProvider, so it comes from an inherited interface (UNSURE which). |
| A3 | MIX | R:23 | IMutationOutcomeRepository via SqliteRepository; UpsertWithOutcome R:94. IDataRepository via RelationalRepositoryBase (inherited). |
| A3 | OWN(213) | F:28 | Factory: IAtomicCommitProvider (F:116), IHeldTransactionProvider (F:127), IDataSourceIntegrationFactory (F:95), IDataAdapterSetup (F:51). |
| A3 | OWN(20) | Runtime/SqliteFailureClassifier.cs:7 | IDataFailureClassifier. Also IDataProviderConnectionFactory (SqliteConnectionFactory.cs:7), IRelationalFullTextDialect (FT:11), IRelationalStoreFeatures (Runtime/SqliteStoreFeatures.cs:5). |
| A4 | OWN(25) | Runtime/SqliteFeatures.cs:11 | 20 DataCaps declared: Persistency, Query.{Linq,String,ProviderBoundedPaging,Filter,FilterExecution,Lexical}, Write.{BulkUpsert,BulkDelete,AtomicBatch,AtomicCommit,HeldTransaction,MutationOutcomes,FastRemove,ConditionalReplace,ConditionalDelete,InsertOnly}, Isolation.{RowScoped,ContainerScoped,DatabaseScoped}. |
| A4 | OWN(10) | Runtime/SqliteFeatures.cs:44 | Describe adds Schema.Investigation, Schema.ColumnsLayout, Filter with MaximumSetMembers=30000 (K:12), FilterExecution Native. Declare (line 35) and Describe both loop over All. |
| A4 | OWN(10) | Runtime/SqliteStoreFeatures.cs:11 | SupportsJsonFunctions true, SupportsPersistedComputedColumns false, SupportsMappedIndexes true, SupportsRewriteFreeExpressionIndexes true, SupportsManagedFieldIndexParts true, SupportsNativeTtl false, SupportsLexicalIndex true. |
| A4 | OWN(8) | R:551 | Repository dialect: RowAlias "koan_row", ConditionalUpdate/DeleteUsesRowAlias true, FastClearVerb "DELETE FROM", MaximumIdentityTerms 500. X:54 MaximumParameters 32766; X:17 ForeignValues DriverWritesTextScalars=true; FT:17 HasNativeSnippet true. F:88 enforcesReadLanes true. |
| B1 | MIX | R:258 | Native `INSERT ... ON CONFLICT (keys) DO UPDATE SET` built at R:473-521; generated key uses plain INSERT ... RETURNING. Save entry point inherited (UNSURE whether base calls UpsertCore directly); plan.Commands shared. |
| B2 | OWN(35) | R:334 | Insert: `INSERT OR ABORT`; PK code 1555 plus message-suffix match returns MutationResult Conflict/NotCommitted; other failures throw InvalidOperationException; default id without Generated throws NotSupportedException (R:82). |
| B3 | MIX | R:279 | Multi-row VALUES statement; chunk = min(4096, 30000/params per row) (K:11-12); sliced "inside its one transaction" (K:10, transaction opened outside the directory). Per-item RETURNING only when generated ids or managed-field scope (R:402,425). |
| B4 | SHARED(RelationalRepositoryBase) | R:21 | Delete one, delete many by id, delete by predicate: no override in directory. Delete many by id ids bound via json_each (R:563-575, OWN ~25). |
| B4 | MIX | R:554 | Delete all: only FastClearVerb "DELETE FROM" supplied; statement built outside directory. |
| B5 | MIX | R:552 | Adapter only sets ConditionalUpdate/DeleteUsesRowAlias=true; compare-and-set statement built in shared base (UNSURE: not in directory). Managed-field WHERE guard on ON CONFLICT DO UPDATE is OWN (R:505-517). |
| B6 | MIX | F:116 | BeginAtomicCommit/BeginHeld -> SqliteConnections.BeginUnit/BeginHeldUnit (C:186,199) -> shared RelationalTransactionHub; driver does BEGIN IMMEDIATE (C:236). Session carried ambiently: CurrentUnit (C:215), R:133. BeginLocalTransaction R:204. |
| B7 | MIX | D:215 | Single generated key becomes `INTEGER PRIMARY KEY AUTOINCREMENT` (store generates); read back with RETURNING (R:270) and plan.AssignGenerated (shared). Non-generated: caller must supply (R:82). Who generates Guid/string ids: UNSURE. |
| B8 | ABSENT | Runtime/SqliteStoreFeatures.cs:31 | SupportsNativeTtl false; no sweep code in directory. |
| C1 | MIX | R:555 | Get inherited (GetCore called at R:108). Id sets: OR of per-key terms capped at 500 (K:14), or one bound JSON array through json_each (R:571-573) when CanBindUnboundedIdentitySet. |
| C2 | SHARED(RelationalEntityPlan.Filter) | Runtime/SqliteEntityPlan.cs:40 | Adapter supplies dialect hooks (X:31-72, StringMatch X:130) and FilterExecution Native (Runtime/SqliteFeatures.cs:47). Behaviour on an unanswerable filter: UNSURE, not in directory. |
| C3 | MIX | X:130 | Strings: ordinal, case-sensitive via instr/substr/COLLATE BINARY (X:125-146,160); null value answers null (false). Equality with null and not-equal over missing: UNSURE (shared plan). |
| C4 | UNSURE | X:229 | Only array-element order term is own: NULL first ascending, last descending. Column sort pushdown and identity tie-break not in directory; looked in R and X. |
| C5 | UNSURE | FT:45 | Lexical search uses `LIMIT {query.Limit} OFFSET {query.Offset}` (ints interpolated). ProviderBoundedPaging declared (Runtime/SqliteFeatures.cs:14); default/maximum page size not in directory. Inspector uses offset continuation (Inspector:65,87). |
| C6 | UNSURE | R:21 | No streaming override in directory; behaviour is in inherited base (not read). |
| C7 | UNSURE | R:21 | No Count/Exists/aggregate override. Lexical indexed count own: `SELECT COUNT(1)` over `_docsize` (FT:63). |
| C8 | MIX | Runtime/SqliteEntityPlan.cs:40 | Project(root) override returns `koan_row."col"`; JSON path projection X:198-207 (json_extract, CAST AS NUMERIC for numeric/bool/TimeSpan). |
| C9 | MIX | R:156 | OpenReadOnlySession for raw reads: PRAGMA query_only ON on unpooled connection (or hold turn); not joined to atomic commit. Direct session factory C:58 ("Direct"). Source reads F:95-107. |
| C10 | MIX | FT:19 | FTS5 external-content table, `MATCH @match`, `-bm25()` score, snippet(); ORDER BY bm25 then identity. Query build L:74. Interface IRelationalFullTextDialect shared. |
| D1 | SHARED(INamingProvider.ResolveStorage) | R:117 | Table name from ResolveStorage(type, EntityContext partition, services); adapter changes nothing after. Naming capability F:201: style/separator options, Casing AsIs, partition separator '#'. |
| D2 | MIX | L:19 | Lexical: table+`__koan_lexical`, `_source`, `_docsize`, `_ai`/`_au`/`_ad` (OWN ~8). Index names: RelationalIndexNames.Name (D:291) shared. Marker table StoreMarker.Name shared (C:370). |
| D3 | OWN(2) | X:232 | Quote doubles `"`. Also FTS phrase quote L:157 and single-quote doubling L:134. |
| D4 | MIX | FT:45 | Values are parameters except: Limit/Offset ints (FT:45); JSON path literal via RelationalJsonPath.Literal (R:316,X:202); PRAGMA journal_mode/synchronous/busy_timeout from enums/int (C:132-141); tokenizer name and content name in DDL (L:134-135); quoted identifiers everywhere. |
| D5 | SHARED(RelationalJsonPath.Literal) | X:202 | Path literal built by shared helper; json_extract/json_set/`->` wrapping is own (R:322, X:216). |
| D6 | OWN(40) | R:346 | `sql.Insert(OR ABORT)` R:346; MultiRowUpsert slices statements on " VALUES " / " ON CONFLICT " R:450-471; `.Replace("koan_row.", table.)` R:514, L:166, D:289; whitespace-normalised SQL compare D:498. |
| E1 | MIX | R:212 | Provision -> shared Schema.EnsureCreated with SqliteDdlExecutor; trigger is Ready(plan) (R:85, base). Own steps: CREATE TABLE IF NOT EXISTS (D:224), ALTER TABLE ADD COLUMN under BEGIN IMMEDIATE (D:238-255). Never NOT NULL on added columns (D:249). |
| E2 | OWN(60) | D:279 | Unique/non-unique expression indexes built from dialect.Read (D:287); drift handled as DROP+CREATE in one statement (D:311); foreign-owner name throws InvalidOperationException (D:301). Lexical set D:344. Failure handling beyond that: orchestrator, not read. |
| E3 | MIX | R:220 | Validate/ValidateSchema -> shared Schema.Validate. Own: Describe returns null column states (D:76-78), DescribeCatalog via table_xinfo (D:102-183), DatabaseUnreachable (D:43) turned into schema-mismatch exception (R:235). |
| E4 | MIX | SqliteHealthContributor.cs:37 | Base DataAdapterHealthContributorBase; probe `SELECT 1` non-creating + PRAGMA journal_mode; missing managed file counts healthy (line 45). Inspector.Status uses PRAGMA quick_check (Inspector:41). |
| E5 | OWN(25) | C:28 | `_keepers` in-memory keeper per source+string, bounded 256 (K:8, C:423); `_poolGroups` (C:29) and `_journalWarnings` (C:30) unbounded sets, cleared only on Dispose (C:481-485); `_journalModes` per source (Health:19). Plan cache bound 512 passed to base (R:38, K:9); cache itself not in directory. |
| E6 | MIX | C:58 | New SqliteConnection per Create; pooling on by default, off for memory/unit/read-only/lock probes; posture PRAGMAs on every open (C:105-162); DefaultTimeout from BusyTimeout (C:110). Retry: only FTS schema retry attempt<2 (FT:67); no other policy in directory. |
| F1 | MIX | R:118 | Reads EntityContext.Current?.Partition (R:118, R:390); ManagedFieldWriteScope.Current (R:270s-283,403,508); Scope.For(typeof(TEntity)) (R:124); DataScopePlan into plan (EntityPlan:16). Row guard as WHERE on ON CONFLICT (R:505-517). Source via route (F:179). |
| F2 | MIX | R:498 | Managed-field upsert guard with ComparableScalarEncoding.EncodeComparand (R:509); zero affected rows -> InvalidOperationException "cross-scope write" (R:273,445); explicit mapping with logical/managed fields rejected (R:124-127). Soft delete and classification: none in directory. |
| F3 | MIX | R:436 | Own JSON-array builder X:78-108 (JsonEncodedText); enum bind via shared EnumStorageEncoding.Format (R:436); scalar encoding via shared ComparableScalarEncoding (EntityPlan:48); plan.Parameter/JsonParameter/NestedRoot shared. No serializer options in directory. |
| F4 | OWN(45) | Runtime/SqliteFailureClassifier.cs:14 | Extended code 2067 -> UniqueValueConflictException code, Conflict, NotCommitted. Insert matches code 1555 AND message suffix "UNIQUE constraint failed: table.col" (R:367-375, K:20). FTS code 17 (FT:68). Busy/locked codes C:147,307. |
| F5 | MIX | SqliteOptionsSetup.cs:11 | Own key precedence over 5 keys; "auto"/empty -> `Data Source=.koan/data/Koan.sqlite` (K:7, Setup:28-30); AllowProductionDdl = DdlPolicy==AutoCreate (Setup:43); enum/timeouts rejected on bad value (Setup:60,73). Routed resolution F:179 via shared AdapterConnectionResolver. Relative paths anchored to ContentRootPath (C:50). |
| F6 | MIX | C:157 | Warning on refused journal mode, parse-failed warning; connection strings pass shared Redaction.DeIdentify (C:161,405). Module provenance with ConnectionString MustSanitize (Module:21-27); Health data journalMode/busyTimeout/synchronous (Health:63-66). No credentials or upstream bodies logged. |
| F7 | ABSENT | C:41 | No IsDevelopment/IsProduction/KoanEnv/GetEnvironmentVariable in directory (grep). Only IHostEnvironment.ContentRootPath read (C:41, F:61). |

### G
G1 Store-specific spelling:
- `INSERT ... ON CONFLICT (keys) DO UPDATE SET ... [WHERE managed guards]` and DO NOTHING when no assignments: R:473-521.
- `INSERT OR ABORT` plus `RETURNING "id"` for generated keys: R:346,351,270.
- json_set/json()/json_extract/`->` JSON writes and reads: R:322-326, R:536, X:198-207.
- `PRAGMA query_only`, `table_info`, `table_xinfo`, `quick_check`, `journal_mode`, `synchronous`, `busy_timeout`: R:377, D:68,141, Inspector:40, C:132.
- `BEGIN IMMEDIATE` unit/hold via BeginTransaction(deferred:false): C:236,244; R:207.
- json_each set binding with member-by-member driver text forms (Guid upper-case, decimal, DateTime format): X:48-108, R:563-583.
- Type mapping StoreType (TEXT/INTEGER/REAL/BLOB, rowid alias AUTOINCREMENT): D:507-517, D:217; FamilyOf by affinity substrings D:190-200.
- Prefix range with COLLATE BINARY and UTF-8 successor: X:160-186.
- substr/instr string matches instead of LIKE: X:130-146, X:120-122.
- FTS5 external-content table, view, three triggers, bm25, snippet, rebuild: L:33-143, FT:19-63.
- Shared in-memory DB via named keeper with Cache=Shared: C:420-443.
- BEGIN IMMEDIATE lock-probe to prove two paths distinct files: C:285-346.
- __koan_store marker CREATE/INSERT OR IGNORE and sqlite_schema read: C:355-391.
- sqlite_schema container listing with LIMIT/OFFSET and SELECT * LIMIT 0 description: Inspector:62-129.
- Extended error codes 1555/2067, busy/locked/readonly codes: K:15-19.

G2 Generic-reading logic:
- Bulk upsert chunk-size arithmetic from parameter limits: R:279-298 (~20).
- Dispatch builder and per-row RETURNING outcome reader: R:392-448 (~55).
- Multi-row VALUES statement merge and shape-consistency check: R:450-471 (~22).
- Identity-collision detection by error message suffix: R:367-375 (~9).
- Raw-read session with hold turn and restore: R:156-201 (~45).
- Three copies of "open unit connection or non-creating, else mark DatabaseUnreachable": D:49-63, D:104-118, D:401-414 (~45 total).
- Exclusive inspect-then-change under write lock: D:372-392 (~20).
- Index drift compare and replace; foreign-owner check; partition-name candidates: D:279-336 (~55).
- Lexical object drift compare and replace: D:344-364, D:394-446 (~70).
- Add-column concurrency re-check: D:235-256 (~22).
- Connection string anchor, normalize, store identity: C:50, C:267-276, C:410-418 (~35).
- Option key-precedence reader, enum/timeout validation: SqliteOptionsSetup:11-91 (~80).
- Managed-awaiting-provisioning ancestor walk: Health:84-109 (~25).
- Journal mode posture with warn-once dedupe: C:126-162 (~35).
- Container paging by offset continuation: Inspector:62-88 (~25).

G3 Surprises:
- SqliteFeatures.All lists DataCaps.Query.Filter and FilterExecution, then Describe re-adds both with profiles (Runtime/SqliteFeatures.cs:20-21,46-47).
- `PRAGMA query_only` set in two places: R:377 and F:106; connection-open-then-describe pattern repeated three times in D.
- Comment admits the `koan_row.` alias in the SELECT list is redundant (EntityPlan:34-37).
- Comment: SQLITE_SCHEMA (17) retry needed for FTS5 vtable initialisation (FT:65-66).
- Comment "Dogfood #19" marks the sargable prefix rewrite (X:132).
- SqliteDdlExecutor.Describe deliberately returns column states as null (D:76-78); real shape only in DescribeCatalog.
- SqliteStoreFeatures.SupportsPersistedComputedColumns false with comment "one-line decision the day that changes" (Runtime/SqliteStoreFeatures.cs:8-11).
- No TODO/HACK/FIXME markers found (grep).
- SqliteOptions.Readiness (SqliteOptions.cs:19) and Separator/NamingStyle options: whether Readiness is read anywhere in the directory: not found.
