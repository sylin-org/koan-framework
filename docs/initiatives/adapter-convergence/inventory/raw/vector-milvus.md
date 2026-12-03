Milvus (vector) | src/Connectors/Data/Vector/Milvus | 1501 .cs lines across 12 files (namespace Koan.Data.Vector.Connector.Milvus)

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 MilvusRepository<TEntity,TKey> (~802 lines) | OWN(802) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:16 | Sealed; no base class; implements IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable |
| A1 MilvusFilter (~137 lines) | OWN(137) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:9 | Static class; no base class or interfaces |
| A2 Repository base and overrides | OWN(790) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:16 | No base class. Overrides Describe, Save x2, Get x2, Delete x2, Search, Clear, Sync, VectorEnsureCreated, Dispose, DisposeAsync |
| A2 Factory base and members | OWN(66) | src/Connectors/Data/Vector/Milvus/MilvusVectorAdapterFactory.cs:23 | Implements IVectorAdapterFactory directly; members Provider, Aliases, GetNamingCapability, Create, ResolveRoute |
| A3 Capability interfaces | SHARED(IVectorSearchRepository) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:17 | MilvusRepository implements it; also IDescribesCapabilities (line 18) |
| A3 Factory, discovery, health, options | SHARED(IVectorAdapterFactory) | src/Connectors/Data/Vector/Milvus/MilvusVectorAdapterFactory.cs:23 | Discovery via ServiceDiscoveryAdapterBase (Discovery/MilvusDiscoveryAdapter.cs:11); health via VectorAdapterHealthContributorBase (MilvusHealthContributor.cs:15); options via AdapterOptionsConfigurator (MilvusOptionsConfigurator.cs:12) |
| A4 Capability values set in Describe | MIX | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:50 | Shared VectorCaps: Knn, Filters, BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections. Filters value is own (MilvusFilter.cs:11) |
| A4 Filter support value | OWN(12) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:11 | nestedPaths true; ignoreCase false; ops Eq, Ne, In, Nin, Has, HasAny, HasAll, HasNone, Exists |
| A4 Naming and service attribute values | OWN(15) | src/Connectors/Data/Vector/Milvus/MilvusVectorAdapterFactory.cs:13 | Naming FullNamespace, separator _, AsIs casing; service capabilities protocol=http, vector-search=true, filters=true, session-visibility=true |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:670 | Logical name from SHARED(VectorAdapterNaming.GetOrCompute); OWN PhysicalName maps non-alnum to _, prefixes k_, truncates to 230, appends 16-hex SHA-256 |
| D2 | OWN(10) | src/Connectors/Data/Vector/Milvus/Infrastructure/Constants.cs:56 | Fixed wire names koan_id, koan_logical_id, koan_vector, koan_metadata, index koan_vector_hnsw; contract field koan_contract_v1_ plus 24-hex hash |
| D3 | OWN(3) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:135 | Escape doubles backslash and quote for path segments. Collection names are not quoted. Delete ids use JsonSerializer.Serialize (MilvusRepository.cs:634) |
| D4 | OWN(40) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:101 | Not parameterised: filter values inlined as literals. Strings JSON-serialised. Concatenated: escaped paths, delete id list, clear filter |
| D5 | OWN(9) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:84 | Builds koan_metadata["seg"] per segment with escaped segment text; empty or whitespace segments throw |
| D6 | OWN(1) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:135 | String Replace only inside Escape, on segment values; no surgery on finished query text |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | OWN(35) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:242 | Triggered by first use from every operation; creates only when create is true (Save paths). Steps: describe, create, describe, validate, await load |
| E2 | OWN(20) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:306 | HNSW only on koan_vector, metric from plan, M 16, efConstruction 200. Create failure throws via client; no index-failure fallback |
| E3 | OWN(47) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:351 | Checks dynamic fields off, fixed fields with type and primary role, dimension param, HNSW index with metric. Mismatch throws WrongShape |
| E4 | MIX | src/Connectors/Data/Vector/Milvus/MilvusHealthContributor.cs:15 | Base SHARED(VectorAdapterHealthContributorBase); probe OWN posts collections/list (Runtime/MilvusClient.cs:29) |
| E5 | OWN(10) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:31 | _readyCollection string plus SemaphoreSlim per repository instance. Never invalidated, so an externally dropped collection stays marked ready |
| E6 | MIX | src/Connectors/Data/Vector/Milvus/Runtime/MilvusClient.cs:14 | HttpClient from SHARED(IHttpClientFactory) named milvus; one client per repository instance; timeout TimeoutSeconds; OWN retry on 429, 502, 503, 504 |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | OWN(12) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:686 | Storage id is SHA-256 of collection, scope.Identity and key. Clear applies scope.Predicate as filter. No ambient context read |
| F2 | ABSENT | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:61 | No soft delete, managed fields or classification. Write and schema paths call SHARED(DataSourcePlan.Demand) only |
| F3 | MIX | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:443 | Metadata via SHARED(VectorMetadata.ToJson/FromJson); request bodies hand-written with OWN Utf8JsonWriter (line 762) |
| F4 | OWN(30) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusClient.cs:68 | HTTP failure becomes HttpRequestException; provider code becomes MilvusRejectedException. Missing is matched on codes and on message text (line 90) |
| F5 | MIX | src/Connectors/Data/Vector/Milvus/MilvusOptionsConfigurator.cs:26 | Shared SHARED(AdapterOptionsConfigurator) and SHARED(AdapterConnectionResolver). OWN endpoint precedence: explicit key, legacy string, ConnectionStrings, then discovery; auto means discovery |
| F6 | OWN(20) | src/Connectors/Data/Vector/Milvus/MilvusVectorModule.cs:48 | Endpoint reported via Redaction.DeIdentify; token never reported. Health logs source only. Discovery fallback logs exception type name |
| F7 | MIX | src/Connectors/Data/Vector/Milvus/Discovery/MilvusDiscoveryAdapter.cs:41 | OWN reads MILVUS_URLS, MILVUS_URL, MILVUS_ENDPOINT. SHARED(KoanEnv.OrchestrationMode) in options configurator (line 63). No IsDevelopment or IsProduction reads |

