PgVector | src/Connectors/Data/Vector/PgVector | 1960 .cs lines in 9 files

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(991) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:19 | Class lines 19-1009; no base class; implements IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable. |
| A1 | OWN(326) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:11 | Static class; no base; contains nested Compiler. |
| A1 | OWN(149) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:113 | Nested sealed Compiler; primary constructor; no base. |
| A1 | OWN(168) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRoute.cs:9 | Sealed positional record; no base; no interfaces. |
| A1 | MIX | src/Connectors/Data/Vector/PgVector/Discovery/PgVectorDiscoveryAdapter.cs:11 | SHARED(ServiceDiscoveryAdapterBase) base; OWN(114) body. |
| A2 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:19 | No base class to inherit; overrides none. Describe is an IDescribesCapabilities member, not an override. |
| A2 | OWN(79) | src/Connectors/Data/Vector/PgVector/PgVectorVectorAdapterFactory.cs:23 | No base class; implements IVectorAdapterFactory; members Provider, Aliases, GetNamingCapability, Create, ResolveRoute. |
| A2 | MIX | src/Connectors/Data/Vector/PgVector/Discovery/PgVectorDiscoveryAdapter.cs:14 | Overrides ServiceName, Aliases, GetFactoryType, ReadExplicitConfiguration, ApplyConnectionParameters, ValidateServiceHealth, GetEnvironmentCandidates, ReadAspireServiceDiscovery, BuildRuntimeCandidates. |
| A3 | SHARED(IVectorSearchRepository) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:19-20 | Implemented directly by PgVectorRepository. |
| A3 | SHARED(IDescribesCapabilities) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:21 | Implemented by PgVectorRepository; Describe at line 50. |
| A3 | SHARED(IVectorAdapterFactory) | src/Connectors/Data/Vector/PgVector/PgVectorVectorAdapterFactory.cs:23-26 | Implemented by the factory; registered as singleton in Module.cs:27-29. |
| A3 | SHARED(ServiceDiscoveryAdapterBase) | src/Connectors/Data/Vector/PgVector/Discovery/PgVectorDiscoveryAdapter.cs:14 | Base supplies the IServiceDiscoveryAdapter contract; Module.cs:26 registers it. |
| A3 | SHARED(VectorAdapterHealthContributorBase) | src/Connectors/Data/Vector/PgVector/PgVectorHealthContributor.cs:13 | Base supplies IHealthContributor; Module.cs:25 registers it. |
| A3 | SHARED(KoanModule) | src/Connectors/Data/Vector/PgVector/Initialization/PgVectorVectorModule.cs:18 | Module class with Register and Report. |
| A3 | SHARED(IAdapterOptions) | src/Connectors/Data/Vector/PgVector/PgVectorOptions.cs:7 | Options type implements IAdapterOptions. |
| A3 | SHARED(AdapterOptionsConfigurator) | src/Connectors/Data/Vector/PgVector/PgVectorOptionsConfigurator.cs:12 | Subclass; ProviderName "PgVector"; overrides ConfigureProviderSpecific. |
| A4 | OWN(7) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:50-56 | Describe adds Knn, Filters, BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections; capability by type reference. |
| A4 | OWN(17) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:16 | FilterSupport: nestedPaths true, ignoreCase false, 14 operators listed. |
| A4 | OWN(6) | src/Connectors/Data/Vector/PgVector/PgVectorVectorAdapterFactory.cs:14 | KoanService Capabilities: protocol=postgres, vector-search=true, filters=true, session-visibility=true. |
| B1 | OWN(33) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:537 | One INSERT ON CONFLICT DO UPDATE statement; prior CTE reports Inserted or Updated; no read then write. |
| B2 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:544 | No insert-only path; an existing id is updated. Duplicate ids within one batch throw ArgumentException (lines 957-966). |
| B3 | OWN(59) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:571 | One multi-row statement with a VALUES list; no chunking; cap MaxBatchPoints 1024 (line 950). Atomicity NotGuaranteed (line 90); per-item outcome returned. |
| B4 | OWN(16) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:655 | Delete one: DELETE by scope, id and scope predicate; bool from affected row count. |
| B4 | OWN(48) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:672 | Delete many by id: one DELETE USING VALUES statement; per-item Deleted or Missing (line 713); no chunking. |
| B4 | OWN(13) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:218 | No predicate-only delete; Clear(scope) deletes rows in scope matching scope.Predicate only. |
| B4 | OWN(13) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:218 | Delete all is Clear with no predicate; PgVectorFilter.Compile(null) returns TRUE (PgVectorFilter.cs:45). |
| B5 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:655 | No ReplaceIf, DeleteIf or version fence. Scope predicate is ANDed into the DELETE WHERE; not compare-and-set. |
| B6 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:771 | No unit of work exposed. Each call opens its own connection; only Search uses a local transaction (line 162). |
| B7 | OWN(9) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:928 | Caller key stringified: string as is, Guid "D", IFormattable invariant, else ToString. Store generates nothing. |
| B8 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:463 | No expiry member, and no TTL column in CreateShape. |
| C1 | OWN(23) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:631 | Get by id runs Read: SELECT by scope, id and scope predicate, LIMIT 1. |
| C1 | OWN(19) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:113 | Get many: one Read per id on one connection; no IN list, no chunking; cap via DemandBatch (line 107). |
| C2 | MIX | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:117 | SHARED(Filter AST: AllOf, AnyOf, Not, FieldFilter) walked by OWN(149) Compiler. Unsupported nodes throw VectorFilterUnsupportedException (line 330). |
| C3 | OWN(40) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:159 | Null equality matches missing or JSON null; Ne is NOT Eq. Text compares COLLATE "C" (line 195), case-sensitive; ignoreCase throws. |
| C4 | OWN(1) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:195 | Search only: ORDER BY distance, then id COLLATE "C". No metadata sort exists. |
| C5 | OWN(10) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:172 | No offset or cursor; Continuation throws NotSupported (line 747). Top must be at most MaxSearchCandidates, default 100000. |
| C6 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:173 | No stream method; Search buffers results into a List. |
| C7 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:298 | No count, exists-row or aggregate method. ShapeExists checks table presence only. |
| C8 | OWN(3) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:643 | Get selects embedding and metadata; Search selects id, metadata and distance; filter_data never returned. |
| C9 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:19 | No raw query or SQL escape hatch on the repository surface. |
| C10 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:745 | Request Text or SemanticWeight throws NotSupportedException. |
| D1 | MIX | src/Connectors/Data/Vector/PgVector/PgVectorVectorAdapterFactory.cs:37 | SHARED(VectorAdapterNaming.GetOrCompute, StorageNameResolver.Resolve) plus OWN(3) override appending "_vector". AsIs casing; no hash or truncation in adapter. |
| D2 | OWN(3) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:476 | Unnamed inline PRIMARY KEY (scope, id). No index, sequence or named constraint is built. Advisory lock name koan:pgvector:table (line 432). |
| D3 | OWN(4) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:981 | Own Quote (lines 981-982) and QuoteIdentifier (826-827), both doubling quotes. Neither is shared. |
| D4 | OWN(3) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:485 | Values are parameters. Concatenated: COMMENT ON marker (base64 only) and table names via Quote; filter type tags are constants. |
| D5 | OWN(5) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:137 | Field segments bound as one text[] parameter with #> @pfN; empty or whitespace segments throw (lines 135-136). |
| D6 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:981 | No Replace on finished query text. Replace appears only in identifier quoting (line 982). |
| E1 | OWN(308) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:257 | Runs on first write or VectorEnsureCreated. Creates database on 3D000, takes advisory lock, creates extension and table, writes marker comment. |
| E2 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:163 | No vector index DDL. Search forces seqscan and disables indexscan (lines 165-166), so every query is exact. |
| E3 | OWN(33) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:490 | Checks vector dimension, column types, nullability, PK (scope, id) non-deferrable, no extra required columns, marker space, metric and model. |
| E4 | MIX | src/Connectors/Data/Vector/PgVector/PgVectorHealthContributor.cs:15 | SHARED(VectorAdapterHealthContributorBase) plus OWN(13) probe on pg_available_extensions. Does not treat 3D000 as healthy, unlike discovery. |
| E5 | MIX | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:32 | Per-repository ConcurrentDictionary of table names with validated shape; add-only, never invalidated. Naming memo is SHARED (line 844). |
| E6 | OWN(16) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:771 | New NpgsqlConnection per operation; Npgsql default pooling; no retry; command timeout from options (line 836), default 30 s. |
| F1 | OWN(8) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:892 | Scope column holds identity, or SHA-256 of identity plus values when values exist (lines 895-898). Adapter reads no ambient context. |
| F2 | MIX | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:725 | SHARED(VectorMetadata.ToJson/FromJson); OWN(62) type tagging in PgVectorFilter.cs:50-111; per-point byte limit throws (line 729). No soft delete or classification. |
| F3 | MIX | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:34 | SHARED(VectorMetadata) for metadata JSON; OWN(62) Utf8JsonWriter for filter_data with __koan_type tags. No own converters. |
| F4 | MIX | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:449 | Maps SQLSTATE 42501 and other errors to InvalidOperationException; 42P04 race swallowed (line 817). Filter errors use the shared exception. No message matching. |
| F5 | MIX | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRoute.cs:15 | SHARED(AdapterConnectionResolver.ResolveRoutedConnection, DataSourceRegistry) plus OWN(168). "auto" or blank is unconfigured (lines 173-176); falls back to paired postgres source (lines 40-44). |
| F6 | MIX | src/Connectors/Data/Vector/PgVector/Initialization/PgVectorVectorModule.cs:39 | SHARED(Redaction.DeIdentify, KoanLog.HealthDebug) plus OWN(about 10). Store setting de-identified; health log carries source only; discovery log carries exception type name only. |
| F7 | MIX | src/Connectors/Data/Vector/PgVector/Discovery/PgVectorDiscoveryAdapter.cs:81 | Direct reads of PGVECTOR_URLS (line 81), PGVECTOR_URL (86), PGVECTOR_CONNECTION_STRING (91); KoanEnv.InContainer (103) is shared. No IsDevelopment or IsProduction reads. |
| V1 | OWN(59) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:571 | Single multi-row statement per call; no chunking. Batches above MaxBatchPoints (default 1024) throw at line 950. |
| V2 | OWN(45) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:847 | Exact scan, ORDER BY distance LIMIT. Cosine, Euclidean, DotProduct; others throw. Similarity: cosine 1 - d/2; euclidean 1/(1+d); dot logistic of -d; clamped to [0,1]. |
| V3 | OWN(150) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:16 | 14 operators, all translated. Non-array Has answers false; Size counts 0 for non-arrays. ignoreCase, byte[], DataObject and DataArray comparisons throw. |
| V4 | OWN(62) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:34 | Filter operands and filter_data use one own writer. Stored metadata column uses shared VectorMetadata.ToJson (PgVectorRepository.cs:725). |
| V5 | OWN(15) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:755 | Dimension must equal plan; non-finite values rejected; zero vector rejected for cosine. Column typed vector(dim) (line 473). No index parameters. |
| V6 | ABSENT | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:745 | Text or SemanticWeight throws NotSupportedException. |
| V7 | OWN(65) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:655 | Delete by id: DeleteOne (655-670) and DeleteBatch (672-719), both with scope predicate. |
| V7 | OWN(13) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:218 | Delete by filter: Clear uses scope.Predicate only; no request-level filter path. |
| V8 | OWN(16) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:771 | Npgsql driver, no HTTP client. Connection created per call (line 775). Timeout from CommandTimeoutSeconds (line 836). No retry on any verb. |
| V9 | OWN(3) | src/Connectors/Data/Vector/PgVector/PgVectorVectorAdapterFactory.cs:53 | Create rejects non-Session visibility (lines 53-55). Writes are single autocommit statements with no explicit transaction; no index, so no refresh wait. |
| V10 | MIX | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRoute.cs:137 | Reuses sibling config keys Koan:Data:Postgres:* and provider "postgres" through shared AdapterConnectionResolver. Does not use PostgresConnectionFactory. |
| V10 | OWN(29) | src/Connectors/Data/Vector/PgVector/PgVectorOptions.cs:7 | Options: own class, no shared base with sibling PostgresOptions. Only Koan:Data:Postgres:* keys are shared as fallback (Infrastructure/Constants.cs:20-24). |
| V10 | UNSURE | src/Connectors/Data/Vector/PgVector/PgVectorVectorAdapterFactory.cs:32 | Naming: own GetNamingCapability. Sibling naming not read; no naming type in sibling file list, so not confirmed. |
| V10 | UNSURE | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:870 | Serialization: vector uses JsonSerializer and own Utf8JsonWriter. Sibling serialization not read; not suspected as duplicate. |
| V10 | OWN(28) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRoute.cs:91 | Duplicates sibling PostgresDiscoveryAdapter.Build (Postgres/Discovery/PostgresDiscoveryAdapter.cs:69-81). Vector also parses query keys and rejects fragments (lines 106-116); sibling does not. |
| V10 | OWN(2) | src/Connectors/Data/Vector/PgVector/PgVectorOptionsConfigurator.cs:71 | FirstConcrete duplicates sibling (Postgres/PostgresOptionsConfigurator.cs:61). Vector treats literal auto as unconfigured (Configurator lines 74-76); sibling checks whitespace only. |
| V10 | OWN(12) | src/Connectors/Data/Vector/PgVector/Discovery/PgVectorDiscoveryAdapter.cs:71 | Duplicates sibling 3D000 tolerance in ValidateServiceHealth (Postgres/Discovery/PostgresDiscoveryAdapter.cs:60-66); same reasoning comment. |
| V10 | OWN(2) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:981 | Duplicates identifier quoting of sibling PostgresInspector.Quote (Postgres/Runtime/PostgresInspector.cs:144); same quote-doubling rule. |
| V10 | OWN(20) | src/Connectors/Data/Vector/PgVector/Discovery/PgVectorDiscoveryAdapter.cs:27 | Duplicates sibling ApplyConnectionParameters shape (Postgres/Discovery/PostgresDiscoveryAdapter.cs:25-46); adds searchPath and auto handling. |
| V10 | OWN(4) | src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRoute.cs:152 | Same literal defaults as sibling: Koan database, postgres user and password (sibling PostgresDiscoveryAdapter.cs:30-38). |

