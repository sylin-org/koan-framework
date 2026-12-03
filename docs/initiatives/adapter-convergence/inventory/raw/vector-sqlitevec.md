SqliteVec — src/Connectors/Data/Vector/SqliteVec — 1060 .cs lines (8 files)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(672) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:17 | Repository<TEntity,TKey> 672 lines, base object. SqliteVecNative 114 lines (Runtime/SqliteVecNative.cs:7), base object. Rest under 100. |
| A2 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:17 | No base class; overrides nothing. Factory (SqliteVecAdapterFactory.cs:14) also has no base; implements IVectorAdapterFactory directly. |
| A3 | MIX | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:18 | Implements SHARED(IVectorSearchRepository, IDescribesCapabilities) plus OWN IDisposable/IAsyncDisposable. Factory implements SHARED(IVectorAdapterFactory); Health derives SHARED(VectorAdapterHealthContributorBase); Module SHARED(KoanModule). |
| A4 | OWN(8) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:75 | Describe sets Knn, BulkUpsert, BulkDelete, AtomicBatch, ScoreNormalization, DynamicCollections, ScopeIsolation. No Supports* property, no flags. |
| B1 | OWN(29) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:383 | Read then write: SELECT 1 for existed, DELETE, INSERT, all in one transaction. No native upsert. |
| B2 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:410 | No insert-only call. Upsert returns Inserted or Updated (410). Duplicate id is replaced, never thrown. |
| B3 | OWN(24) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:96 | Per-point Upsert loop in one transaction. No chunk size; whole array prepared first (102). Atomic (124). Per-item outcome reported (121). |
| B4 (one) | OWN(11) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:155 | DELETE by id and scope. Returns bool from affected rows. |
| B4 (many by id) | OWN(32) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:167 | One transaction, one DELETE per id in a loop. No chunking. Per-item Deleted or Missing. |
| B4 (by predicate) | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:517 | No predicate delete; any Filter throws NotSupportedException. |
| B4 (all) | OWN(17) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:245 | Clear: DELETE for whole table, or WHERE scope = $scope when scope identity is set. |
| B5 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:391 | No ReplaceIf, DeleteIf or version fence. Compare-then-write is not guarded beyond the transaction. |
| B6 | OWN(6) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:91 | Each call opens its own BeginTransaction (91, 115, 180). No caller session parameter on any method. |
| B7 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:581 | No key generation; id TEXT PRIMARY KEY has no default. Caller supplies VectorPoint Id; Key() (646-654) formats string, Guid "D", IFormattable invariant. |
| B8 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:579 | No TTL column, no sweep. |
| C1 (one) | OWN(25) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:127 | Get: shape probe, then SELECT embedding, metadata WHERE id and scope (Read 429-446). |
| C1 (many) | OWN(17) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:135 | Loop calling Read per id on one connection. No IN clause, no chunking. |
| C2 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:517 | No filter translation. Any Filter throws NotSupportedException (518-519). Not partial, not memory fallback. |
| C3 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:517 | No filter meaning to define. Scope match is SQL = on the scope column (458). |
| C4 | OWN(8) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:216 | SQL ORDER BY distance (460), then in-memory sort by distance, tie on ordinal StableId (219). Distance never null (470). |
| C5 | OWN(8) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:505 | Top only, no offset. Top must be >0 (509) and below MaxSearchCandidates (510). No default page size. |
| C6 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:522 | No streaming method. Continuation is rejected (522-523). |
| C7 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:413 | No public count, exists or aggregate. Exists (413-427) is private to Upsert. |
| C8 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:440 | No projection. Read always returns embedding and metadata (444-445). |
| C9 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:448 | No raw query method. |
| C10 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:520 | Text and SemanticWeight throw NotSupportedException (520-521). |
| D1 | MIX | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:593 | SHARED(VectorAdapterNaming.GetOrCompute, src/Koan.Data.Vector/Naming/VectorAdapterNaming.cs:49) gives logical name; OWN PhysicalName (617-626, ~10 lines): koan_vec_ prefix, 36-char sanitize, SHA256 16 hex. |
| D2 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:581 | No secondary objects. PRIMARY KEY and PARTITION KEY are inline in the vec0 DDL. |
| D3 | OWN(1) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:597 | Wraps in double quotes with no escaping. Input is PhysicalName output, restricted to [a-z0-9_] (617-626). |
| D4 | OWN(3) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:580 | All values are $ parameters. Concatenated: Quote(table) (161, 187, 253, 257, 395, 403, 423, 437, 458) and int dimension and fixed metric literal in DDL (552, 581). |
| D5 | N/A | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:445 | Metadata is one JSON value; no nested field or dictionary paths. |
| D6 | OWN(4) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:628 | Compact() strips whitespace and quotes from sqlite_master DDL to check shape (547, 556). Applied to schema text, not query text. |
| E1 | OWN(27) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:289 | Triggered by first Save (88) or VectorEnsureCreated (269). Reads do not create. Steps: sqlite_master probe, SchemaOrAdmin demand (301), CREATE VIRTUAL TABLE (303-304), re-read, validate. File create demanded in Open (343). |
| E2 | N/A | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:303 | vec0 table is the index. No index DDL. A failed CREATE propagates; no catch. |
| E3 | OWN(17) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:545 | Substring match on compacted DDL: vec0, id text primary key, embedding float[dim] metric, scope partition key, +metadata. Mismatch throws (557-560). |
| E4 | MIX | src/Connectors/Data/Vector/SqliteVec/SqliteVecHealthContributor.cs:10 | SHARED(VectorAdapterHealthContributorBase, src/Koan.Data.Vector/VectorAdapterHealthContributorBase.cs:8). OWN probe 12-22: open read-only existing file, load extension, SELECT 1. |
| E5 | OWN(40) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:33 | _readyShapes keyed by table, never evicted (34, 309). _poolGroups cleared on Dispose (376-381). _memoryKeeper Lazy (32). Native _path cached (SqliteVecNative.cs:10). |
| E6 | OWN(41) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:327 | New SqliteConnection per call, disposed by caller. No retry. File pooling left at driver default; memory keeper sets Pooling=false (63). |
| F1 | OWN(12) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:599 | Scope() takes VectorScope.Identity (empty string if null). Every query adds scope = $scope (161, 187, 423, 437, 458). No EntityContext or tenant read. |
| F2 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:301 | No managed fields, soft delete, field transforms or classification. Policy demands only for schema and file creation (301, 343). |
| F3 | UNSURE | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:497 | Metadata uses SHARED VectorMetadata.ToJson/FromJson (445, 488, 497); their options not read per rule. Embedding is raw float32 bytes, OWN (633-644). |
| F4 | OWN(10) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:601 | Parse wraps ArgumentException as InvalidOperationException (607-609). Native.cs:32-37 wraps non-InvalidOperation errors by type. No message matching. Raw SqliteException passes through. |
| F5 | MIX | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRoute.cs:14 | SHARED(AdapterConnectionResolver.ResolveRoutedConnection, src/Koan.Data.Core/AdapterConnectionResolver.cs:102) plus OWN fallback ~42 lines. Options via SHARED AddKoanOptions (Initialization/SqliteVectorModule.cs:18). "auto" pairs with SQLite source (Route 31-45). |
| F6 | MIX | src/Connectors/Data/Vector/SqliteVec/Initialization/SqliteVectorModule.cs:31 | SHARED(Koan.Core.Redaction.DeIdentify) on the connection string; OWN Report 26-34. Emits Store (redacted), placement origin, version. No logger in directory. |
| F7 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Initialization/SqliteVectorModule.cs:26 | Report receives IHostEnvironment and never reads it. No environment variable or IsDevelopment reads in the directory. |
| V1 | OWN(24) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:96 | No chunk size; one transaction for the whole list. Metadata bound 1 MiB per point (Infrastructure/Constants.cs:35, Repository 498). |
| V2 | OWN(44) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:200 | vec0 MATCH with k = $candidates (458-460). requested = min(MaxSearchCandidates, Top+1) (211), doubled on tie (228). Cosine 1-d/2 (570); Euclidean 1/(1+d) (571); DotProduct rejected (SqliteVecAdapterFactory.cs:40). |
| V3 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:517 | No operators. Any filter throws (518-519). Metadata is one JSON value, so no null or missing-key meaning. |
| V4 | SHARED(VectorMetadata.ToJson) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:497 | Write uses ToJson (497); read uses FromJson (445, 488). No filter side. Embeddings not normalised; only validated (496). |
| V5 | OWN(10) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:526 | Dimension and finite check on write and query (496, 508). Index is vec0 flat exact: float[dim] distance_metric (581). No ANN parameters. |
| V6 | ABSENT | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:520 | Text and SemanticWeight throw NotSupportedException (520-521). |
| V7 | OWN(11) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:155 | Delete by id and scope (155-165); many by id (167-198). Delete by filter ABSENT (see V3). Clear with empty scope deletes whole table (251-253). |
| V8 | OWN(1) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:355 | New SqliteConnection per call; native extension loaded on each (359). No CommandTimeout set. No retry policy. |
| V9 | OWN(4) | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:93 | Each write commits before returning (93, 123). No refresh or wait step. Eventual visibility rejected (SqliteVecAdapterFactory.cs:43-45). |
| V10 | MIX | src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRoute.cs:33 | Reuses sibling config keys and provider name only (Infrastructure/Constants.cs:8, 17). Duplicates Parse, IsMemory, probe and memory keeper concept. Path anchoring differs. Detail below. |