## V. Vector

| Q | Code | Where | Note |
|---|---|---|---|
| V1 | OWN(45) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:470 | One upsert POST per batch, no chunking. Batch size capped at MaxBatchPoints (1024) in DemandBatch (line 786). Batch save pre-fetches to report Inserted or Updated |
| V2 | OWN(60) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:555 | Search limit is min(MaxSearchCandidates, Top+1), ef is max(64, candidates). Tie at Top boundary doubles candidates. Metrics COSINE, L2, IP |
| V2 score formula | OWN(25) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:708 | Cosine (raw+1)/2; Euclidean 1/(1+sqrt(raw)); DotProduct logistic; clamped to [0,1]. Accuracy reported as Approximate |
| V3 | OWN(140) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:26 | Eq, Ne, In, Nin, Has, HasAny, HasAll, HasNone, Exists translated. IgnoreCase and other operators throw. Null-or-missing handled as is-null branches; empty set throws |
| V4 | UNSURE | src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:101 | Write uses SHARED(VectorMetadata.ToJson); filter formats dates, Guid and TimeSpan itself. Agreement on write-side format not established from this directory |
| V5 | OWN(11) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:658 | Length must equal plan dimensions; values must be finite; cosine rejects zero norm. Applied to points and query embeddings |
| V6 | ABSENT | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:649 | Text or SemanticWeight throws NotSupportedException |
| V7 | OWN(15) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:628 | Delete by id uses koan_id in [...] filter. No delete by predicate; Clear queries ids then deletes, bounded by MaxClearPoints (10000) |
| V8 | MIX | src/Connectors/Data/Vector/Milvus/Runtime/MilvusClient.cs:14 | Client from SHARED(IHttpClientFactory); timeout 30s default. OWN retries all POSTs on 429, 502, 503, 504, max 3 attempts, linear 50 ms delay |
| V9 | OWN(35) | src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:399 | Awaits LoadStateLoaded within VisibilityTimeoutSeconds. Upsert retries on code 1804. consistencyLevel Strong on create, search, query. Non-Session visibility rejected in factory (MilvusVectorAdapterFactory.cs:50) |

