Chroma — src/Connectors/Data/Vector/Chroma — 1581 .cs lines (11 files; obj/ and bin/ excluded)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(1023) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:18 | ChromaRepository 816 lines, no base class; ChromaFilter 207 lines, static; ChromaClient 92 lines (under threshold). |
| A2 | N/A | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:18 | Repository has no base class. Factory has no base class; overrides Provider, Aliases, GetNamingCapability, Create. |
| A3 | SHARED(IVectorSearchRepository) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:18 | Repository: IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable. Factory: IVectorAdapterFactory (ChromaVectorAdapterFactory.cs:27). |
| A4 | MIX | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:52 | SHARED VectorCaps (Knn, Filters, BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections); own ChromaFilter.Capabilities, SupportsNegation=false. |
| B1 | OWN(8) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:60 | Prepare, ensure shape, then one native POST to upsert (line 382). No read before the write. |
| B2 | ABSENT | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:354 | Upsert only. No insert-only path and no duplicate-key error; single save returns no outcome. |
| B3 | OWN(34) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:69 | One upsert per batch, no chunking. Over MaxBatchPoints (default 1024) throws (806-811). Pre-read gives Inserted/Updated. NotGuaranteed atomicity (101). |
| B4 | OWN(60) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:130 | Delete one (130-140) and many (142-167): read check, then POST delete. No predicate delete on the API; delete-all via Clear(scope) (212-230). |
| B5 | ABSENT | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:60 | No compare-and-set or version fence. Batch save reads, then upserts (87-100). |
| B6 | N/A | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:101 | No transaction or session parameter on any write. Batch atomicity reported as NotGuaranteed. |
| B7 | OWN(35) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:730 | Caller supplies TKey. Key() stringifies: string verbatim, Guid "D", other IFormattable invariant. No generation. Scoped ids fold to UUIDv5 (698-720). |
| B8 | N/A | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:60 | No TTL field or call in any request body. |
| C1 | OWN(30) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:104 | Get one: ensure shape, then Fetch (108). Get many: one POST get with all ids (124). No chunking; over MaxBatchPoints throws (118). |
| C2 | OWN(190) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaFilter.cs:21 | Native where-clause written by hand. Unsupported nodes throw VectorFilterUnsupportedException (213-215). No memory fallback. Nested paths throw (92-94). |
| C3 | UNSURE | src/Connectors/Data/Vector/Chroma/Runtime/ChromaFilter.cs:98 | Eq and Ne against null throw (99, 103); IgnoreCase throws (90-91). Chroma $ne on absent keys not established in source; only comment at 12-13. |
| C4 | OWN(5) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:190 | Search results sorted in memory: similarity descending, then StableId ordinal (193). No store-side sort. |
| C5 | OWN(25) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:181 | No offset or keyset paging. Top must be above 0 and below MaxSearchCandidates (671). Window doubles up to MaxSearchCandidates, default 10,000 (197). Continuation throws (679). |
| C6 | ABSENT | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:169 | Search and reads return materialised results. No streaming surface. |
| C7 | OWN(14) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:598 | Count is internal only: GET count bounds the search window (177). No exists or aggregate API. |
| C8 | OWN(5) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:411 | Include list: metadatas always, embeddings only when requested (385-390). No field-level projection. |
| C9 | ABSENT | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:104 | No raw query API. |
| C10 | ABSENT | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:677 | Text and SemanticWeight requests throw NotSupportedException (677-678). |
| D1 | SHARED(VectorAdapterNaming.GetOrCompute) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:754 | Name computed by shared naming. Factory declares Separator "_", Casing AsIs (ChromaVectorAdapterFactory.cs:34-41). No post-change of the name. |
| D2 | N/A | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:295 | Collection carries only HNSW configuration and metadata. No secondary named objects. |
| D3 | OWN(1) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaClient.cs:98 | Uri.EscapeDataString on path segments. Not SQL-style quoting. |
| D4 | OWN(5) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:758 | Values travel in JSON bodies written by Utf8JsonWriter, never in query text. Path segments are escaped (758-761). |
| D5 | OWN(4) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaFilter.cs:95 | Key is "__koan_index." plus the segment. Nested or dotted paths throw (92-94). |
| D6 | ABSENT | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:760 | No Replace, regex or string surgery on finished query text in any file read. |
| E1 | OWN(35) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:259 | Lazy, on first use per collection. Save and EnsureCreated may create (create:true); reads only inspect. Create is POST collections (274), then GET and validate. |
| E2 | OWN(6) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:302 | HNSW only; metric written as hnsw.space (304). No other index kinds or parameters. Failure throws HttpRequestException (ChromaClient.cs:80-83). |
| E3 | OWN(24) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:316 | Checks hnsw.space equals metric, dimension equals plan when present, koan_model when set, id present. Mismatch throws WrongShape (820-822). |
| E4 | MIX | src/Connectors/Data/Vector/Chroma/ChromaHealthContributor.cs:15 | SHARED VectorAdapterHealthContributorBase. Own ProbeSource: GET heartbeat (ChromaClient.cs:38-42; Constants.cs:60). |
| E5 | OWN(20) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:32 | _collections maps collection name to id, per repository instance, unbounded. Entry removed on HTTP 404 (573) and re-read under _shapeGate. |
| E6 | MIX | src/Connectors/Data/Vector/Chroma/Runtime/ChromaClient.cs:14 | SHARED IHttpClientFactory client "chroma". Own timeout and bearer header (18-20). Retries 429/502/503/504, 3 attempts, 50 ms times attempt (74-77; Constants.cs:44-45). |
| F1 | OWN(30) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:698 | Scope arrives as a VectorScope value. Adapter folds identity into UUIDv5 ids (698-704), writes __koan_scope (ChromaFilter.cs:37), adds scope where to Fetch (654-665) and Clear (613-641). No ambient read. |
| F2 | MIX | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:345 | SHARED VectorMetadata ToJson/FromJson for the neutral blob. Own flat projection of top-level scalars, skipping nulls and containers (ChromaFilter.cs:41-46). No soft delete or classification found. |
| F3 | OWN(8) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:799 | System.Text.Json with hand-written Utf8JsonWriter. Responses parsed as JsonDocument (ChromaClient.cs:89). No serializer options or converters. |
| F4 | OWN(15) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaClient.cs:80 | Non-success becomes HttpRequestException carrying the status. 404 and 409 matched by status code (571; ChromaRepository.cs:280). No message-text matching. |
| F5 | MIX | src/Connectors/Data/Vector/Chroma/ChromaOptionsConfigurator.cs:24 | SHARED AdapterOptionsConfigurator, AdapterConnectionResolver, ServiceDiscoveryAdapterBase. Own endpoint precedence and Discover (53-74). "auto" means discovery (31, 76-77). |
| F6 | MIX | src/Connectors/Data/Vector/Chroma/Initialization/ChromaVectorModule.cs:48 | SHARED Redaction.DeIdentify, KoanLog. Endpoint de-identified in provenance; API key never reported; health log carries source only (ChromaHealthContributor.cs:21). |
| F7 | OWN(3) | src/Connectors/Data/Vector/Chroma/Discovery/ChromaDiscoveryAdapter.cs:37 | Reads CHROMA_URLS, CHROMA_URL, CHROMA_ENDPOINT (37-39). No IsDevelopment or IsProduction read found. |
| V1 | OWN(30) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:354 | One POST upsert per call, whole batch in one body (354-383). Size capped by MaxBatchPoints, default 1024. Not chunked. |
| V2 | OWN(40) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:777 | POST query, n_results = Top+1 or the ceiling when filtered or thresholded (180-183). Metrics cosine, euclidean, dot (763-769). Cosine 1-d/2; euclidean 1/(1+d); dot 1/(1+e^-(1-d)); clamped to [0,1]. Reports Approximate (208). |
| V3 | OWN(190) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaFilter.cs:98 | Eq, Ne, Gt, Gte, Lt, Lte, In, Nin translated (98-115). Null equality and null set members throw (99, 103, 141). Negation throws (61). Unknown operator throws (117). Absent-key meaning: see C3. |
| V4 | OWN(30) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaFilter.cs:168 | Same WriteIndexValue on write (45) and filter (126, 147). Dates "O", TimeSpan "c", Guid "D", bytes base64. Non-finite floats and unlisted types throw, also on write. |
| V5 | OWN(12) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:686 | Dimension and finiteness checked (686-693). Cosine zero-norm rejected (694-695). HNSW with metric only; no index parameters set (302-305). |
| V6 | ABSENT | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:677 | Hybrid and lexical requests throw NotSupportedException (677-678). |
| V7 | OWN(25) | src/Connectors/Data/Vector/Chroma/Runtime/ChromaRepository.cs:540 | Delete by id: POST delete with ids (540-555) after a read check. Delete by filter: only Clear(scope), POST delete with where (212-230, 613-641). |
| V8 | MIX | src/Connectors/Data/Vector/Chroma/Runtime/ChromaClient.cs:14 | SHARED IHttpClientFactory client. Timeout from options (18). Retries apply to every verb, including POST upsert and delete (74-77). |
| V9 | UNSURE | src/Connectors/Data/Vector/Chroma/ChromaVectorAdapterFactory.cs:51 | Only Session visibility accepted; writes are awaited POSTs (51-53). Whether the server index reflects a write before the next query is not established in source. |

