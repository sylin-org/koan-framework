Adapter: InMemory vector (Koan.Data.Vector.Connector.InMemory). Directory: src/Connectors/Data/Vector/InMemory. Total .cs lines: 591 (bin and obj excluded).

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(246) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:14 | Over 100 lines: InMemoryVectorRepository 246 (14-259); InMemoryVectorStore 157 (261-417). Factory 67, others under 100. |
| A2 | OWN(246) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:14 | Repository has no base class; implements its interface members directly. Factory has no base; implements Create, Provider, Aliases, Dispose. |
| A3 | SHARED(IVectorSearchRepository) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:14 | Repository implements IVectorSearchRepository and IDescribesCapabilities. Factory implements IVectorAdapterFactory (InMemoryVectorAdapterFactory.cs:11). |
| A4 | OWN(7) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:40 | Describe adds Knn, Filters=FilterSupport.Full, BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections. Factory sets IsAutomaticFloor true (InMemoryVectorAdapterFactory.cs:25). |
| B1 | OWN(12) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:269 | Under one lock: existence check, then dictionary assignment. Returns Inserted or Updated. No native upsert. |
| B2 | OWN(3) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:278 | No insert-only path. Save always upserts; a duplicate key returns Updated and throws nothing. |
| B3 | OWN(35) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:56 | Repository validates all points, then store writes in one locked loop. No chunking. Per-item outcome reported. Atomicity reported NotGuaranteed (line 301). |
| B4 delete one | OWN(10) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:92 | Dictionary removal under lock, scope identity and predicate checked (store 313-321). |
| B4 delete many by ids | OWN(18) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:98 | Loop under one lock; per-item Deleted or Missing; not atomic (line 341). |
| B4 delete by predicate | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:98 | No request-level predicate delete. Scope predicate is applied only in Clear (see B4 delete all). |
| B4 delete all | OWN(16) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:158 | Clear removes points matching scope identity and scope predicate (store 354-369). |
| B5 conditional write | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:318 | No compare-and-set or version fence. Delete checks the scope predicate on the stored point under the same lock. |
| B6 transaction | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:48 | No transaction or unit of work; no session is carried to calls. |
| B7 key generation | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:48 | Keys come from the caller in VectorPoint.Id. Adapter generates none. |
| B8 expiry | ABSENT | src/Connectors/Data/Vector/InMemory/InMemoryVectorAdapterFactory.cs:53 | No TTL or sweep. Points persist until deleted or until the factory is disposed. |
| C1 get by id | OWN(5) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:70 | Dictionary lookup under lock; scope predicate checked on the stored point (store 308). |
| C1 get many | OWN(15) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:76 | Loop of single lookups, one lock per id. No chunking of the id set. |
| C2 filter translation | SHARED(DictionaryFilterEvaluator.Compile) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:124 | Compiled once per Search. Outcome for unanswerable operators is decided in the shared evaluator, not read here. |
| C3 filter meaning | UNSURE | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:131 | Searched: this directory's filter call sites (lines 124, 131, 372). Null, missing-key and case rules live in the shared evaluator; not established here. |
| C4 sort | OWN(8) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:138 | Vector rank only: similarity descending, then ordinal StableId. No field sort, so no null ordering. |
| C5 paging | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:114 | Top only: Top of 0 or less throws (114); result truncated to Top (145). Continuation throws NotSupported (120-121). No offset or keyset. |
| C6 streaming | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:14 | No stream method on this adapter. |
| C7 count, exists, aggregates | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:155 | Only the considered-candidate count in search execution metadata. No count or exists API. |
| C8 projection | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:150 | Search returns full metadata clone; Get returns the whole point. |
| C9 raw query | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:14 | No raw query surface. |
| C10 text search | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:118 | Text or SemanticWeight throws NotSupported (118-119). |
| D1 storage name | MIX | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:180 | SHARED(VectorAdapterNaming.GetOrCompute) gives the container. Adapter joins container, U+001F and space name into a route key (181). Naming: AsIs casing, '#' separator (Factory 27-33). |
| D2 secondary names | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:181 | No index, sequence or constraint names. The route key is the only composite name. |
| D3 identifier quoting | N/A | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:181 | No query text is produced. |
| D4 values in query text | N/A | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:124 | No query text. Values are compared in memory. |
| D5 field path | OWN(18) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:395 | Nested DataObject becomes a nested dictionary (ToBag, BagValue). No dotted path string is built here. |
| D6 text surgery | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:14 | No Replace, regex or string surgery on query text. |
| E1 container provisioning | OWN(6) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:171 | VectorEnsureCreated calls Store(), which creates the in-memory store on first use. Create only; no alter. |
| E2 index creation | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:123 | No index. Search scans the full scope snapshot (123-136). |
| E3 existing container validation | OWN(10) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:196 | Embedding length checked per call against plan (198-201). Existing store not validated; key-type mismatch throws (Runtime/InMemoryVectorStoreCatalog.cs:23-25). |
| E4 readiness and health | ABSENT | src/Connectors/Data/Vector/InMemory/InMemoryVectorAdapterFactory.cs:11 | No health probe and no health base class. |
| E5 caches | OWN(15) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorStoreCatalog.cs:6 | Route-to-store dictionary, bounded by MaxSpaces (catalog 26). Cleared only on Dispose (36-44). Point data bounded by MaxPointsPerSpace. |
| E6 client lifetime, retry | N/A | src/Connectors/Data/Vector/InMemory/InMemoryVectorAdapterFactory.cs:53 | No client. Factory disposes the catalog. No retry policy. |
| F1 scoping | MIX | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:274 | Adapter partitions by VectorScope.Identity and applies the scope predicate (308, 318, 359). Container name from SHARED naming with services (180). |
| F2 managed fields, soft delete | SHARED(VectorMetadata.Clone) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:150 | Clones metadata on write and read. No managed fields, soft delete or classification handled. |
| F3 serialization | N/A | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:387 | In-process. Metadata held as DataObject and a dictionary bag; nothing serialized. |
| F4 failure mapping | OWN(25) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:190 | Adapter throws its own InvalidOperation, Argument and NotSupported exceptions. No native errors. No message matching. |
| F5 options, discovery, auto | MIX | src/Connectors/Data/Vector/InMemory/Initialization/InMemoryVectorModule.cs:17 | SHARED(AddKoanOptions) binds Koan:Data:Vector:InMemory. Own positive-bound checks (Factory 55-63). Automatic floor at priority -100 (Infrastructure/Constants.cs:8). |
| F6 logs, facts | MIX | src/Connectors/Data/Vector/InMemory/Initialization/InMemoryVectorModule.cs:21 | SHARED(ProvenanceModuleWriter) receives version and three settings. No connection string or credential exists to emit. |
| F7 direct environment reads | ABSENT | src/Connectors/Data/Vector/InMemory/Initialization/InMemoryVectorModule.cs:21 | Report receives IHostEnvironment and does not read it. No IsDevelopment, IsProduction or env var reads. |
| V1 upsert batch | OWN(22) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:56 | Validates all points first, then one locked loop. No chunking. Capacity precheck at store 287. |
| V2 search | MIX | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:207 | Exact brute force over scope snapshot. Cosine uses SHARED(TensorPrimitives.CosineSimilarity) mapped to 0..1; Euclidean 1/(1+d); DotProduct sigmoid; other metrics throw. Top via Min (145). |
| V3 metadata filter | UNSURE | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:124 | Operator set and null, missing-key, array meaning live in shared DictionaryFilterEvaluator; not read. Adapter declares Filters Full (line 42). |
| V4 metadata normalisation | OWN(18) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:395 | Same dictionary bag built on write (ToBag, BagValue) and read by the filter (131, 372). Same form on both sides. |
| V5 dimension validation | OWN(10) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:196 | Length must equal plan dimensions; all values finite (196-205). Plan dimensions bounded by MaxDimensions (Factory 43-46). No index type or parameters. |
| V6 hybrid or lexical | ABSENT | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:118 | Lexical or hybrid request throws NotSupported. |
| V7 delete by id and by filter | OWN(16) | src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:313 | By id: 92-96 and store 313-321. By filter: no request-level filter delete; Clear removes by scope predicate (store 354-369). |
| V8 HTTP or driver client | N/A | src/Connectors/Data/Vector/InMemory/InMemoryVectorAdapterFactory.cs:50 | In-process. No HTTP or driver client, timeout or retry. |
| V9 write visibility | OWN(3) | src/Connectors/Data/Vector/InMemory/InMemoryVectorAdapterFactory.cs:47 | Only Session visibility accepted; Eventual throws (47-49). Writes are visible to the next search. |

