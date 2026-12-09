Adapter: OpenSearch (vector). Directory: src/Connectors/Data/Vector/OpenSearch. Total .cs lines: 335 (8 files, obj excluded). Shared sub-layer: src/Koan.Data.Vector.SearchEngine (SE, 2,211 lines, read in full to confirm members). Path legend: ADP = src/Connectors/Data/Vector/OpenSearch, SE = src/Koan.Data.Vector.SearchEngine.

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(109) | ADP/OpenSearchDialect.cs:7 | OpenSearchDialect, 109 lines, sealed, implements ISearchEngineVectorDialect. Only adapter type over 100 lines; largest others are 56 (module) and 52 (discovery). |
| A1 | SHARED(SearchEngineVectorRepository) | SE/SearchEngineVectorRepository.cs:18 | 764 lines, sealed generic class, no base class; the whole repository. Adapter has no repository type. |
| A2 | SHARED(SearchEngineVectorRepository<TEntity,TKey>) | SE/SearchEngineVectorRepository.cs:18 | Repository has no base class and no overrides; built per entity by SearchEngineVectorAdapterFactoryBase.Create (SE/SearchEngineVectorAdapterFactoryBase.cs:45). |
| A2 | MIX | ADP/OpenSearchVectorAdapterFactory.cs:23 | Derives SearchEngineVectorAdapterFactoryBase<OpenSearchOptions>; overrides only Aliases (line 30). Rest is attributes and ctor pass-through. |
| A3 | SHARED(SearchEngineVectorRepository) | SE/SearchEngineVectorRepository.cs:18 | Implements IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable. Factory base implements IVectorAdapterFactory (SE/...FactoryBase.cs:11). |
| A3 | OWN(109) | ADP/OpenSearchDialect.cs:7 | Adapter implements only ISearchEngineVectorDialect; OpenSearchHealthContributor and OpenSearchDiscoveryAdapter register IHealthContributor and IServiceDiscoveryAdapter via base classes. |
| A4 | SHARED(SearchEngineVectorRepository.Describe) | SE/SearchEngineVectorRepository.cs:55 | Adds Knn, Filters(SearchEngineFilter.Capabilities), BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections. Adapter sets none by value. |
| A4 | OWN(4) | ADP/OpenSearchVectorAdapterFactory.cs:14 | KoanService attribute Capabilities strings: protocol=http, vector-search=true, filters=true, session-visibility=true. ProviderPriority 20 (line 10). |
| A4 | SHARED(SearchEngineVectorAdapterFactoryBase.Create) | SE/SearchEngineVectorAdapterFactoryBase.cs:53 | Only VectorVisibility.Session accepted; any other plan throws NotSupportedException. No Eventual simulation. |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | SHARED(SearchEngineVectorRepository.IndexAlias) | SE/SearchEngineVectorRepository.cs:594 | Logical name from VectorAdapterNaming.GetOrCompute; PhysicalIndexToken lowercases, maps other chars to '-', adds "koan-" and 24-hex SHA256; appends "-"+16-hex space hash; cap 240. |
| D1 | SHARED(SearchEngineVectorAdapterFactoryBase.GetNamingCapability) | SE/SearchEngineVectorAdapterFactoryBase.cs:35 | EntityType style, "-" separator, AsIs casing, 220 max bytes. Adapter registers only TryAdd DefaultStorageNameResolver (ADP/Initialization/OpenSearchDataModule.cs:26). |
| D2 | SHARED(SearchEngineVectorRepository.Backing) | SE/SearchEngineVectorRepository.cs:624 | Backing index is alias+"-000001"; write alias is the IndexAlias value (is_write_index true, SearchEngineIndexSchema.WriteAlias). No other secondary names. |
| D3 | SHARED(SearchEngineVectorRepository.Escape) | SE/SearchEngineVectorRepository.cs:732 | Uri.EscapeDataString on the alias in URL paths. No SQL-style identifier quoting. |
| D4 | SHARED(SearchEngineVectorRepository.Json) | SE/SearchEngineVectorRepository.cs:711 | Values go through Utf8JsonWriter. Concatenated into URL: Escape(index) and unescaped prepared.StorageId (hex SHA256) at SE/...Repository.cs:72, Backing(alias) at 313. |
| D5 | SHARED(SearchEngineFilter.Key) | SE/SearchEngineFilter.cs:472 | Nested path = SHA256 hex of segments joined by U+001F; stored as keyword in __koan_index.values/exists/sizes. No dotted JSON path. |
| D6 | MIX | SE/SearchEngineFilter.cs:347 | Wildcard literal escaped by three string Replace calls for backslash, '*', '?'. Adapter itself: none; no regex or surgery in ADP. |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | SHARED(SearchEngineVectorRepository.EnsureShape) | SE/SearchEngineVectorRepository.cs:292 | Lazy at first Save/Save-batch or VectorEnsureCreated (create:true); reads pass create:false. GET alias; if 404 and create: PUT backing index, GET confirm, validate. |
| E1 | OWN(33) | ADP/OpenSearchDialect.cs:26 | WriteIndexDefinition: settings knn:true, 1 shard, 0 replicas; mappings dynamic:false; knn_vector with hnsw/lucene/space_type; alias. Uses SearchEngineIndexSchema writers. |
| E2 | SHARED(SearchEngineVectorRepository.EnsureShape) | SE/SearchEngineVectorRepository.cs:312 | Only index kind: lucene HNSW knn_vector. Create PUT passes allowBadRequest:true, so HTTP 400 does not throw there; other non-2xx throws HttpRequestException (SearchEngineClient.Send:107-121). |
| E2 | SHARED(SearchEngineVectorRepository.EnsureShape) | SE/SearchEngineVectorRepository.cs:316 | After PUT, confirm GET has allowNotFound:false: a rejected create (404) throws HttpRequestException; an existing/racing index passes to ValidateShape. PUT is never retried. |
| E3 | SHARED(SearchEngineVectorRepository.ValidateShape) | SE/SearchEngineVectorRepository.cs:328 | Checks one backing index, single write alias, _meta contract/space/metric/model, id/scope/metadata types, projection mappings; mismatch throws InvalidOperationException. |
| E3 | OWN(17) | ADP/OpenSearchDialect.cs:60 | ValidateEngineMapping: _meta koan_engine=lucene; __koan_vector type knn_vector, dimension, method hnsw/lucene/space_type equal plan. Calls wrongShape. |
| E4 | MIX | ADP/OpenSearchHealthContributor.cs:8 | Derives SearchEngineHealthContributorBase (SE/...HealthContributorBase.cs:9) -> VectorAdapterHealthContributorBase; ProbeSource does GET /_cluster/health via SearchEngineClient.Probe (SE/SearchEngineClient.cs:72). Own part: 14-line pass-through. |
| E5 | SHARED(SearchEngineVectorRepository._ready) | SE/SearchEngineVectorRepository.cs:33 | ConcurrentDictionary<alias,byte> per repository instance; added after validation; never invalidated; bounded by aliases used. _shapeGate semaphore serializes shape work. |
| E5 | OWN(1) | ADP/OpenSearchDialect.cs:9 | Static singleton Instance of the dialect; stateless. |
| E5b | UNSURE | SE/SearchEngineVectorRepository.cs:597 | VectorAdapterNaming.GetOrCompute may memoize the logical name; its source is outside SE and ADP and was not opened. |
| E6 | MIX | SE/SearchEngineClient.cs:26 | One HttpClient per repository from IHttpClientFactory named "opensearch"; BaseAddress, Timeout set in ctor; disposed with repo. Adapter: AddHttpClient(name) only (ADP/Initialization/OpenSearchDataModule.cs:32). |
| E6 | OWN(8) | ADP/Discovery/OpenSearchDiscoveryAdapter.cs:23 | Discovery health check news up a bare HttpClient with the discovery timeout; no factory, no retry. |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | MIX | ADP/OpenSearchDialect.cs:98 | Adapter reads scope.Identity to decide a filter clause, then calls SearchEngineFilter.Write(..., scope.Identity) which adds a term on __koan_scope. About 5 own lines. |
| F1 | SHARED(SearchEngineVectorRepository.StorageId) | SE/SearchEngineVectorRepository.cs:626 | Document id = SHA256 of key type, scope.Identity and key. Source scope comes from plan.Source via ResolveRoute (SE/...FactoryBase.cs:63). No ambient context read in ADP. |
| F2 | SHARED(SearchEngineVectorRepository.Prepare) | SE/SearchEngineVectorRepository.cs:363 | Caps serialized metadata at MaxMetadataBytesPerPoint (default 1 MiB), validates embedding. No managed fields, transforms, soft delete or classification. |
| F3 | SHARED(SearchEngineVectorRepository.Json) | SE/SearchEngineVectorRepository.cs:711 | Manual Utf8JsonWriter, JsonDocument responses; metadata via VectorMetadata.ToJson/FromJson (:367, :469). No own converters or serializer options. |
| F4 | SHARED(SearchEngineClient.Send) | SE/SearchEngineClient.cs:117 | Non-accepted status throws HttpRequestException with "{DisplayName} {operation} failed with HTTP n" and StatusCode; response body not included. No message-text matching. Bulk item failure: InvalidOperationException (:560). |
| F5 | MIX | SE/SearchEngineOptionsConfigurator.cs:29 | Endpoint order: Section:Endpoint, then ConnectionString/ConnectionStrings unless "auto", else Discover() (500 ms health) falling back to http://localhost:9200. ApiKey/Username/Password/budgets read from section. |
| F5 | OWN(22) | ADP/OpenSearchOptionsConfigurator.cs:11 | Supplies four names only: ProviderName "OpenSearch", Section "Koan:Data:OpenSearch", ProviderId "opensearch", ConnectionStringName. |
| F5 | OWN(52) | ADP/Discovery/OpenSearchDiscoveryAdapter.cs:9 | Discovery: explicit config keys, env OPENSEARCH_URLS/OPEN_SEARCH_URLS split on ; and ,, Aspire services:opensearch/open-search keys, GET /_cluster/health. |
| F5 | SHARED(SearchEngineVectorAdapterFactoryBase.ResolveRoute) | SE/SearchEngineVectorAdapterFactoryBase.cs:63 | Per-source endpoint via AdapterConnectionResolver.ResolveRoutedConnection; per-source ApiKey/Username/Password; Validate() bounds options in ctor (:85). |
| F6 | MIX | ADP/Initialization/OpenSearchDataModule.cs:35 | Report emits Endpoint (Redaction.DeIdentify), TimeoutSeconds with source, and a note. Health logs source name only (SE/...HealthContributorBase.cs:24); discovery warning logs exception type name only. |
| F7 | OWN(3) | ADP/Discovery/OpenSearchDiscoveryAdapter.cs:38 | Reads env vars OPENSEARCH_URLS and OPEN_SEARCH_URLS. No IsDevelopment/IsProduction read in ADP or SE. |

