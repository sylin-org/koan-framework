Elasticsearch vector adapter | src/Connectors/Data/Vector/ElasticSearch | 325 `.cs` lines (8 files, excluding obj/); shared sub-layer src/Koan.Data.Vector.SearchEngine (1,876 lines) opened to confirm every SHARED row. Paths below: `ES/` = src/Connectors/Data/Vector/ElasticSearch, `SE/` = src/Koan.Data.Vector.SearchEngine.

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | N/A | ES/ElasticSearchDialect.cs:7 | No adapter type over 100 lines; largest is ElasticSearchDialect, 99 lines, internal sealed, implements ISearchEngineVectorDialect. |
| A1 | SHARED(SearchEngineVectorRepository<TEntity,TKey>) | SE/SearchEngineVectorRepository.cs:18 | 764 lines, sealed; IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable. |
| A1 | SHARED(SearchEngineFilter) | SE/SearchEngineFilter.cs:11 | 500 lines, static; filter compiler plus metadata projection writer. |
| A2 | SHARED(SearchEngineVectorRepository<TEntity,TKey>) | SE/SearchEngineVectorAdapterFactoryBase.cs:327 | Adapter has no repository type. The shared factory base builds the shared repository with the dialect. No overrides. |
| A2 | MIX | ES/ElasticSearchVectorAdapterFactory.cs:23 | Sealed, derives SearchEngineVectorAdapterFactoryBase<ElasticSearchOptions>; overrides only `Aliases` (line 30, ["elastic"]). Passes ElasticSearchDialect.Instance. |
| A2 | MIX | ES/ElasticSearchHealthContributor.cs:8 | Derives SearchEngineHealthContributorBase<ElasticSearchOptions>; no overrides; constructor forwards dialect and log-action string. |
| A2 | MIX | ES/ElasticSearchOptionsConfigurator.cs:11 | Derives SearchEngineOptionsConfigurator<>; overrides four string properties: ProviderName, Section, ProviderId, ConnectionStringName (lines 18-21). |
| A2 | OWN(52) | ES/Discovery/ElasticSearchDiscoveryAdapter.cs:9 | Derives ServiceDiscoveryAdapterBase; overrides ServiceName, Aliases, GetFactoryType, ValidateServiceHealth, ReadExplicitConfiguration, GetEnvironmentCandidates, ApplyConnectionParameters, ReadAspireServiceDiscovery. |
| A3 | SHARED(SearchEngineVectorRepository.IVectorSearchRepository) | SE/SearchEngineVectorRepository.cs:19 | Repository implements IVectorSearchRepository and IDescribesCapabilities. Factory base implements IVectorAdapterFactory (SE/SearchEngineVectorAdapterFactoryBase.cs:279). |
| A3 | MIX | ES/ElasticSearchDialect.cs:7 | Adapter implements only ISearchEngineVectorDialect. Health via VectorAdapterHealthContributorBase (SE health base:259); discovery via IServiceDiscoveryAdapter (module:28). |
| A4 | OWN(6) | ES/ElasticSearchVectorAdapterFactory.cs:10 | `[ProviderPriority(20)]` (Constants.cs:10); `[KoanService]` Capabilities strings: protocol=http, vector-search=true, filters=true, session-visibility=true (line 13). |
| A4 | SHARED(SearchEngineVectorRepository.Describe) | SE/SearchEngineVectorRepository.cs:55 | Knn, Filters(SearchEngineFilter.Capabilities), BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections. |
| A4 | SHARED(SearchEngineFilter.Capabilities) | SE/SearchEngineFilter.cs:13 | Operators Eq, Ne, Gt, Gte, Lt, Lte, In, Nin, Has, HasAny, HasAll, HasNone, HasContains, Size, Exists; nestedPaths true; ignoreCase false. |
| D1 | SHARED(SearchEngineVectorRepository.IndexAlias) | SE/SearchEngineVectorRepository.cs:594 | Logical name from VectorAdapterNaming.GetOrCompute (not opened). Token: `koan-` + lowercased readable (<=190) + 24-hex SHA256; then `-` + 16-hex SHA256(space); cut to 240. |
| D1 | SHARED(SearchEngineVectorAdapterFactoryBase.GetNamingCapability) | SE/SearchEngineVectorAdapterFactoryBase.cs:303 | Style EntityType, separator "-", casing AsIs, MaxIdentifierBytes 220. Adapter only registers DefaultStorageNameResolver (ES/Initialization/ElasticSearchDataModule.cs:26). |
| D2 | SHARED(SearchEngineVectorRepository.Backing) | SE/SearchEngineVectorRepository.cs:624 | Write alias = the computed name; physical index `{alias}-000001`, created with is_write_index (SearchEngineIndexSchema.WriteAlias:578). |
| D3 | SHARED(SearchEngineVectorRepository.Escape) | SE/SearchEngineVectorRepository.cs:732 | Index name in URL path via Uri.EscapeDataString; no quoting function in the adapter. |
| D4 | SHARED(SearchEngineVectorRepository.Json) | SE/SearchEngineVectorRepository.cs:711 | Bodies built with Utf8JsonWriter; values never concatenated into query JSON. URL path holds only escaped alias and hex StorageId (line 72). |
| D5 | SHARED(SearchEngineFilter.Key) | SE/SearchEngineFilter.cs:472 | Metadata path = lowercase hex SHA256 of segments joined by U+001F; compared via nested `__koan_index.values.path`. |
| D6 | SHARED(SearchEngineFilter.WriteWildcard) | SE/SearchEngineFilter.cs:347 | Replace on the literal escapes backslash, `*`, `?` for the HasContains wildcard. No Replace or regex in the adapter. |
| E1 | MIX | SE/SearchEngineVectorRepository.cs:292 | Lazy on first use (EnsureShape): GET alias; if 404 and create, Policy.Demand(SchemaOrAdmin), PUT `{alias}-000001`, GET again, validate. Adapter supplies body (dialect:26-56, OWN 30). |
| E2 | MIX | ES/ElasticSearchDialect.cs:46 | Only dense_vector with index:true, dims, similarity; no index_options set. 1 shard, 0 replicas (lines 34-35). Create PUT tolerates 400 (shared:313); a 404 on re-GET throws. |
| E3 | MIX | SE/SearchEngineVectorRepository.cs:328 | Shared checks one backing index, write alias, _meta contract/space/metric/model, field types. Adapter checks vector type, dims, similarity (dialect:58-70, OWN 13). |
| E4 | SHARED(SearchEngineHealthContributorBase.ProbeSource) | SE/SearchEngineHealthContributorBase.cs:262 | New SearchEngineClient, GET /_cluster/health; success status only, body not read. Base VectorAdapterHealthContributorBase(provider, participation). |
| E5 | SHARED(SearchEngineVectorRepository._ready) | SE/SearchEngineVectorRepository.cs:33 | Per-repository ConcurrentDictionary of validated aliases; unbounded, never invalidated. Adapter holds only static ElasticSearchDialect.Instance (dialect:9). Naming cache inside VectorAdapterNaming not opened. |
| E6 | SHARED(SearchEngineClient..ctor) | SE/SearchEngineClient.cs:26 | One client per repository from IHttpClientFactory named client; Timeout=TimeoutSeconds (30); ApiKey or Basic header. Adapter: plain AddHttpClient(name) (module:32). |
| E6 | SHARED(SearchEngineClient.Send) | SE/SearchEngineClient.cs:110 | Retry only requests flagged readOnly, statuses 429, 502, 503, 504, up to MaxAttempts 3 total, delay 50 ms x attempt. Writes never retried; 500 and timeouts not retried. |
| E6 | OWN(8) | ES/Discovery/ElasticSearchDiscoveryAdapter.cs:23 | Discovery health check creates a fresh `new HttpClient{Timeout}` per call, unauthenticated GET /_cluster/health, success status only, no retry. |
| F1 | SHARED(SearchEngineFilter.Write) | SE/SearchEngineFilter.cs:46 | Adapter reads no ambient context. It passes `scope.Identity` through (dialect:90-94); shared adds `term __koan_scope` and hashes identity into StorageId (repo:626). |
| F2 | N/A | SE/SearchEngineVectorRepository.cs:371 | No managed fields, soft delete or classification in vector points; adapter handles none. |
| F3 | MIX | ES/ElasticSearchDialect.cs:26 | Hand-written Utf8JsonWriter bodies; metadata via VectorMetadata.ToJson (repo:367), no own converters, no options object. |
| F4 | SHARED(SearchEngineClient.Send) | SE/SearchEngineClient.cs:118 | Non-accepted status throws HttpRequestException (status code only, no body). No message-text matching. Bulk item 409 -> MutationOutcome.Conflict (repo:517). |
| F4 | OWN(1) | ES/ElasticSearchDialect.cs:23 | Unknown VectorMetric throws NotSupportedException. Factory base rejects non-Session visibility (SE factory base:321). |
| F5 | MIX | SE/SearchEngineOptionsConfigurator.cs:35 | Endpoint: `Koan:Data:ElasticSearch:Endpoint`, else ConnectionString or ConnectionStrings:ElasticSearch unless "auto" (case-insens.), else Discover() (500 ms health timeout), else localhost:9200. |
| F5 | OWN(52) | ES/Discovery/ElasticSearchDiscoveryAdapter.cs:31 | Candidates: explicit Endpoint/ConnectionString/ConnectionStrings:ElasticSearch; env ELASTICSEARCH_URLS or ELASTIC_URLS split on ; ,; Aspire services:elasticsearch|elastic:default:0. Aliases elastic, es. |
| F5 | SHARED(SearchEngineVectorAdapterFactoryBase.ResolveRoute) | SE/SearchEngineVectorAdapterFactoryBase.cs:331 | Per-source endpoint and ApiKey/Username/Password through AdapterConnectionResolver; options validated in ctor (lines 353-366). |
| F6 | MIX | ES/Initialization/ElasticSearchDataModule.cs:49 | Provenance: Endpoint via Redaction.DeIdentify, TimeoutSeconds, one note. Shared health log has source name only (health base:266). Discovery logging in base class not opened. |
| F6 | SHARED(SearchEngineRoute.NormalizeEndpoint) | SE/SearchEngineRoute.cs:212 | Invalid-endpoint exception text includes the raw endpoint string. |
| F7 | OWN(2) | ES/Discovery/ElasticSearchDiscoveryAdapter.cs:38 | Environment.GetEnvironmentVariable for ELASTICSEARCH_URLS and ELASTIC_URLS. Shared configurator reads KoanEnv.OrchestrationMode (SE configurator:69). No IsDevelopment/IsProduction. |
| V1 | SHARED(SearchEngineVectorRepository.Save) | SE/SearchEngineVectorRepository.cs:79 | One `_bulk` NDJSON call, no chunking. Count over MaxBatchPoints (1,024) throws ArgumentOutOfRange; body over MaxRequestBytes (16 MiB) throws. Returns per-item outcomes, NotGuaranteed. |
| V2 | OWN(27) | ES/ElasticSearchDialect.cs:72 | `knn` {field, query_vector, k=candidates, num_candidates=min(Max, candidates*4), filter}; `size`=candidates; track_total_hits false. |
| V2 | SHARED(SearchEngineVectorRepository.Search) | SE/SearchEngineVectorRepository.cs:216 | candidates=min(MaxSearchCandidates, Top+1); doubles on identity tie at the cut; throws at the bound. Top must be >0 and <MaxSearchCandidates (default 10,000). |
| V2 | MIX | ES/ElasticSearchDialect.cs:18 | Cosine -> "cosine"; Euclidean -> "l2_norm"; DotProduct -> "max_inner_product". Scores converted in shared Similarity (repo:654). |
| V2 | SHARED(SearchEngineVectorRepository.Similarity) | SE/SearchEngineVectorRepository.cs:654 | Cosine: native score as is. Euclidean: 1/(1+sqrt(1/s-1)). Dot: logistic(s>=1 ? s-1 : 1-1/s). Clamped [0,1]; MinimumSimilarity applied client-side. |
| V3 | SHARED(SearchEngineFilter.WriteLeaf) | SE/SearchEngineFilter.cs:199 | Operators as in A4. Unsupported operator, node, value type, ignoreCase or negative size throws VectorFilterUnsupportedException; never approximated. |
| V3 | SHARED(SearchEngineFilter.WriteEqual) | SE/SearchEngineFilter.cs:271 | Eq null = must_not exists. Ne = must_not(Eq), so a missing key matches Ne. Has/HasAny match any array element; Size via sizes projection. Adapter passes filter only (dialect:90-94). |
| V4 | SHARED(SearchEngineFilter.Canonical) | SE/SearchEngineFilter.cs:445 | Same function on write projection (lines 118, 123) and filter (276, 381): typed prefix tokens; numbers as sortable hex of double; case-sensitive strings. |
| V5 | SHARED(SearchEngineVectorRepository.ValidateEmbedding) | SE/SearchEngineVectorRepository.cs:582 | Length must equal plan.Dimensions, all finite, cosine rejects zero norm. Mapping: dense_vector, dims, index:true, similarity (dialect:48-51); no HNSW parameters set. |
| V6 | SHARED(SearchEngineVectorRepository.Validate) | SE/SearchEngineVectorRepository.cs:573 | request.Text or SemanticWeight throws NotSupportedException. No hybrid capability declared. |
| V7 | SHARED(SearchEngineVectorRepository.Delete) | SE/SearchEngineVectorRepository.cs:159 | By id: fetch (ids query), then `_bulk` delete for found ids, refresh=true; absent ids reported Missing. Count capped by MaxBatchPoints. |
| V7 | SHARED(SearchEngineVectorRepository.Clear) | SE/SearchEngineVectorRepository.cs:244 | By filter: `_delete_by_query` using scope.Predicate and identity, conflicts=proceed, 404 allowed. No other delete-by-filter method. |
| V8 | SHARED(SearchEngineClient..ctor) | SE/SearchEngineClient.cs:26 | Created per repository in the repository ctor (repo:52); timeout 30 s default; response buffer cap MaxResponseBytes 64 MiB. Retried: Get and Post(readOnly:true) on 429/502/503/504. |
| V8 | OWN(3) | ES/ElasticSearchDialect.cs:13 | Adapter supplies HttpClientName "elasticsearch", MaxAttempts 3 and RetryDelay 50 ms, forwarded from SearchEngineConstants.Defaults (Constants.cs:26-29). |
| V9 | SHARED(SearchEngineVectorRepository.Save) | SE/SearchEngineVectorRepository.cs:72 | `refresh=true` on single save, `_bulk` save and delete (97, 196) and delete_by_query (258). Factory throws for any visibility other than Session (factory base:321). Sync is a no-op (repo:267). |

