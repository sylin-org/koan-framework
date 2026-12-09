Koan.Data.Vector.SearchEngine (shared sub-layer under Elasticsearch and OpenSearch) | src/Koan.Data.Vector.SearchEngine | 1876 .cs lines (11 files)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(747) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:18 | sealed class; no base; implements IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable |
| A1 | OWN(490) | src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:11 | static class; no base or interfaces; filter compiler and metadata projection writer |
| A1 | OWN(127) | src/Koan.Data.Vector.SearchEngine/SearchEngineClient.cs:9 | sealed class; implements IDisposable; bounded HTTP/JSON send with retry |
| A1 | OWN(102) | src/Koan.Data.Vector.SearchEngine/SearchEngineIndexSchema.cs:7 | static class; JSON mapping helpers and HasText |
| A2 | ABSENT | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:18 | Repository: no base class, no overrides. Engine behaviour enters only via ctor parameter ISearchEngineVectorDialect (line 44) |
| A2 | OWN(102) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorAdapterFactoryBase.cs:11 | Factory: own abstract base. Derived adapter overrides only abstract Aliases (line 33). Provider from dialect.ProviderName (line 32) |
| A2 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineOptionsConfigurator.cs:13 | SHARED(AdapterOptionsConfigurator) base; OWN ConfigureProviderSpecific lines 29-58 (about 30). Overrides: ConfigureProviderSpecific only |
| A2 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineHealthContributorBase.cs:9 | SHARED(VectorAdapterHealthContributorBase) base; OWN override ProbeSource lines 20-25 (about 6) |
| A2 | OWN(47) | src/Koan.Data.Vector.SearchEngine/ISearchEngineVectorDialect.cs:7 | Interface the adapter implements; 10 members, listed below |
| A3 | OWN(747) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:19 | IVectorSearchRepository<TEntity,TKey> implemented by the repository: Save, Get, Delete, Search, Clear, Sync (lines 63-272) |
| A3 | OWN(7) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:20 | IDescribesCapabilities, implemented by Describe at lines 55-61 |
| A3 | OWN(12) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:21 | IDisposable and IAsyncDisposable, lines 276-287; VectorEnsureCreated at line 274 |
| A3 | OWN(17) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorAdapterFactoryBase.cs:11 | IVectorAdapterFactory: Provider (32), GetNamingCapability (35), Create (45), ResolveRoute (63) |
| A3 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineHealthContributorBase.cs:17 | Inherits SHARED(VectorAdapterHealthContributorBase); the health base is not a Koan I*Repository |
| A3 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorOptions.cs:7 | Implements SHARED(IAdapterOptions); own properties lines 9-19 |
| A4 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:55 | Describe sets VectorCaps Knn, Filters, BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections. VectorCaps is SHARED |
| A4 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:13 | FilterSupport.Uniform(nestedPaths: true, ignoreCase: false) with 15 operators; other FilterSupport arguments not passed |
| A4 | OWN(3) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorAdapterFactoryBase.cs:53 | Only VectorVisibility.Session accepted; any other visibility throws NotSupportedException |
| A4 | OWN(2) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:240 | Search reports VectorSearchAccuracy.Approximate (line 241). No Supports* property and no capability flags in this directory |
| D1 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:594 | Alias = PhysicalIndexToken(logical) + "-" + 16 hex of SHA-256(plan.Name). Logical name from SHARED(VectorAdapterNaming.GetOrCompute), line 597 |
| D1 | OWN(29) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:606 | Lowercases A-Z, maps other non-[a-z0-9-_.] to '-', 190-char prefix, 24-hex SHA-256 suffix, prefix "koan-"; total capped at 240 (line 601) |
| D1 | OWN(3) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:626 | Point storage id = SHA-256 hex of TKey type full name, scope identity, and key (lines 626-630) |
| D2 | OWN(1) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:624 | Backing index = alias + "-000001". Write alias built by SearchEngineIndexSchema.WriteAlias (lines 78-87), which has no caller in this directory |
| D3 | OWN(1) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:732 | Escape = Uri.EscapeDataString, used only for index name in URL path. No identifier quoting function exists |
| D4 | OWN(15) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:376 | Values written through Utf8JsonWriter (parameter-like, JSON escaped). Only string concatenation is the wildcard pattern (lines 347-349) and URL index/id segments (repo 72, 439) |
| D5 | OWN(80) | src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:472 | Field path hashed: SHA-256 hex of segments joined by U+001F (472-477). Stored under __koan_index values/exists/sizes (209-211) |
| D6 | OWN(12) | src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:347 | Wildcard escaping of backslash, asterisk, question mark (347-349). Also TrimStart('/') in SearchEngineClient.cs:99, TrimEnd('/') in SearchEngineRoute.cs:32, TrimEnd('-','_') in repo 602 |
| E1 | OWN(35) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:292 | Created on first write or EnsureCreated (274, 289). GET alias; if 404, PUT backing index from dialect.WriteIndexDefinition (310-313); GET and validate (316-318). Reads never create |
| E2 | UNSURE | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:310 | Index kinds are written by dialect.WriteIndexDefinition, outside this directory; not read. Here: create PUT tolerates HTTP 400 and discards body (313) |
| E3 | OWN(53) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:328 | ValidateShape (328-361) plus RequireType/RequireProjection (691-709). Mismatch throws WrongShape (755-757) |
| E4 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineClient.cs:72 | Probe GETs dialect.HealthPath with 404 not accepted. Base SHARED(VectorAdapterHealthContributorBase); OWN ProbeSource (health 20-25) |
| E5 | OWN(5) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:33 | _ready ConcurrentDictionary of alias, positive entries only, unbounded, per repository instance, never removed. _shapeGate SemaphoreSlim(1,1) line 34. ResolveRoute not cached |
| E6 | OWN(50) | src/Koan.Data.Vector.SearchEngine/SearchEngineClient.cs:16 | One HttpClient per repository from IHttpClientFactory named by HttpClientName (26); timeout TimeoutSeconds (28); disposed with repository (repo 279) |
| E6 | OWN(12) | src/Koan.Data.Vector.SearchEngine/SearchEngineClient.cs:110 | Retry only when readOnly and status 429/502/503/504; up to dialect.MaxAttempts; delay RetryDelayMilliseconds x attempt |
| F1 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:371 | Scope is an argument (VectorScope), not ambient. Identity hashed into storage id (626-630) and written as __koan_scope term (SearchEngineFilter.cs:46-47). Predicate compiled (repo 253, 424-425) |
| F1 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:597 | Naming reads services and factory through SHARED(VectorAdapterNaming.GetOrCompute<TEntity>). No EntityContext or tenant read in this directory |
| F2 | OWN(25) | src/Koan.Data.Vector.SearchEngine/SearchEngineIndexSchema.cs:59 | __koan_metadata enabled:false (59-63); __koan_index object dynamic:false (64-67); metadata bytes capped (repo 368-370). Soft delete and classification: ABSENT here |
| F3 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:367 | System.Text.Json Utf8JsonWriter and JsonDocument, default options, no converters. Metadata via SHARED(VectorMetadata.ToJson/FromJson) at 367, 469, 501 |
| F3 | OWN(6) | src/Koan.Data.Vector.SearchEngine/SearchEngineIndexSchema.cs:98 | Embeddings written as JSON numbers from float span; read back with GetSingle (repo 464) |
| F4 | OWN(25) | src/Koan.Data.Vector.SearchEngine/SearchEngineClient.cs:117 | Unaccepted status throws HttpRequestException with display name, operation, status; response body not included. Bulk item failure throws InvalidOperationException (repo 560-561). No message-text matching here |
| F5 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineOptionsConfigurator.cs:29 | Reads Section:Endpoint, legacy ConnectionString or ConnectionStrings:name (32-39); auto triggers discovery with 500 ms timeout (60-81). ApiKey/Username/Password via SHARED(ReadProviderConfiguration) (40-57) |
| F5 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorAdapterFactoryBase.cs:66 | ResolveRoute uses SHARED(AdapterConnectionResolver.ResolveRoutedConnection and GetSourceSetting), lines 63-83 |
| F6 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineOptionsConfigurator.cs:78 | Discovery fallback logs exception type name only. Health logs KoanLog.HealthDebug with source (health 24). No credential or connection string logged |
| F7 | MIX | src/Koan.Data.Vector.SearchEngine/SearchEngineOptionsConfigurator.cs:69 | Reads SHARED(KoanEnv.OrchestrationMode) and Koan.Core Configuration.Read DisableAutoDetection (62-63). No IsDevelopment/IsProduction or Environment.* read in this directory |
| V1 | OWN(45) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:79 | One bulk request per batch, no chunking. Count over MaxBatchPoints (default 1024) throws (85, 734-739). Body over MaxRequestBytes (default 16 MiB) throws (114, 741-746) |
| V1 | OWN(1) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:523 | Batch atomicity reported as NotGuaranteed |
| V2 | OWN(65) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:208 | kNN body written by dialect.WriteKnnSearchBody (481). Single query per candidate pass; hits parsed from hits.hits (681-689) |
| V2 | OWN(17) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:216 | Candidates = min(MaxSearchCandidates, Top+1); doubled while the Top-th and next native scores tie (218-234); throws when bound reached |
| V2 | OWN(19) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:654 | Similarity: Cosine = native; Euclidean = 1/(1+sqrt(max(0,1/s-1))); DotProduct = logistic(s-1) if s>=1, else logistic(1-1/s); clamped to [0,1] (667) |
| V2 | OWN(2) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:665 | Metrics beyond Cosine, Euclidean, DotProduct throw NotSupportedException. Top must be 0 < Top < MaxSearchCandidates (567-569) |
| V2 | OWN(2) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:236 | MinimumSimilarity applied after candidate fetch, before Take(Top); result may hold fewer than Top items |
| V3 | OWN(120) | src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:199 | Eq/Has: nested term on canonical token (216). Ne/Nin/HasNone: must_not. Gt/Gte/Lt/Lte: range on canonical token (221-232). In/HasAny: terms. HasAll: AND of terms (312-330) |
| V3 | OWN(12) | src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:337 | HasContains: case-sensitive wildcard over canonical token, metacharacters escaped (337-362). Size: sizes term (247-251). Exists: exists term (252-256) |
| V3 | OWN(1) | src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:271 | Eq null compiles to must_not exists: missing and null are treated alike. Arrays flatten to several values per path (103-120) |
| V3 | OWN(12) | src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:205 | Throws: IgnoreCase (205), unknown node or operator (175, 258), null range or substring (345, 373), negative size (249), nested array in projection (112-115) |
| V4 | OWN(20) | src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:445 | Canonical() used on write (123) and on filter (276, 305, 326, 346, 381). Key hash shared (93, 208). Numerics converted to double, sortable hex (450, 462-468). DateTime uses "O" (454) |
| V5 | OWN(12) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:582 | Length must equal plan.Dimensions (584); non-finite rejected (587-589); cosine zero vector rejected (590-591); read-back dimension checked (465-467) |
| V5 | MIX | src/Koan.Data.Vector.SearchEngine/ISearchEngineVectorDialect.cs:31 | Index type and parameters are set in dialect.WriteIndexDefinition and checked by ValidateEngineMapping (34-38); neither is in this directory |
| V6 | ABSENT | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:573 | Text or SemanticWeight set throws NotSupportedException (573-574). No lexical or hybrid path here |
| V7 | OWN(50) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:153 | Delete one = batch of one (155). Batch pre-fetches under scope (172), bulk-deletes found ids (178), others Missing (192-194). Outcome from status and result (540-543) |
| V7 | OWN(22) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:244 | Clear = _delete_by_query with scope predicate and identity, conflicts=proceed (253, 258). No other delete-by-predicate in this directory |
| V8 | OWN(60) | src/Koan.Data.Vector.SearchEngine/SearchEngineClient.cs:26 | Client created in repository ctor (repo 52) and per health probe (health 22). Auth: ApiKey header, else Basic (29-36). Response buffered to MaxResponseBytes (124) |
| V9 | OWN(6) | src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:72 | Writes pass refresh=true: single put (72), bulk (116, 197), delete_by_query (258). Sync returns completed Task (267-272). Factory accepts Session visibility only (53-55) |