## V. Vector only

| Q | Code | Where | Note |
|---|---|---|---|
| V1 | SHARED(SearchEngineVectorRepository.Save) | SE/SearchEngineVectorRepository.cs:79 | One _bulk NDJSON call per Save(list), no chunking. Over MaxBatchPoints (default 1,024) throws ArgumentOutOfRange; over MaxRequestBytes (16 MiB) throws. Per-item Inserted/Updated/Conflict, NotGuaranteed atomicity. |
| V2 | MIX | ADP/OpenSearchDialect.cs:79 | Own: query.knn on __koan_vector with vector, k=candidates, size=candidates, optional filter. Shared Search loop (SE/...Repository.cs:208): candidates=min(Max, Top+1), doubles on tie at Top boundary until MaxSearchCandidates (10,000), then throws. |
| V2 | SHARED(SearchEngineVectorRepository.Similarity) | SE/SearchEngineVectorRepository.cs:654 | Metrics Cosine, Euclidean, DotProduct (dialect tokens cosinesimil, l2, innerproduct). Cosine: score as is. Euclidean: 1/(1+sqrt(1/s-1)). Dot: logistic of (s-1) or (1-1/s). Clamped to [0,1]. |
| V2 | SHARED(SearchEngineVectorRepository.Validate) | SE/SearchEngineVectorRepository.cs:567 | Top must be >0 and < MaxSearchCandidates else ArgumentOutOfRange; MinimumSimilarity in [0,1] filtered after scoring; Continuation rejected NotSupported. |
| V3 | SHARED(SearchEngineFilter.WriteLeaf) | SE/SearchEngineFilter.cs:212 | Eq, Ne, Gt, Gte, Lt, Lte, In, Nin, Has, HasAny, HasAll, HasNone, HasContains, Size, Exists, plus AllOf/AnyOf/Not (:160-170). Nested/dictionary paths supported. |
| V3 | SHARED(SearchEngineFilter.WriteEqual) | SE/SearchEngineFilter.cs:271 | Eq null = must_not exists(path): matches missing key only, not explicit null (null still adds exists, :94-98). Ne = must_not(Eq), so missing and null match; Ne null = exists. |
| V3 | SHARED(SearchEngineFilter.Add) | SE/SearchEngineFilter.cs:103 | Array: each scalar element indexed as a value (Eq/Has match any element), element count in sizes (Size), object elements flatten under the same path; nested array throws. |
| V3 | SHARED(SearchEngineFilter.Unsupported) | SE/SearchEngineFilter.cs:485 | Throws VectorFilterUnsupportedException: IgnoreCase (:205), unknown operator (:258), null range/substring value, negative Size, non-finite number, unknown value type, empty path segment. No approximate answer. |
| V3 | SHARED(SearchEngineFilter.WriteRange) | SE/SearchEngineFilter.cs:364 | Range is a keyword range over the canonical token; token carries a type prefix, but the range adds no type bound, so a bound compares lexicographically across prefixes at the same path. |
| V4 | SHARED(SearchEngineFilter.Canonical) | SE/SearchEngineFilter.cs:445 | Same function on write (Add :118,:123) and filter (:276,:305,:381): s:, b:, n: (sortable hex of double), g:, d:, t:, dt:, dto:, du:, x:, Enum as n:. |
| V4 | SHARED(SearchEngineFilter.Sortable) | SE/SearchEngineFilter.cs:462 | All numeric kinds and enums pass through double; precision above 2^53 lost. Raw metadata stored separately and unnormalized in __koan_metadata (SE/...Repository.cs:385). |
| V5 | SHARED(SearchEngineVectorRepository.ValidateEmbedding) | SE/SearchEngineVectorRepository.cs:582 | Dimension must equal plan.Dimensions; finite values; zero-norm rejected for Cosine. Applied to point and query. ReadPoint rechecks stored length (:465). |
| V5 | OWN(10) | ADP/OpenSearchDialect.cs:44 | knn_vector, dimension, method hnsw, engine lucene, space_type. No m or ef parameters set. 1 shard, 0 replicas (:35-36). |
| V6 | ABSENT | SE/SearchEngineVectorRepository.cs:573 | Request.Text or SemanticWeight throws NotSupportedException ("does not claim portable hybrid text semantics"). |
| V7 | SHARED(SearchEngineVectorRepository.Delete) | SE/SearchEngineVectorRepository.cs:159 | By ids: scoped Fetch first, then _bulk delete only for visible ids; others reported Missing; 404/not_found Missing, 409 Conflict. Single id wraps the batch. |
| V7 | SHARED(SearchEngineVectorRepository.Clear) | SE/SearchEngineVectorRepository.cs:244 | By filter: _delete_by_query with scope predicate and identity, refresh=true, conflicts=proceed, 404 allowed. Only the scope's predicate, no caller filter. |
| V8 | SHARED(SearchEngineClient) | SE/SearchEngineClient.cs:16 | Created per repository (and per health probe) from named factory client. Timeout options.TimeoutSeconds (30 default). Retries GET and read-only POST only, on 429/502/503/504. |
| V8 | OWN(2) | ADP/Infrastructure/Constants.cs:28 | Dialect sets MaxAttempts 6 and delay 100 ms x attempt; SE defaults 3 and 50 ms (SE/SearchEngineConstants.cs:15-16) are not read by the client. |
| V9 | SHARED(SearchEngineVectorRepository.Save) | SE/SearchEngineVectorRepository.cs:72 | Single put uses refresh=true; _bulk refresh=true (:116, :197); _delete_by_query refresh=true (:258). Only Session visibility accepted. |