G1. Store-specific spelling
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:181 route key joins container and space name with U+001F.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:264 dictionary keyed by (scope identity, id) under one lock.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:207-213 metric switch over System.Numerics.Tensors.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:215-238 native score to 0..1 similarity for each metric.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:378-382 StoredPoint holds a float array copy and a bag.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:395-412 bag conversion from DataObject and DataArray.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:240-249 metadata byte estimate; 16 bytes per opaque value.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:258 Ranked record.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:129 cancellation check every 64 candidates.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorStoreCatalog.cs:6 route dictionary typed as object.
- src/Connectors/Data/Vector/InMemory/InMemoryVectorAdapterFactory.cs:27-33 naming capability: EntityType, AsIs, '#' partition separator.
- src/Connectors/Data/Vector/InMemory/Infrastructure/Constants.cs:7-9 provider name, priority and aliases memory and inproc.
- src/Connectors/Data/Vector/InMemory/Infrastructure/Constants.cs:19-22 default bounds 256 spaces, 100000 points, 16384 dimensions, 1048576 metadata bytes.
- src/Connectors/Data/Vector/InMemory/InMemoryVectorOptions.cs:6-9 four bound properties.

G2. Generic logic
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:56-68 batch validate then write (about 13 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:76-90 get-many loop (about 15 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:124-155 filter, score, rank, truncate, clone (about 32 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:138-144 rank sort with identity tie-break (about 7 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:196-205 embedding validation (about 10 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:240-249 metadata byte budget (about 10 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:282-303 batch save with capacity precheck and per-item outcome (about 22 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:313-343 delete one and many (about 30 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:345-352 snapshot copies scope points before scoring (about 8 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:354-369 clear by scope predicate (about 16 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:178-183 store lookup and route build (about 6 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorStoreCatalog.cs:16-34 get-or-add with capacity limit (about 19 lines).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorStoreCatalog.cs:36-44 dispose guard (about 9 lines).
- src/Connectors/Data/Vector/InMemory/InMemoryVectorAdapterFactory.cs:55-63 option validation (about 9 lines).

G3. Surprises
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:371-372 Matches compiles the scope predicate on every call; Clear calls it per stored point (359-360).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:165-169 Sync is a no-op returning a completed task.
- src/Connectors/Data/Vector/InMemory/Initialization/InMemoryVectorModule.cs:21 Report takes IHostEnvironment and does not read it.
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:301 batch reports NotGuaranteed atomicity, yet capacity overflow throws before any write (287).
- src/Connectors/Data/Vector/InMemory/Runtime/InMemoryVectorRepository.cs:286-299 a duplicate id within one batch counts once as new, then reports Updated for the repeat.