**A2, members the concrete adapter must supply** (where visible in this directory):
- ISearchEngineVectorDialect (ISearchEngineVectorDialect.cs): DisplayName 10, ProviderName 13, HttpClientName 16, HealthPath 19, MaxAttempts 22, RetryDelayMilliseconds 25, MapMetricToken 28, WriteIndexDefinition 31, ValidateEngineMapping 34-38, WriteKnnSearchBody 41-46.
- SearchEngineVectorAdapterFactoryBase: abstract Aliases (line 33). Type parameter TOptions must derive from SearchEngineVectorOptions (line 12).
- SearchEngineOptionsConfigurator: abstract Section (18), ProviderId (19), ConnectionStringName (20).
- SearchEngineHealthContributorBase: constructor parameters dialect and healthLogAction (lines 14-15); no abstract members.
- Host: a named HttpClient registered under the dialect HttpClientName (SearchEngineClient.cs:26).

**G1, store-specific spelling** (this layer is Lucene-dialect specific):
- PUT `{alias}/_doc/{id}?refresh=true&require_alias=true`: src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:72
- POST `_bulk?refresh=true&require_alias=true`, NDJSON with `index` and `delete` action lines: SearchEngineVectorRepository.cs:116, 183
- POST `{alias}/_delete_by_query?refresh=true&conflicts=proceed`: SearchEngineVectorRepository.cs:258
- POST `{alias}/_search` with `track_total_hits`, `ids` filter, `_source` list: SearchEngineVectorRepository.cs:407, 416-420, 429-434
- Index mapping keys `nested`, `keyword`, `object`, `dynamic`, `enabled`: SearchEngineIndexSchema.cs:21, 47-76
- Query DSL `bool` with `filter`, `should`, `must_not`, `minimum_should_match`: SearchEngineFilter.cs:162-166, 187-196
- DSL leaves `term`, `terms`, `range` (gt/gte/lt/lte), `wildcard`, `nested` with `path`: SearchEngineFilter.cs:282-287, 297-309, 350-361, 374-385, 392-415
- `_meta` keys `koan_vector_contract`, `koan_space`, `koan_metric`, `koan_model`; alias `is_write_index`: SearchEngineIndexSchema.cs:30-45, SearchEngineVectorRepository.cs:335-348
- Response fields `hits.hits`, `_id`, `_score`, `_source`, `items[].index|delete`, `status`, `result` with "created" and "not_found": SearchEngineVectorRepository.cs:448-453, 499, 514-518, 536-540
- Auth headers `ApiKey` and `Basic`: SearchEngineClient.cs:30, 35
- Wildcard escaping of backslash, asterisk, question mark: SearchEngineFilter.cs:347-349
- Health path constant `/_cluster/health`: SearchEngineConstants.cs:39 (not referenced in this directory; see G3)