## G1 Store-specific spelling
- pgvector distance operators <=>, <->, <#> (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:849-851)
- Column type vector(N) and CAST AS vector (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:473, 552)
- SET LOCAL enable_seqscan, enable_indexscan, enable_bitmapscan (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:165-166)
- ON CONFLICT (scope, id) DO UPDATE with prior CTE (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:544-557)
- Catalog inspection of pg_attribute, pg_constraint, pg_class (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:315-396)
- COMMENT ON TABLE shape marker, prefix koan-vector-v1 (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:485, 868-873)
- pg_advisory_xact_lock(hashtextextended) (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:430)
- CREATE EXTENSION IF NOT EXISTS vector; SQLSTATE 42501 (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:445, 449)
- CREATE DATABASE with pg_database existence check (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:806-814)
- jsonb operators #>, #>>, ->>, @>, jsonb_build_array, jsonb_typeof (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:138, 175, 188, 212)
- COLLATE "C" ordering (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:195)
- DELETE ... USING VALUES batch (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:694-699)
- pg_available_extensions probe (src/Connectors/Data/Vector/PgVector/PgVectorHealthContributor.cs:21; src/Connectors/Data/Vector/PgVector/Discovery/PgVectorDiscoveryAdapter.cs:67)
- Vector literal "R" format and parse (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:907, 912-926)