## G. What is left

### G1. Store-specific spelling

- ChromaClient.cs:26-27: path api/v2/tenants/{tenant}/databases/{database}.
- ChromaRepository.cs:295-314: collection create body with configuration.hnsw.space and get_or_create false.
- ChromaRepository.cs:309-311: collection metadata keys koan_space and koan_model.
- Constants.cs:50-53 and ChromaFilter.cs:36-45: reserved keys __koan_id, __koan_metadata, __koan_index., __koan_scope.
- ChromaFilter.cs:98-119: operator objects $eq, $ne, $gt, $gte, $lt, $lte, $in, $nin.
- ChromaFilter.cs:55-58: $and and $or arrays.
- ChromaRepository.cs:643-650: always-true clause on __koan_id $ne "", because Chroma refuses an empty where (615-616).
- ChromaRepository.cs:474-493: query_embeddings, n_results, include lists.
- ChromaRepository.cs:377: upsert body always writes documents as null.
- ChromaRepository.cs:763-769: hnsw space names cosine, l2, ip.
- ChromaRepository.cs:777-779: distance-to-similarity formulas for Chroma distance semantics.
- ChromaClient.cs:20: Authorization Bearer header.
- ChromaVectorAdapterFactory.cs:13-23: container image, port, volume and health settings for the service registration.

