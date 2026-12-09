Qdrant — src/Connectors/Data/Vector/Qdrant — 1566 .cs lines (11 files)

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(1067) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:18 | Types over 100 lines: QdrantRepository<TEntity,TKey> 787 (no base class); QdrantFilter 280 (static class, no base). |
| A2 | OWN(787) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:18 | Repository: no base class, no overrides. Factory QdrantVectorAdapterFactory.cs:24 (OWN 85): no base class, no overrides. |
| A3 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:19 | Shared interfaces: IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable on repository; IVectorAdapterFactory on factory (QdrantVectorAdapterFactory.cs:27). |
| A4 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:52 | Shared VectorCaps.* names; own Describe (7 lines) sets Knn, Filters, BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections. Filter operator list QdrantFilter.cs:10-17 (OWN 8). Attribute string capabilities at QdrantVectorAdapterFactory.cs:16. |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:641 | Collection name from shared VectorAdapterNaming.GetOrCompute. Own: naming capability (QdrantVectorAdapterFactory.cs:34-41, 8 lines); Escape on URL path only. Name not altered. |
| D2 | ABSENT | src/Connectors/Data/Vector/Qdrant/Infrastructure/Constants.cs:51 | No payload index or other secondary name created. Named vector takes plan name (QdrantRepository.cs:306); metadata keys koan_space, koan_model. |
| D3 | OWN(1) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:745 | Uri.EscapeDataString on collection name in URL path. No SQL-style quoting. |
| D4 | OWN(35) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantFilter.cs:241 | Values go through Utf8JsonWriter, never concatenated. Concatenated text is field key (QdrantFilter.cs:223) and escaped collection in URL. |
| D5 | OWN(7) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantFilter.cs:218 | Builds "__koan_index." plus segments joined by dot. Rejects empty or dot-containing segments (lines 220-222). |
| D6 | ABSENT | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantClient.cs:57 | No Replace or regex on query text. Only TrimStart('/') on relative URL path. |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:262 | Lazy on first use per collection. Shared DataSourcePlan.Demand (:279). Own: GET, PUT with allowConflict, GET and validate (~38 lines), plus WriteCollection (:301-319). |
| E2 | ABSENT | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:301 | No payload index or HNSW parameters sent. Collection PUT carries vector size, distance and metadata only. Qdrant defaults apply. |
| E3 | OWN(25) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:321 | Checks named vector present, size equals plan dimensions, distance equals metric (case-insensitive), model metadata when plan.Model set. Else throws WrongShape (:762). |
| E4 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantClient.cs:33 | Probe GETs /readyz (Infrastructure/Constants.cs:56). Shared base VectorAdapterHealthContributorBase (QdrantHealthContributor.cs:15). Own probe about 15 lines. |
| E5 | OWN(12) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:32 | ConcurrentDictionary of collection names that passed shape check. Only successes cached, never invalidated, per repository instance. Instance lifetime is set by shared callers. |
| E6 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantClient.cs:13 | HttpClient from shared IHttpClientFactory, named "qdrant". Timeout from options. Own retry: 3 attempts, linear 50 ms times attempt, on 429/502/503/504 (lines 55-73, 88-90). Disposed with repository. |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | OWN(35) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:574 | Scope identity folded into point id via UUIDv5 (:574); stored as payload __koan_scope (:381); Clear adds scope match (:727). Search and Sync do not read scope. |
| F2 | OWN(12) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:355 | Handles only the cosine norm: computed on write, stored as __koan_norm (:382), multiplied back into vector on read (:458-463). No soft delete or classification. |
| F3 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:351 | Shared VectorMetadata.ToJson and FromJson for metadata JSON. Own: hand-written Utf8JsonWriter bodies (about 400 lines), JsonDocument parse (QdrantClient.cs:83). No options or converters. |
| F4 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantClient.cs:74 | Non-accepted status throws HttpRequestException with operation and status; body not included. Unsupported filters throw shared VectorFilterUnsupportedException (QdrantFilter.cs:277). No message matching. |
| F5 | MIX | src/Connectors/Data/Vector/Qdrant/QdrantOptionsConfigurator.cs:24 | Shared AdapterOptionsConfigurator base. Own: endpoint precedence, "auto" check on legacy value (:72-73), discovery skipped when DisableAutoDetection (:51-53), fallback localhost:6333 (:49-70). |
| F6 | MIX | src/Connectors/Data/Vector/Qdrant/Initialization/QdrantVectorModule.cs:48 | Report emits Endpoint via shared Redaction.DeIdentify, TimeoutSeconds and one note. ApiKey not reported. NormalizeEndpoint error echoes raw endpoint (Runtime/QdrantRoute.cs:14-15). |
| F7 | OWN(7) | src/Connectors/Data/Vector/Qdrant/Discovery/QdrantDiscoveryAdapter.cs:37 | Reads env vars QDRANT_URLS, QDRANT_URL, QDRANT_ENDPOINT. No IsDevelopment or IsProduction read in this directory. |

## V. Vector