G1. Store-specific spelling
- CREATE VIRTUAL TABLE ... USING vec0 with float[dim] distance_metric, PARTITION KEY, +metadata: src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecRepository.cs:579-582.
- KNN syntax "embedding MATCH $embedding AND k = $candidates": SqliteVecRepository.cs:458-460.
- Schema probe on sqlite_master: SqliteVecRepository.cs:540.
- Extension load EnableExtensions and LoadExtension(path, sqlite3_vec_init): src/Connectors/Data/Vector/SqliteVec/Runtime/SqliteVecNative.cs:16-19.
- Version probe SELECT vec_version(): SqliteVecNative.cs:23.
- Float32 blob via MemoryMarshal: SqliteVecRepository.cs:633-634.
- Metric to SQL: cosine and L2: SqliteVecRepository.cs:584-589.
- Cosine similarity 1 - d/2 and Euclidean 1/(1+d): SqliteVecRepository.cs:568-573.
- Pinned native payload resource vec0.{rid} and SHA256 hashes: SqliteVecNative.cs:48; Infrastructure/Constants.cs:26-28.
- Compacted DDL shape check strings: SqliteVecRepository.cs:548-556.

G2. Generic logic (approx lines)
- Batch save in one transaction with per-item outcome: SqliteVecRepository.cs:96-125 (~30).
- Search tie resolution with candidate doubling and cutoff proof: SqliteVecRepository.cs:211-229 (~19).
- Upsert as exists, delete, insert: SqliteVecRepository.cs:383-411 (~29).
- Shape ensure with gate, double-check, create-if-missing: SqliteVecRepository.cs:289-315 (~27).
- Route resolution with paired-SQLite fallback: SqliteVecRoute.cs:14-55 (~42).
- Pinned native extraction: temp write, rename, hash verify: SqliteVecNative.cs:40-104 (~65).
- Open with file creation and mode selection: SqliteVecRepository.cs:327-367 (~41).
- Shared-cache memory keeper: SqliteVecRepository.cs:57-68, 369-374 (~20).
- Key and ParseKey conversions: SqliteVecRepository.cs:646-665 (~20).
- Schema validation: SqliteVecRepository.cs:545-561 (~17).
- Filter, text and continuation rejection: SqliteVecRepository.cs:505-524 (~20).
- Embedding validation: SqliteVecRepository.cs:526-535 (~10).
- Read-only health probe: SqliteVecHealthContributor.cs:24-36 (~13).
- PhysicalName: SqliteVecRepository.cs:617-626 (~10). Same method name also appears in Milvus and Weaviate repositories (grep only, not read).