## G. What is left

### G1 Store-specific spelling (adapter)
- Metric tokens cosine / l2_norm / max_inner_product: ES/ElasticSearchDialect.cs:18-24.
- Index body: 1 shard, 0 replicas, `exclude_source_vectors:false`, `dynamic:false`, `dense_vector` (dims, index:true, similarity): ES/ElasticSearchDialect.cs:26-56.
- Mapping validation of `dense_vector` type, dims, similarity: ES/ElasticSearchDialect.cs:58-70.
- kNN body `knn.field/query_vector/k/num_candidates/filter`, `num_candidates` = 4 x candidates capped: ES/ElasticSearchDialect.cs:72-98.
- Container spec: image docker.elastic.co/elasticsearch/elasticsearch, tag 9.4.3, port 9200, env discovery.type, xpack.security.enabled, ES_JAVA_OPTS, volume: ES/ElasticSearchVectorAdapterFactory.cs:11-21.
- Provider id "elasticsearch", priority 20, alias "elastic": ES/Infrastructure/Constants.cs:9-11.
- Config section `Koan:Data:ElasticSearch` and key names: ES/Infrastructure/Constants.cs:16-20; ConnectionStringName "ElasticSearch": ES/ElasticSearchOptionsConfigurator.cs:21.
- Discovery env vars ELASTICSEARCH_URLS, ELASTIC_URLS, Aspire keys, aliases "elastic","es": ES/Discovery/ElasticSearchDiscoveryAdapter.cs:15,38-39,50-51.
- Health path value is `SearchEngineConstants.HealthPath` "/_cluster/health" (shared; adapter re-exports at Constants.cs:33).