## G2 Generic logic
- Shape validation, ValidateShape (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:490-522, about 33 lines)
- Double-checked shape creation under semaphore, EnsureShape (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:257-296, about 40 lines)
- Create-database-on-missing with race tolerance, OpenOrCreate (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:791-824, about 34 lines)
- Batch cap and duplicate-identity rejection (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:950-966, about 17 lines)
- Per-ordinal outcome mapping and count check, UpsertBatch (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:612-628, about 17 lines)
- Filter tree compiler, Compiler (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorFilter.cs:113-261, about 149 lines)
- Embedding validation (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:755-769, about 15 lines)
- Search request validation (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:735-753, about 19 lines)
- Similarity mapping per metric (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:855-866, about 12 lines)
- Metadata byte limits (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:721-733, about 13 lines)
- URI normalization, Build (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRoute.cs:91-118, about 28 lines)
- Paired-source resolution and fallbacks, Resolve (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRoute.cs:15-58, about 44 lines)
- Vector parse, ParseVector (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:912-926, about 15 lines)
- Key stringify and parse, Key and ParseKey (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:928-948, about 21 lines)
- Extension error mapping, EnsureExtension (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:436-461, about 26 lines)

## G3 Surprises
- Discovery treats SQLSTATE 3D000 as healthy (src/Connectors/Data/Vector/PgVector/Discovery/PgVectorDiscoveryAdapter.cs:71-76); the health contributor does not (src/Connectors/Data/Vector/PgVector/PgVectorHealthContributor.cs:19).
- Provider aliases include postgresql and npgsql (src/Connectors/Data/Vector/PgVector/Infrastructure/Constants.cs:11), which the Postgres sibling also registers (src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:45).
- Discovery reads services:postgres:default:0 as a fallback Aspire key (src/Connectors/Data/Vector/PgVector/Discovery/PgVectorDiscoveryAdapter.cs:98-99).
- Route is resolved inside Create, once per repository, not per operation (src/Connectors/Data/Vector/PgVector/PgVectorVectorAdapterFactory.cs:60).
- Comment credits managed lifecycle for database creation (src/Connectors/Data/Vector/PgVector/Runtime/PgVectorRepository.cs:788-790); the code itself runs CREATE DATABASE (line 813).
- Grep of the directory found no TODO, HACK, FIXME, IsDevelopment, IsProduction, TTL or retry matches.