## G. What is left

### G1 store-specific spelling
- ADP/OpenSearchDialect.cs:18-24 metric tokens cosinesimil, l2, innerproduct.
- ADP/OpenSearchDialect.cs:26-58 index definition: knn setting, 1 shard, 0 replicas, dynamic false, alias.
- ADP/OpenSearchDialect.cs:46-53 knn_vector field with hnsw, lucene engine, space_type.
- ADP/OpenSearchDialect.cs:43 _meta koan_engine = "lucene".
- ADP/OpenSearchDialect.cs:60-77 mapping validation for knn_vector, dimension, method.
- ADP/OpenSearchDialect.cs:79-108 query.knn body with k, size, filter, track_total_hits false.
- ADP/OpenSearchVectorAdapterFactory.cs:10-22 container image opensearchproject/opensearch 3.7.0, port 9200, env and volume settings, health endpoint.
- ADP/Infrastructure/Constants.cs:9-11,16,28-29,32-34 provider name, priority, aliases, section, retry numbers, client and log names.
- ADP/Discovery/OpenSearchDiscoveryAdapter.cs:38-39,49-51 env var and Aspire key names.
- ADP/OpenSearchOptionsConfigurator.cs:18-21 provider, section, id, connection-string names.

### G2 logic that reads as generic (inside the adapter)
- ADP/Discovery/OpenSearchDiscoveryAdapter.cs:18-29 health check with bare HttpClient and endpoint normalization, about 12 lines.
- ADP/Discovery/OpenSearchDiscoveryAdapter.cs:31-47 explicit config order and env split on ';' and ',', about 17 lines.
- ADP/Initialization/OpenSearchDataModule.cs:22-33 service registration, about 12 lines.
- ADP/Initialization/OpenSearchDataModule.cs:35-55 provenance of Endpoint and TimeoutSeconds, about 20 lines.
- ADP/OpenSearchHealthContributor.cs:8-21 constructor pass-through, about 14 lines.
- ADP/OpenSearchOptionsConfigurator.cs:11-22 constructor pass-through plus names, about 12 lines.
- ADP/OpenSearchVectorAdapterFactory.cs:23-31 constructor pass-through, about 9 lines.
- ADP/Infrastructure/Constants.cs:14-24 config key strings repeated from the shared configurator's "{section}:Endpoint" literals, about 10 lines.

### G3 surprises
- ADP/OpenSearchDialect.cs:84 maxSearchCandidates parameter is unused in the body; interface demands it (SE/ISearchEngineVectorDialect.cs:46).
- ADP/Discovery/OpenSearchDiscoveryAdapter.cs:15 alias list repeated literally; same list at ADP/Infrastructure/Constants.cs:11.
- ADP/Discovery/OpenSearchDiscoveryAdapter.cs:47 ApplyConnectionParameters returns baseUrl unchanged.
- SE/SearchEngineConstants.cs:15-16 default MaxAttempts and RetryDelayMilliseconds were not referenced by any SE file read; dialect values drive the client.
- SE/SearchEngineVectorRepository.cs:274 VectorEnsureCreated also runs EnsureShape with create:true; Save paths do the same lazily.
- ADP/OpenSearchDialect.cs:98 filter object emitted when scope.Identity is non-empty even with no request filter; no TODO or HACK comments in ADP.