### G2 Logic that reads as generic (adapter)
- ValidateServiceHealth: new HttpClient, GET health, status check, ~12 lines: ES/Discovery/ElasticSearchDiscoveryAdapter.cs:18-29.
- Environment-variable candidate splitting and DiscoveryCandidate projection, ~10 lines: ES/Discovery/ElasticSearchDiscoveryAdapter.cs:36-45.
- Explicit configuration read order (Endpoint, ConnectionString, ConnectionStrings): ES/Discovery/ElasticSearchDiscoveryAdapter.cs:31-34, ~4 lines; the shared configurator repeats the same order (SE/SearchEngineOptionsConfigurator.cs:32-34).
- Report(): endpoint and timeout provenance settings plus note, ~20 lines: ES/Initialization/ElasticSearchDataModule.cs:35-54.
- Register(): options, configurator, health, discovery, factory (twice), HttpClient, ~11 lines: ES/Initialization/ElasticSearchDataModule.cs:22-33.
- Constants.Defaults and HealthPath forward shared constants, ~8 lines: ES/Infrastructure/Constants.cs:26-33.
- Configurator class with four string overrides, ~12 lines: ES/ElasticSearchOptionsConfigurator.cs:11-22.
- Candidate arithmetic `min(max, max(c, c*4))`, 1 line: ES/ElasticSearchDialect.cs:79.
- "Elasticsearch" display name repeated as a literal in dialect:11, configurator:18, discovery:24, factory:11.