## G. What is left

### G1. Store-specific spelling

- Milvus REST v2 paths for create, describe, load state, load, upsert, get, search, query, delete (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:262, 279, 406, 420, 472, 506, 561, 608, 630).
- Collection schema: autoID false, dynamic field off, VarChar koan_id(64) primary key, VarChar koan_logical_id(512), FloatVector, JSON metadata, Bool contract field (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:286-303).
- Index parameters and metric strings COSINE, L2, IP; HNSW M and efConstruction (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:700-706, 309-316).
- Provider codes 1804 (not loaded) and 100, 1001, 1100 (missing) (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:463; src/Connectors/Data/Vector/Milvus/Runtime/MilvusClient.cs:92).
- Vector dimension check via params key dim as string (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:392-395).
- Upsert acknowledgement via upsertCount (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:495-497).
- Delete filter syntax koan_id in [...] (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:634).
- Search ef parameter and searchParams wrapper (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:576-582).
- Filter operators json_contains, json_contains_any, json_contains_all, is null, is not null (src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:44-66).
- Collection name limit of 230 characters plus hash (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:679-681).
- Readiness probe body dbName and success codes 0 or 200 (src/Connectors/Data/Vector/Milvus/Discovery/MilvusDiscoveryAdapter.cs:26, 31).
- Default endpoint http://localhost:19530 and container image settings (src/Connectors/Data/Vector/Milvus/Infrastructure/Constants.cs:36; src/Connectors/Data/Vector/Milvus/MilvusVectorAdapterFactory.cs:13-22).

### G2. Generic logic

- Shape ensure, create, validate, load state machine, about 35 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:242-276).
- Shape validation of fields and index, about 47 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:351-397).
- Await-loaded poll with deadline, about 35 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:399-433).
- Search tie-resolution loop with candidate doubling, about 34 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:166-199).
- Batch save pre-fetch and outcome derivation, about 30 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:67-96).
- Batch get and delete with distinct storage ids and outcome lists, about 50 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:105-164).
- Transient HTTP retry with backoff, about 30 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusClient.cs:54-84).
- Upsert retry on not-loaded code, about 16 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:453-468).
- Filter negation as De Morgan over operator table, about 42 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusFilter.cs:26-67).
- Embedding validation including cosine zero norm, about 11 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:658-668).
- Options validation in factory, about 14 lines (src/Connectors/Data/Vector/Milvus/MilvusVectorAdapterFactory.cs:71-84).
- Endpoint precedence and discovery fallback, about 50 lines (src/Connectors/Data/Vector/Milvus/MilvusOptionsConfigurator.cs:24-75).
- Clear as bounded query then delete, about 14 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:201-214).
- Similarity normalisation and clamp, about 11 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:708-718).
- Route endpoint normalisation, about 12 lines (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRoute.cs:23-34).

### G3. Surprises

- Discovery health probe uses new HttpClient directly, not IHttpClientFactory, and posts a hard-coded database default; it sends no bearer token (src/Connectors/Data/Vector/Milvus/Discovery/MilvusDiscoveryAdapter.cs:22, 26).
- Comment admits a workaround for Milvus 1804 on fresh standalone deployments (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:450-452).
- MilvusRejectedException.Operation is set but no read of it exists in this directory (src/Connectors/Data/Vector/Milvus/Runtime/MilvusClient.cs:113).
- Contract field name is a hash over plan name and model, so a model change alters the required schema field (src/Connectors/Data/Vector/Milvus/Runtime/MilvusRepository.cs:690-698).

## Counts

- Rows: 35. UNSURE: 1 (V4).
