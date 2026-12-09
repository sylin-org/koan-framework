Weaviate — src/Connectors/Data/Vector/Weaviate — 1525 .cs lines (12 files)

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(734) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:17 | WeaviateRepository<TEntity,TKey>; no base class; implements IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable |
| A1 | OWN(204) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:10 | WeaviateFilter static class; metadata projection and filter writer; no base or interfaces |
| A1 | OWN(116) | src/Connectors/Data/Vector/Weaviate/WeaviateOptionsConfigurator.cs:12 | WeaviateOptionsConfigurator; base AdapterOptionsConfigurator<WeaviateOptions> |
| A2 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:17 | Repository has no base class and overrides nothing; Describe, Dispose, DisposeAsync are interface implementations |
| A2 | ABSENT | src/Connectors/Data/Vector/Weaviate/WeaviateVectorAdapterFactory.cs:34 | Factory has no base class and overrides nothing; implements IVectorAdapterFactory (Provider, Aliases, GetNamingCapability, Create) |
| A3 | SHARED(IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:17 | All implemented by WeaviateRepository |
| A3 | SHARED(IVectorAdapterFactory) | src/Connectors/Data/Vector/Weaviate/WeaviateVectorAdapterFactory.cs:34 | Implemented by WeaviateVectorAdapterFactory |
| A3 | SHARED(IAdapterOptions) | src/Connectors/Data/Vector/Weaviate/WeaviateOptions.cs:7 | Implemented by WeaviateOptions |
| A4 | OWN(5) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:51 | Describe sets VectorCaps.Knn, Filters, ScoreNormalization, DynamicCollections; no Supports* property |
| A4 | OWN(13) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:12 | Filters value is FilterSupport.Uniform: nestedPaths true, ignoreCase false, ops Eq Ne In Nin Has HasAny HasAll HasNone Size Exists |
| A4 | OWN(1) | src/Connectors/Data/Vector/Weaviate/WeaviateVectorAdapterFactory.cs:16 | KoanService attribute declares "session-visibility=true", "vector-search=true", "filters=true", "protocol=http" |

## B. Writes

| Q | Code | Where | Note |
|---|---|---|---|
| B1 | OWN(11) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:372 | No read. POST v1/objects; on 409 or 422 falls back to PUT replace |
| B2 | OWN(7) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:378 | Save is upsert; no duplicate exception. Conflict status accepted by WeaviateClient.cs:70 |
| B3 | OWN(30) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:67 | Per-item POST/PUT loop, not a native bulk call. Max 1024 points (Constants.cs:40). Not atomic. Per-item Inserted or Updated from one pre-fetch |
| B4 | OWN(54) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:129 | Delete one (129-138), delete by ids (140-164), Clear with scope predicate (201-213), DELETE per object (512-517). No delete-all call |
| B5 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:57 | No conditional or version-fenced write API; only consistency_level=ALL |
| B6 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:97 | No transaction; batch results report BatchAtomicity.NotGuaranteed; session not carried |
| B7 | OWN(12) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:565 | Caller supplies key; storage id is UUIDv5 of collection, scope identity and key, namespace Constants.cs:61 |
| B8 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:384 | No TTL or expiry property written by WriteObject |

## C. Reads

| Q | Code | Where | Note |
|---|---|---|---|
| C1 | OWN(28) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:107 | Get by id is GET v1/objects with include=vector. Get many is one GET per distinct id, run via Task.WhenAll; no chunking; bounded by MaxBatchPoints |
| C2 | OWN(180) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:54 | Predicate becomes GraphQL where JSON. Unsupported node or operator throws VectorFilterUnsupportedException (lines 60, 97) |
| C3 | OWN(25) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:70 | Eq null and Ne null test property presence. String comparison is case-sensitive; IgnoreCase throws (line 65). Values are type-tagged |
| C4 | OWN(5) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:179 | Sort only on search results: similarity descending, then ordinal StableId. No sort on Get or Query. Nulls not applicable |
| C5 | OWN(25) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:174 | No paging. Top-K with candidate expansion, bounded by MaxSearchCandidates (default 10000; checked at line 523). No offset or cursor; continuation throws (line 531) |
| C6 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:17 | No streaming method on the repository |
| C7 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:17 | No count, aggregate or exists method. Existence is Get returning null |
| C8 | OWN(3) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:460 | Search selects fixed fields koanId, koanMetadata, _additional{distance id}; Get includes vector |
| C9 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:460 | No raw query surface; GraphQL text is internal only |
| C10 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:529 | Text or SemanticWeight rejected with NotSupportedException |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:550 | SHARED(VectorAdapterNaming.GetOrCompute) computes logical name. OWN(11) PhysicalName: non-alnum to underscore, capitalise first, truncate 48, append "_" plus 16 hex of SHA-256 |
| D2 | ABSENT | src/Connectors/Data/Vector/Weaviate/Infrastructure/Constants.cs:52 | No secondary names. Fixed property names koanId, koanMetadata, koanTerms only |
| D3 | OWN(1) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:714 | Path segments use Uri.EscapeDataString. GraphQL class name is interpolated unescaped (line 460) |
| D4 | OWN(8) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:124 | Not parameterised. Filter tokens concatenated into GraphQL text (base64url only). Embedding floats and limit concatenated (WeaviateRepository.cs:452, 483) |
| D5 | OWN(10) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:133 | Adapter builds path: length-prefixed segments joined by U+001F, base64url. Segments come from shared Filter |
| D6 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:200 | No string surgery on query text. Replace calls act on base64 token bytes only |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | OWN(100) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:253 | Lazy on first use under SemaphoreSlim. GET schema; if absent POST v1/schema (create only from Save or EnsureCreated); GET again; validate |
| E2 | OWN(37) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:290 | Only hnsw index, distance from Distance(). Properties indexFilterable and indexSearchable set per property. Create failures throw HttpRequestException (WeaviateClient.cs:80) |
| E3 | OWN(28) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:328 | Checks description contract marker, vectorizer none, distance, fixed properties. Dimensions checked only inside the marker |
| E4 | MIX | src/Connectors/Data/Vector/Weaviate/WeaviateHealthContributor.cs:15 | SHARED(VectorAdapterHealthContributorBase.ProbeSource). OWN(6): GET /v1/.well-known/ready via WeaviateClient.Probe (WeaviateClient.cs:37) |
| E5 | OWN(8) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:31 | ConcurrentDictionary of collection names known ready, per repository instance. Never invalidated; not bounded. Plus _shapeGate |
| E6 | OWN(45) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateClient.cs:49 | HttpClient from IHttpClientFactory "weaviate", disposed with repository. Timeout TimeoutSeconds. Retry up to 3 attempts on 429, 502, 503, 504, linear 50 ms backoff |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | OWN(12) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:566 | Scope.Identity folded into storage id; Scope.Predicate used only in Clear (line 206). Search reads no scope, only request.Filter (line 459) |
| F2 | OWN(30) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:26 | Adapter projects metadata into koanTerms terms. Metadata byte limit 1 MiB checked in Prepare (WeaviateRepository.cs:362). No soft delete or classification |
| F3 | MIX | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:660 | SHARED(VectorMetadata.ToJson/FromJson). OWN(15): hand-written Utf8JsonWriter bodies (290-404), JsonDocument reads (WeaviateClient.cs:90). Metadata base64-wrapped |
| F4 | MIX | src/Connectors/Data/Vector/Weaviate/WeaviateClient.cs:80 | HTTP status becomes HttpRequestException with operation name. GraphQL errors and shape errors become InvalidOperationException. SHARED(VectorFilterUnsupportedException). No message matching |
| F5 | MIX | src/Connectors/Data/Vector/Weaviate/WeaviateOptionsConfigurator.cs:24 | SHARED(AdapterOptionsConfigurator, AdapterConnectionResolver.ResolveRoutedConnection). OWN(~75): endpoint precedence, discovery, zen-garden intent, defaults. "auto" honoured only for legacy connection string |
| F6 | OWN(12) | src/Connectors/Data/Vector/Weaviate/Initialization/WeaviateVectorModule.cs:34 | Report adds Endpoint (de-identified) and TimeoutSeconds settings. Log on discovery fallback logs exception type only. API key and upstream bodies not reported |
| F7 | MIX | src/Connectors/Data/Vector/Weaviate/Discovery/WeaviateDiscoveryAdapter.cs:37 | Reads WEAVIATE_URLS, WEAVIATE_URL, WEAVIATE_ENDPOINT directly. SHARED(KoanEnv.OrchestrationMode) at WeaviateOptionsConfigurator.cs:109. No IsDevelopment or IsProduction read |

## V. Vector only

| Q | Code | Where | Note |
|---|---|---|---|
| V1 | OWN(7) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:89 | No batch endpoint; one request per point. Max 1024 points per call (Constants.cs:40) |
| V2 | OWN(70) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:444 | nearVector GraphQL, limit min(MaxSearchCandidates, Top+1). Metrics cosine, l2-squared, dot. Similarity: 1-d/2, 1/(1+sqrt d), logistic(-d); clamped [0,1] (line 607) |
| V3 | OWN(180) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:70 | Exact pre-filter. Eq, Ne, In, Nin, Has, HasAny, HasAll, HasNone, Size, Exists. Null means presence test. Unsupported operator throws (line 97) |
| V4 | OWN(30) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:138 | Same Canonical encoding on write (Project, via WeaviateRepository.cs:369) and filter. Numerics normalised to decimal G29, so int and double of equal value match |
| V5 | OWN(11) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:538 | Length equals plan dimensions, all values finite, cosine rejects zero norm. Index hnsw with distance only; no other index parameters set |
| V6 | ABSENT | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:529 | No hybrid or lexical search; request with Text or SemanticWeight throws NotSupportedException |
| V7 | OWN(23) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:129 | Delete by id: GET then DELETE. Delete by filter: Clear(scope) selects by scope predicate, bounded by MaxClearPoints |
| V8 | OWN(45) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateClient.cs:13 | Client created per repository and per health probe from named IHttpClientFactory client. Timeout from options. POST, PUT and DELETE retried on transient status without idempotency check |
| V9 | OWN(38) | src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:215 | Writes use consistency_level=ALL. Sync polls GET v1/nodes until queue length 0 and status READY, bounded by VisibilityTimeoutSeconds. Called after each write |

## G. What is left

### G1. Store-specific spelling
- GraphQL nearVector, where and _additional text built by concatenation: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:450-460
- GraphQL count preflight: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:483
- REST paths v1/schema, v1/objects, v1/nodes, v1/graphql: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:225, 262, 272, 376, 428
- consistency_level=ALL on writes and reads: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:376, 380, 428, 515
- Class body fields vectorizer none, vectorIndexType hnsw, invertedIndexConfig.indexNullState: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:290-304
- Property dataType text, text[], blob with tokenization field: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:314-326
- Distance names cosine, l2-squared, dot: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:599-605
- Filter operators ContainsAny, ContainsNone, ContainsAll on path koanTerms: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:124
- Index status fields vectorQueueLength, vectorIndexingStatus, READY: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:676-678
- Response fields _additional.distance and nodes/shards: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:470, 667-672
- Weaviate object ids are UUIDv5 with byte-swapped namespace: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:568-590
- Bearer auth header: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateClient.cs:19
- Readiness path /v1/.well-known/ready: src/Connectors/Data/Vector/Weaviate/Infrastructure/Constants.cs:59
- Container defaults (image, tag 1.37.6, env flags, port 8080): src/Connectors/Data/Vector/Weaviate/WeaviateVectorAdapterFactory.cs:13-33
- Discovery env vars WEAVIATE_URLS, WEAVIATE_URL, WEAVIATE_ENDPOINT: src/Connectors/Data/Vector/Weaviate/Discovery/WeaviateDiscoveryAdapter.cs:37-39

### G2. Generic logic
- Session-only visibility gate at create: src/Connectors/Data/Vector/Weaviate/WeaviateVectorAdapterFactory.cs:61 (about 3 lines)
- Top-K candidate expansion and stable tie resolution: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:174 (about 25 lines)
- Batch save prefetch then per-item outcome: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:85 (about 13 lines)
- Lazy double-checked collection provisioning under a gate: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:253 (about 36 lines)
- Schema validation of an existing collection: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:328 (about 28 lines)
- Retry loop on transient statuses: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateClient.cs:60 (about 20 lines)
- Similarity normalisation and threshold conversion: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:607 (about 24 lines)
- Boolean filter composition with negation pushdown: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:54 (about 25 lines)
- Canonical value encoding for terms: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:136 (about 29 lines)
- Metadata term projection: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateFilter.cs:26 (about 27 lines)
- Visibility polling loop and readiness check: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:215 (about 37 lines)
- Endpoint precedence and discovery fallback: src/Connectors/Data/Vector/Weaviate/WeaviateOptionsConfigurator.cs:24 (about 50 lines)
- Zen Garden intent parsing and resolution: src/Connectors/Data/Vector/Weaviate/WeaviateOptionsConfigurator.cs:75 (about 31 lines)
- Options validation: src/Connectors/Data/Vector/Weaviate/WeaviateVectorAdapterFactory.cs:81 (about 13 lines)
- Bounded clear with preflight: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:201 (about 13 lines)

### G3. Surprises
- Search takes VectorScope but Query uses only request.Filter; scope.Predicate is not applied on the search path: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:166, 444-460
- Explicit Endpoint value "auto" is used verbatim; only the legacy connection string treats "auto" as automatic: src/Connectors/Data/Vector/Weaviate/WeaviateOptionsConfigurator.cs:29-31
- WeaviateOptions.Readiness is declared and never read in this adapter: src/Connectors/Data/Vector/Weaviate/WeaviateOptions.cs:19
- Empty using block after collection create; the create response is not inspected: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:272-276
- Named-vector shape accepted on read ("default" key) only: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:647
- Save of many performs one GET per id before any write: src/Connectors/Data/Vector/Weaviate/Runtime/WeaviateRepository.cs:85, 406-419
- Comment on MaxClearPoints ties the bound to Weaviate's 10,000 ceiling: src/Connectors/Data/Vector/Weaviate/Infrastructure/Constants.cs:41-42
- No TODO, HACK or FIXME comments in the adapter directory