**G2, generic logic** (approximate lines):
- Shape ensure: memo, gate, inspect, create, confirm: SearchEngineVectorRepository.cs:292-326 (about 35)
- Shape validation of alias, _meta, field mappings: SearchEngineVectorRepository.cs:328-361, 691-709 (about 53)
- Tie-resolving kNN loop with bounded candidate doubling: SearchEngineVectorRepository.cs:218-234 (about 17)
- Metric-to-similarity formula and clamp: SearchEngineVectorRepository.cs:654-672 (about 19)
- Per-item batch outcome mapping: SearchEngineVectorRepository.cs:508-545 (about 38)
- Delete: pre-fetch under scope, filtered bulk, missing outcomes: SearchEngineVectorRepository.cs:159-206 (about 48)
- Fetch by ids with expected-id map: SearchEngineVectorRepository.cs:396-456 (about 61)
- Filter compiler: boolean composition and operator dispatch: SearchEngineFilter.cs:154-260 (about 107)
- Leaf operators and value canonicalization: SearchEngineFilter.cs:262-477 (about 216)
- Metadata projection flattening with exists and sizes: SearchEngineFilter.cs:54-126 (about 73)
- Bounded send with transient retry and buffered response: SearchEngineClient.cs:84-130 (about 47)
- Endpoint resolution and discovery fallback: SearchEngineOptionsConfigurator.cs:29-81 (about 53)
- Physical index name sanitizer, truncation, digest: SearchEngineVectorRepository.cs:594-622 (about 29)
- Factory options validation: SearchEngineVectorAdapterFactoryBase.cs:85-98 (about 14)
- Embedding and metadata size validation: SearchEngineVectorRepository.cs:363-372, 582-592 (about 20)
- Bulk and JSON buffer helpers: SearchEngineVectorRepository.cs:711-730 (about 20)