| Q | Code | Where | Note |
|---|---|---|---|
| V1 | OWN(15) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:748 | No chunking. Batch over MaxBatchPoints (default 1024) throws. One PUT with ?wait=true (:106-111). Batch save reads existing ids first (:93). |
| V2 | OWN(90) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:470 | POST points/query, named vector, exact=false, candidates Top+1 doubling to MaxSearchCandidates on boundary tie (:188-206). Top must be >0 and <MaxSearchCandidates (:543). Metrics Cosine, Euclidean, DotProduct. Similarity at :652-663. |
| V3 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantFilter.cs:44 | Shared filter node types and FilterSupport. Own translation about 195 lines. IgnoreCase and unlisted operators throw. Eq with a set uses first value (:229). Eq null becomes is_null. Ne is must_not match. |
| V4 | OWN(35) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantFilter.cs:241 | Index write (WriteIndex :33) and filter use the same WriteValue, so same normalisation. Dates ISO "O", TimeSpan "c". Non-finite double throws (:256-257, :273). |
| V5 | OWN(12) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:558 | Checks length equals plan dimensions, finite values, non-zero norm for cosine. Index type and parameters: none sent (WriteCollection :301-319). |
| V6 | ABSENT | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:549 | Text or SemanticWeight set throws NotSupportedException. No lexical or hybrid search. |
| V7 | OWN(40) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:141 | Delete by id: Fetch then DeleteIds with wait=true (:149). Delete by predicate: Clear(scope) only (:216-233). Empty scope posts filter with empty must, matching all points. |
| V8 | MIX | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantClient.cs:13 | HttpClient from shared IHttpClientFactory, one per repository. Timeout and api-key header from own code. Own retry applies to every verb, including PUT and POST delete (:68). |
| V9 | OWN(10) | src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:746 | Writes use ?wait=true (:746, :230, :534). Result status must be "completed" (:694-701). Sync is a no-op (:235). Eventual visibility rejected at factory (QdrantVectorAdapterFactory.cs:51). |

## G. What is left

### G1. Store-specific spelling

- Filter JSON shapes: must, should, must_not, is_null, is_empty, values_count, range, match any/value, has_id. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantFilter.cs:44-239
- Points REST paths: points, points/scroll, points/query, points/delete?wait=true. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:427-430, 500-502, 533-535
- Collection body: named vector slot with size and distance; metadata koan_space and koan_model. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:301-319
- Distance names Cosine, Euclid, Dot. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:644-650
- Score transforms per metric and threshold inversion. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:652-676
- Named vector selected with `using`. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:483
- UUIDv5 with fixed namespace and byte swap. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:593-615
- Non-negative integer ids stored as Qdrant numeric ids. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:575-590
- Completed status check on mutations. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:694-701
- 409 accepted on collection PUT. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:281-286
- /readyz readiness path and api-key header. src/Connectors/Data/Vector/Qdrant/Infrastructure/Constants.cs:56; src/Connectors/Data/Vector/Qdrant/Runtime/QdrantClient.cs:19
- Discovery env vars and Aspire service keys. src/Connectors/Data/Vector/Qdrant/Discovery/QdrantDiscoveryAdapter.cs:37-50
- Container image, ports, volume and health settings. src/Connectors/Data/Vector/Qdrant/QdrantVectorAdapterFactory.cs:12-23
- Tie-break by ordinal StableId string. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:193-197
- Exact=false query parameter. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:489

### G2. Generic logic

- Search tie-break expansion loop, about 19 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:188-206
- Batch save read-then-write outcome computation, about 20 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:93-113
- Batch delete existence check and Missing outcomes, about 16 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:162-177
- Double-checked shape gate with create-then-validate, about 38 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:262-299
- Shape validation against plan, about 25 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:321-345
- Transient-status retry loop, about 19 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantClient.cs:55-73
- Request validation and bounds, about 18 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:539-556
- Embedding validation, about 11 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:558-568
- Options validation in factory, about 11 lines. src/Connectors/Data/Vector/Qdrant/QdrantVectorAdapterFactory.cs:71-81
- Endpoint precedence and discovery fallback, about 45 lines. src/Connectors/Data/Vector/Qdrant/QdrantOptionsConfigurator.cs:24-70
- Fetch expected-id map and payload read, about 45 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:400-445
- Metadata byte cap in Prepare, about 13 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:347-359
- Cosine norm rescale on read, about 8 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:458-463
- Response buffering with byte cap, about 5 lines. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantClient.cs:80-84

### G3. Surprises

- Search and Sync accept a VectorScope and never read it. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:180-192, 235-240
- Clear with an empty scope posts a filter with empty must, which matches every point. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantRepository.cs:221-227; src/Connectors/Data/Vector/Qdrant/Runtime/QdrantFilter.cs:24-31
- Eq with a set value silently keeps the first value. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantFilter.cs:229
- Retry applies to PUT and POST writes, not only reads. src/Connectors/Data/Vector/Qdrant/Runtime/QdrantClient.cs:68
- Discovery health check uses a new HttpClient, not IHttpClientFactory. src/Connectors/Data/Vector/Qdrant/Discovery/QdrantDiscoveryAdapter.cs:23
- Defaults.Port is declared and never read in this directory. src/Connectors/Data/Vector/Qdrant/Infrastructure/Constants.cs:34
- QdrantOptions.Readiness is set but nothing in this directory reads it. src/Connectors/Data/Vector/Qdrant/QdrantOptions.cs:32
- Report takes an IHostEnvironment parameter it does not use. src/Connectors/Data/Vector/Qdrant/Initialization/QdrantVectorModule.cs:34

## Count

UNSURE rows: 0