### G3 Surprises
- `ValidateEngineMapping` takes `meta` and never reads it: ES/ElasticSearchDialect.cs:58-70.
- `Math.Max(candidates, checked(candidates * 4))` is always the second term, so the Max is redundant: ES/ElasticSearchDialect.cs:79.
- Discovery health check sends no ApiKey or Basic header, unlike SearchEngineClient (SE/SearchEngineClient.cs:29-36), and builds its own HttpClient outside IHttpClientFactory: ES/Discovery/ElasticSearchDiscoveryAdapter.cs:23.
- Option key strings are defined in Constants.Configuration.Keys and again as `$"{section}:..."` in the shared configurator; only Report and discovery use the adapter copy: ES/Infrastructure/Constants.cs:18-20 vs SE/SearchEngineOptionsConfigurator.cs:32-33.
- Options configurator registered with AddSingleton, not TryAddEnumerable like the other registrations: ES/Initialization/ElasticSearchDataModule.cs:25.
- Provider aliases differ between factory (["elastic"]) and discovery (["elastic","es"]): ES/Infrastructure/Constants.cs:11 vs ES/Discovery/ElasticSearchDiscoveryAdapter.cs:15.
- Shared configurator blocks on discovery with `GetAwaiter().GetResult()`: SE/SearchEngineOptionsConfigurator.cs:71.
- No TODO, HACK or workaround comments in the adapter.