### G2. Generic logic

- ChromaRepository.cs:87-101: batch pre-read and Inserted/Updated classification (about 15 lines).
- ChromaRepository.cs:178-203: search window widening and tie resolution at the cutoff (about 26 lines).
- ChromaRepository.cs:259-293: EnsureShape create-or-inspect under a gate (about 35 lines).
- ChromaRepository.cs:316-339: ValidateShape checks (about 24 lines).
- ChromaRepository.cs:559-577: stale collection-id retry (about 19 lines).
- ChromaRepository.cs:613-641: clear where assembly (about 29 lines).
- ChromaRepository.cs:706-728: scope fold to UUIDv5 with SHA-1 and byte swap (about 23 lines).
- ChromaRepository.cs:730-749: key stringify and ParseKey conversion (about 20 lines).
- ChromaClient.cs:50-92: send loop, transient retry, empty-body handling (about 43 lines).
- ChromaFilter.cs:50-119: condition tree and leaf dispatch with rejection (about 70 lines).
- ChromaFilter.cs:168-196: index value conversion (about 29 lines).
- ChromaOptionsConfigurator.cs:53-74: discovery fallback (about 22 lines).
- ChromaVectorAdapterFactory.cs:75-85: option validation (about 11 lines).
- ChromaRoute.cs:15-23: endpoint normalisation (about 9 lines).

### G3. Surprises

- ChromaClient.cs:35-36: Delete(...) is declared and never called in these files.
- ChromaRepository.cs:232-237: Sync is a no-op returning a completed task.
- ChromaRepository.cs:274-282: the created response is bound with using and the block is empty.
- ChromaRepository.cs:792-797: Result(response, operation) ignores its operation argument.
- ChromaRepository.cs:833: Ranked.RawDistance is set (534) but never read.
- ChromaClient.cs:104: ChromaResponse.IsConflict is not referenced in these files.
- ChromaOptions.cs:38: Readiness property is not referenced in these files.
- ChromaDiscoveryAdapter.cs:23: a new HttpClient per health check instead of IHttpClientFactory.
- ChromaClient.cs:47: Dispose disposes an HttpClient owned by IHttpClientFactory (ChromaClient.cs:16).
- No TODO, HACK or FIXME in the 11 files.