G3. Surprises
- VectorSearchExecution.CandidatesConsidered is int?. Search passes null (SqliteVecRepository.cs:242); EmptyResult passes 0 (566). Inconsistent.
- ClearPools (376-381) builds a new SqliteConnection only to call ClearPool on each key; the keys are never removed except by Clear at 380.
- Sync (263-267) is a no-op returning CompletedTask.
- _readyShapes (34) is never invalidated; a table dropped or replaced externally stays marked ready for the process lifetime.
- Module Report parameter env (SqliteVectorModule.cs:26) is unused.
- Comment at SqliteVecRepository.cs:475-478 admits a workaround for f32 cosine rounding (clamp to 0 within 1e-5, 577).
- Alias "sqlite" (Infrastructure/Constants.cs:10) equals the sibling Sqlite provider name (src/Connectors/Data/Sqlite/Infrastructure/Constants.cs:5). Overlap not checked further.

V10 detail (sibling src/Connectors/Data/Sqlite)
- Sibling files: Infrastructure/Constants.cs, Initialization/SqliteModule.cs, Runtime/{SqliteConnections, SqliteDdlExecutor, SqliteDialect, SqliteEntityPlan, SqliteFailureClassifier, SqliteFeatures, SqliteFullTextDialect, SqliteInspector, SqliteLexical, SqliteRepository, SqliteRoute, SqliteStoreFeatures}.cs, SqliteAdapterFactory.cs, SqliteConnectionFactory.cs, SqliteHealthContributor.cs, SqliteJournalMode.cs, SqliteOptions.cs, SqliteOptionsSetup.cs, SqliteSynchronous.cs.
- Compile-time reuse: none. No using of the sibling namespace in SqliteVec.
- Runtime reuse: pairing reads sibling placement config Koan:Data:Sqlite:ConnectionString and GetConnectionString("Sqlite") (Infrastructure/Constants.cs:17; SqliteVecRoute.cs:35, 64-65), and resolves via provider name "Sqlite" (SqliteVecRoute.cs:40). Sibling options and naming are not reused.
- Duplicated, same body: IsMemory (SqliteVecRepository.cs:613-615 vs src/Connectors/Data/Sqlite/Runtime/SqliteConnections.cs:445-447).
- Duplicated, same intent: Parse (SqliteVecRepository.cs:601-611 vs SqliteConnections.cs:393-404; sibling also logs).
- Duplicated, same intent: memory database name and keeper (SqliteVecRepository.cs:57-68, 369-374 vs SqliteConnections.cs:420-443, bounded to 256 keepers; name fingerprint at 451-452).
- Duplicated literal: default connection "Data Source=.koan/data/Koan.sqlite" (Infrastructure/Constants.cs:18 vs sibling Infrastructure/Constants.cs:7).
- Duplicated intent: SELECT 1 probe on existing file (SqliteVecHealthContributor.cs:12-22 vs sibling SqliteAdapterFactory.cs:51-82).
- Duplicated intent: identifier quoting (SqliteVecRepository.cs:597 without escaping vs sibling Runtime/SqliteDialect.cs:232-233 which doubles quotes).
- Different meaning: relative path anchoring. Vec resolves against process working directory (SqliteVecRepository.cs:338; SqliteVecHealthContributor.cs:30; fallback Constants.cs:18). Sibling anchors to ContentRootPath (SqliteConnections.cs:50-54; SqliteAdapterFactory.cs:62-67).
- Different meaning: missing file. Vec probe throws (SqliteVecHealthContributor.cs:31-33). Sibling probe returns Reachable when the file can be provisioned (SqliteAdapterFactory.cs:68-73).
- Different naming: vec hardcodes EntityType, AsIs, '#' (SqliteVecAdapterFactory.cs:24-30). Sibling reads NamingStyle and Separator from options (SqliteAdapterFactory.cs:201-213).