**G3, surprises** (facts only):
- Factory declares MaxIdentifierBytes = 220 (SearchEngineVectorAdapterFactoryBase.cs:41); IndexAlias budgets 240 characters (SearchEngineVectorRepository.cs:601).
- Index create PUT uses allowBadRequest true and discards the body (SearchEngineVectorRepository.cs:312-315); the failure is only visible in the following GET.
- Discover() blocks with GetAwaiter().GetResult() (SearchEngineOptionsConfigurator.cs:71).
- NormalizeEndpoint echoes the raw endpoint in its exception, including any user-info part (SearchEngineRoute.cs:28-29).
- Not referenced anywhere in this directory: SearchEngineConstants.Defaults.MaxAttempts and RetryDelayMilliseconds (SearchEngineConstants.cs:15-16), Wire.Engine (line 26), HealthPath (line 39), SearchEngineIndexSchema.WriteKnnSourceFields (SearchEngineIndexSchema.cs:89-96). The dialect supplies retry values (ISearchEngineVectorDialect.cs:22, 25).
- Sync is a no-op beyond the disposed check (SearchEngineVectorRepository.cs:267-272).
- Single Save stores scope.Identity and ignores scope.Predicate (SearchEngineVectorRepository.cs:63-77, 371).

**Confidence**: all 11 files read in full; no build, no test, no git. UNSURE rows: 1 (E2, index kinds set outside this directory).
