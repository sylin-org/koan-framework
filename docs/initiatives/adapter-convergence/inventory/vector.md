---
type: ASSESSMENT
domain: data
title: "Adapter inventory: vector family"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: read-only inventory of the eleven vector adapters and the SearchEngine sub-layer, per the method in
    README.md; facts and candidates only, no decisions
---

# Adapter inventory: vector family

Method: [README](README.md). Decision this feeds: [ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md).
Raw reports: `raw/vector-<adapter>.md` (one per adapter, plus `raw/vector-searchengine.md`).

Columns: **Chr** Chroma, **Mil** Milvus, **Qdr** Qdrant, **Wea** Weaviate, **Mon** MongoAtlasVector, **Pgv** PgVector,
**Red** RedisVector, **Sql** SqliteVec, **InM** InMemory, **SE** `Koan.Data.Vector.SearchEngine` (sub-layer),
**ES** ElasticSearch, **OS** OpenSearch. Paths below are relative to `src/` unless they start with `src/`.

## Layer today

What the vector family's shared layer already offers, by signature (search only, no full read).

`Koan.Data.Vector.Abstractions`

| Type | Path | What it is |
|---|---|---|
| `IVectorSearchRepository<TEntity,TKey>` | `src/Koan.Data.Vector.Abstractions/IVectorSearchRepository.cs:6` | The one repository contract. Scoped members (`Save`, `Get`, `Delete`, `Search(VectorSearchRequest, VectorScope)`, `Clear`, `Sync`) plus older unscoped members (`Upsert`, `UpsertMany`, `Search(VectorQueryOptions)`, `GetEmbedding(s)`, `Flush`, `ExportAll`), all default-implemented |
| `IVectorAdapterFactory` | `IVectorAdapterFactory.cs:16` | Extends `IAdapterFactory`; `Create(sp, VectorSpacePlan)`; source-only overload throws by default |
| `VectorSpacePlan` | `VectorSpacePlan.cs:4` | Immutable per-space decision: Source, Name, Dimensions, Metric, Visibility, Model |
| `VectorScope` | `VectorScope.cs:7` | Framework-compiled isolation: Identity, Values, Predicate, ResidualPredicate |
| `VectorSearchRequest` | `VectorSearchRequest.cs:6` | Embedding, Top, Filter, Space, MinimumSimilarity, Text, SemanticWeight, Continuation |
| `VectorSearchResult`, `VectorSearchExecution`, `VectorMatch`, `VectorPoint`, `VectorQueryOptions`, `VectorQueryResult`, `VectorExportBatch` | same folder | Records. `VectorQueryOptions` validates `TopK > 0` (`VectorQueryOptions.cs:31`) |
| `VectorMetric`, `VectorVisibility`, `VectorSearchAccuracy`, `VectorTotalKind` | same folder | Enums: Cosine/Euclidean/DotProduct; Session/Eventual; Exact/Approximate |
| `VectorCaps` | `Capabilities/VectorCaps.cs:10` | 12 capability tokens (Knn, Filters, Hybrid, NativeContinuation, StreamingResults, MultiVectorPerEntity, BulkUpsert, BulkDelete, AtomicBatch, ScoreNormalization, DynamicCollections, ScopeIsolation) and `Describe(source)` |
| `VectorMetadata` | `VectorMetadata.cs:11` | `Clone`, `FromJson`, `FromDictionary`, `ToJson` for `DataObject` metadata |
| `IOverlayNamingAware` | `IOverlayNamingAware.cs:12` | Optional overlay-naming rule for stores that refuse `__`. **No implementer in `src/`** |
| `IDecoratedVectorRepository` | `IDecoratedVectorRepository.cs:8` | Exposes the inner repository behind a decorator |
| `IVectorAdapterParticipation`, `IVectorProviderResolver`, `VectorAdapterAttribute`, `VectorInstructions` | same folder | Election and registration markers |
| `VectorSchema*` (attribute, descriptor, registry, auto-generator 284 lines) | `Schema/` | Metadata schema description; not consumed by any adapter report |

`Koan.Data.Vector`

| Type | Path | What it is |
|---|---|---|
| `ScopedVectorRepository<TEntity,TKey>` (538) | `src/Koan.Data.Vector/ScopedVectorRepository.cs:56` | Isolation decorator over every adapter: stamps managed fields into metadata on write, **ANDs the scope predicate into `request.Filter` on search** (`:238`), runs storage guards, fails closed when the adapter lacks `VectorCaps.Filters` |
| `VectorFilterCoordinator` | `Querying/VectorFilterCoordinator.cs:22` | `Validate`/`Gate`: splits the filter against the adapter's declared `FilterSupport` with `FilterSplitter`; any residual throws `VectorFilterUnsupportedException` |
| `VectorAdapterNaming` | `Naming/VectorAdapterNaming.cs:27` | `GetOrCompute<TEntity>(sp, factory, source)`: logical space name through the shared storage-name pipeline; warns when a pinned name defeats isolation |
| `VectorAdapterHealthContributorBase` | `VectorAdapterHealthContributorBase.cs:8` | Health loop over sources; adapter supplies `ProbeSource(source, ct)` |
| `VectorService` (224), `VectorProviderCatalog`, `VectorAdapterParticipation`, `VectorConfig(s)` | root | Provider election, repository resolution and decoration |
| `Vector<TEntity>` (383), `VectorData<TEntity>`, `VectorQuery`, `VectorRetrieveOptions` | root, `Querying/` | Application facades |
| `VectorSpaceBuilder`, `VectorSpaceDeclarationCatalog`, `VectorSpaceContributionExtensions` | `Composition/` | Space declaration inside `AddKoan(...)` |
| `VectorMetadataMaterializer` | `Runtime/` | Metadata to entity |
| `VectorFilterUnsupportedException`, `VectorCoordinationException`, `VectorProvenanceKeys`, `VectorDataModule` | root | Errors, facts keys, module |

Root types adapters cite (not surveyed): `FilterSupport`, `FilterSplitter`, `DictionaryFilterEvaluator`
(`src/Koan.Data.Abstractions/Filtering/`; the evaluator is documented as the vector filter "convergence oracle"),
`OverlayNamingRule`, `AdapterConnectionResolver`, `AdapterOptionsConfigurator`, `ServiceDiscoveryAdapterBase`,
`DataSourcePlan.Demand`, `Redaction.DeIdentify`, `KoanEnv.OrchestrationMode`.

`Koan.Data.Vector.SearchEngine` (sub-layer, 1,876 lines): repository (747), filter compiler and projection (490),
HTTP client with retry (127), index-schema helpers (102), abstract factory base, options configurator, health base,
and `ISearchEngineVectorDialect` — the 10 members a search-engine adapter supplies: `DisplayName`, `ProviderName`,
`HttpClientName`, `HealthPath`, `MaxAttempts`, `RetryDelayMilliseconds`, `MapMetricToken`, `WriteIndexDefinition`,
`ValidateEngineMapping`, `WriteKnnSearchBody` (`src/Koan.Data.Vector.SearchEngine/ISearchEngineVectorDialect.cs:7`).

## Matrix

Cell = the code from the raw report. Notes in a cell are at most a few words; the raw report has `path:line`.

### A. Shape

| Q | Chr | Mil | Qdr | Wea | Mon | Pgv | Red | Sql | InM | SE | ES | OS |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| A1 own lines (repo + filter + other >100) | OWN(816+207) | OWN(802+137) | OWN(787+280) | OWN(734+204+116) | OWN(965+506+187+124) | OWN(991+326+168) | OWN(1109+437) | OWN(672+114) | OWN(246+157) | OWN(747+490+127+102) | OWN(dialect 99) | OWN(dialect 102) |
| A2 repository base | none | none | none | none | none | none | none | none | none | none; dialect injected | SHARED(SE factory base) | SHARED(SE factory base) |
| A3 `IVectorSearchRepository` | own repo | own repo | own repo | own repo | own repo | own repo | own repo | own repo | own repo | own repo | SHARED(SE repo) | SHARED(SE repo) |
| A4 `VectorCaps` declared | 6 std¹ | 6 std | 6 std | Knn, Filters, ScoreNorm, DynColl | 6 std | 6 std | 6 std | Knn, Bulk×2, **AtomicBatch**, ScoreNorm, DynColl, **ScopeIsolation**; no Filters | 6 std, Filters=Full | 6 std | SHARED | SHARED |
| A4 filter operators declared | 8 (Eq..Nin, no negation) | 9 | 6+ (own list) | 10 | Eq..Exists + range | 14 | 14 | none | Full | 15 | SHARED | SHARED |

¹ 6 std = Knn, Filters, BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections. No adapter declares
Hybrid, NativeContinuation, StreamingResults or MultiVectorPerEntity. Every factory also declares
`[KoanService]` string capabilities (`protocol=…`, `vector-search=true`, `filters=true`, `session-visibility=true`).

### D. Names and text

| Q | Chr | Mil | Qdr | Wea | Mon | Pgv | Red | Sql | InM | SE | ES | OS |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| D1 storage name | SHARED | MIX: sanitize, `k_`, 230, +16 hex | SHARED | MIX: capitalise, 48, +16 hex | MIX: `_vector`, max 120 B | MIX: `_vector` | MIX: `koan_vector_` + `_vector` | MIX: `koan_vec_`, 36, +16 hex | MIX: route key U+001F | MIX: `koan-`, lowercase, 190 +24 hex, +16 hex space, 240 cap | SHARED(SE) | SHARED(SE) |
| D2 secondary names | N/A | OWN fixed fields, contract field hash | ABSENT | ABSENT | OWN index, marker id | OWN advisory-lock name | OWN index, key prefix digest, marker, lock | ABSENT | ABSENT | OWN alias `-000001` | SHARED | SHARED |
| D3 identifier escaping | OWN Uri | OWN path-segment escape | OWN Uri | OWN Uri; GraphQL class unescaped | N/A (BSON) | OWN quote-doubling ×2 | OWN base64url | OWN quote, **no escaping** | N/A | OWN Uri | SHARED | SHARED |
| D4 values in query text | JSON body | **inlined literals** | JSON body | **concatenated GraphQL** | BSON | parameters | hashed tokens in FT text | parameters | N/A | JSON body | MIX | OWN JSON |
| D5 field path | OWN `__koan_index.`seg, nested throws | OWN `koan_metadata["seg"]` | OWN `__koan_index.a.b` | OWN base64url, U+001F | OWN `f_`+SHA-256 | OWN `text[]` param `#>` | OWN SHA-256 | N/A | OWN nested dict | OWN SHA-256, U+001F | SHARED | SHARED |
| D6 text surgery | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | OWN on DDL | ABSENT | OWN wildcard escape | ABSENT | ABSENT |

### E. Schema and lifecycle

| Q | Chr | Mil | Qdr | Wea | Mon | Pgv | Red | Sql | InM | SE | ES | OS |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| E1 provisioning | OWN(35) lazy | OWN(35) + await load | MIX(38) | OWN(100) | OWN(72) + wait READY + marker | OWN create DB, lock, extension, table, marker | OWN(90) FT.CREATE/ALTER, lock, marker | OWN(27) | OWN(6) | OWN(35) | MIX (index body) | MIX (index body) |
| E2 index | OWN HNSW, metric only | OWN HNSW M16 ef200 | ABSENT (store defaults) | OWN hnsw | OWN Atlas search index; errors by code/text ignored | ABSENT; seqscan forced | OWN FLAT | N/A vec0 | ABSENT | create PUT tolerates 400 | OWN dense_vector | OWN knn_vector hnsw lucene |
| E3 validate existing | OWN(24) | OWN(47) | OWN(25) | OWN(28) | OWN(45) | OWN(33) | OWN(70) | OWN(17) DDL substring | partial | OWN(53) | MIX | MIX |
| E4 health base / probe | SHARED base / heartbeat | SHARED / collections list | SHARED / `/readyz` | SHARED / `.well-known/ready` | SHARED / ping + `$listSearchIndexes` | SHARED / `pg_available_extensions` | SHARED / FT.INFO | SHARED / `SELECT 1` | ABSENT | SHARED / `_cluster/health` | SHARED(SE) | SHARED(SE) |
| E5 caches | name→id, drop on 404 | ready flag, never invalidated | ready set, never | ready set, never | ready set + client cache ≤128 | ready set, never | shapes, never; refresh on missing attr | ready set, never; pool groups | catalog ≤ MaxSpaces | ready set, never | SHARED | SHARED |
| E6 client / retry | factory client; retry all verbs | same | same | same | MongoClient per route; no retry | conn per op; no retry | shared Redis provider; no retry | conn per call; no retry | N/A | factory client; retry **read-only** | SHARED | SHARED |

### F. Cross-cutting

| Q | Chr | Mil | Qdr | Wea | Mon | Pgv | Red | Sql | InM | SE | ES | OS |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| F1 scope identity into | UUIDv5 id | SHA-256 id | UUIDv5 id | UUIDv5 id | hashed `_id` + `$match` | PK column (hash when values) | key segment + token | partition column | tuple key | SHA-256 id + term | SHARED | SHARED |
| F1 scope predicate applied by adapter | Clear, Fetch | Clear | Clear | Clear | Get, Delete, Clear, **Search** | Get, Delete, Clear | filter | — | Get, Delete, Clear | Clear | SHARED | SHARED |
| F2 managed / reserved metadata | flat projection | ABSENT | `__koan_norm` | `koanTerms` projection | rejects `__koan` keys | type tags | rejects `__koan` keys | ABSENT | Clone | `__koan_index`, byte cap | SHARED | SHARED |
| F3 serialization | MIX | MIX | MIX | MIX (base64-wrapped) | MIX (BsonArray) | MIX | MIX (float32 LE) | MIX (float32 blob) | N/A | MIX | MIX | MIX |
| F4 failure mapping | status codes | codes **+ message text** | status | status | codes **+ message text** | SQLSTATE | **message text** | type wrap | own throws | status | MIX | MIX |
| F5 options / `auto` | own precedence; auto = discovery | same | same; auto on legacy only | same + zen-garden; auto on legacy only | paired Mongo; auto w/o discovery throws | paired Postgres; auto = unconfigured | paired Redis; db 0 only | paired Sqlite | bounds only | own precedence; auto = discovery | SHARED(SE) | SHARED(SE) |
| F6 facts / logs | de-identified | de-identified | de-identified; route error echoes raw endpoint | de-identified | de-identified | de-identified | reads `ConnectionStrings:Redis`, not route | de-identified | settings only | route error echoes raw endpoint | OWN report | OWN report |
| F7 env reads | `CHROMA_*` | `MILVUS_*` | `QDRANT_*` | `WEAVIATE_*` | ABSENT | `PGVECTOR_*` | ABSENT | ABSENT | ABSENT | ABSENT | `ELASTIC*_URLS` | `OPEN*SEARCH_URLS` |

### V. Vector

| Q | Chr | Mil | Qdr | Wea | Mon | Pgv | Red | Sql | InM | SE | ES | OS |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| V1 batch (cap 1024 everywhere, no chunking) | one upsert | one upsert | one PUT | **one request per point** | one ordered BulkWrite | one multi-row stmt | pipeline, script per point | loop in **one transaction** | locked loop | one `_bulk`, + byte cap | SHARED | SHARED |
| V1 batch save pre-reads for Inserted/Updated | yes | yes | yes | yes | yes | no (CTE) | — | yes (per point) | yes | — | SHARED | SHARED |
| V2 candidate strategy | Top+1, double on tie | same | same | same | same, exact | ORDER BY LIMIT, exact | K = MaxSearchCandidates, Take(Top) | Top+1, double on tie | brute force | Top+1, double on tie | SHARED + `num_candidates` 4× | SHARED |
| V2 accuracy reported | Approx | Approx | Approx | — | Exact | Exact | (FLAT) | Exact | Exact | Approx | SHARED | SHARED |
| V2 cosine → similarity | 1−d/2 | (s+1)/2 | (s+1)/2 | 1−d/2 | clamp(s) | 1−d/2 | 1−d/2 | 1−d/2 | (cos+1)/2 | native s | SHARED | SHARED |
| V2 euclidean → similarity | 1/(1+d) | 1/(1+√d) | 1/(1+d) | 1/(1+√d) | 1/(1+√(1/s−1)) | 1/(1+d) | 1/(1+√d) | 1/(1+d) | 1/(1+‖a−b‖) | 1/(1+√(1/s−1)) | SHARED | SHARED |
| V2 dot → similarity | σ(1−d) | σ(s) | σ(s) | σ(−d) | clamp(s) | σ(−d) | σ(1−d) | **rejected** | σ(dot) | σ piecewise on s | SHARED | SHARED |
| V3 Eq null | **throws** | is-null branch | `is_null` | presence test | absent | missing or JSON null | missing or null | no filters | oracle | `must_not exists` | SHARED | SHARED |
| V3 unsupported op | throws | throws | throws | throws | throws | throws | throws | throws (any filter) | — | throws | SHARED | SHARED |
| V4 same normalisation write/filter | OWN yes | **UNSURE** | OWN yes | OWN yes, G29 | OWN yes, G29 | OWN yes | OWN yes, G29 | N/A | OWN yes | OWN yes, double hex | SHARED | SHARED |
| V5 dims, finite, cosine zero-norm | yes | yes | yes | yes | yes | yes | yes | dims, finite | dims, finite | yes | SHARED | SHARED |
| V6 hybrid / lexical | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT |
| V7 delete by filter | Clear only | Clear (≤10,000) | Clear; empty scope = all | Clear (bounded) | Clear loads all docs | Clear | Clear loop | Clear; empty scope = table | Clear | `_delete_by_query` | SHARED | SHARED |
| V8 timeout / retried verbs | opt / all | 30 s / all POST | opt / all | opt / all | 30 s connect / driver | 30 s cmd / none | none / none | none / none | N/A | opt / read-only | SHARED | SHARED |
| V9 write visibility | **UNSURE** | load state + Strong | `wait=true` | consistency ALL + poll nodes after **every** write | poll search until visible | commit | none | commit | immediate | `refresh=true` | SHARED | SHARED |
| V10 sibling reuse | — | — | — | — | config keys only; ~110 lines of `MongoClientManager` copied | config keys via resolver; discovery, quoting, defaults duplicated | connection provider reused; route, db lookup, key encoding, digest, naming duplicated | config keys only; `IsMemory`, `Parse`, memory keeper, probe, quoting duplicated | — | — | — | — |

Every factory accepts only `VectorVisibility.Session` and throws on `Eventual`.

## Same question, different meaning

Rows where adapters differ in behaviour, not spelling.

1. **Similarity formulas (V2).** Euclidean applies `√` in Mil, Wea, Red (`Milvus/Runtime/MilvusRepository.cs:713`,
   `Weaviate/Runtime/WeaviateRepository.cs:607`, `RedisVector/Runtime/RedisVectorRepository.cs:966`) and not in Chr,
   Qdr, Pgv, Sql (`Chroma/Runtime/ChromaRepository.cs:778`, `Qdrant/Runtime/QdrantRepository.cs:657`). Dot product is
   `σ(s)` in Mil/Qdr, `σ(1−d)` in Chr/Red, `σ(−d)` in Wea/Pgv, a clamp in Mon
   (`MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:616`), rejected in Sql
   (`SqliteVec/SqliteVecAdapterFactory.cs:40`). Whether each native distance is already squared or negated is
   store-specific and was not verified; the inventory records only that eleven formulas exist for three metrics.
2. **Eq null (V3/C3).** Chroma throws (`Chroma/Runtime/ChromaFilter.cs:99`); Mon, Pgv, Red, SE treat null as
   missing-or-null (`src/Koan.Data.Vector.SearchEngine/SearchEngineFilter.cs:271`,
   `PgVector/Runtime/PgVectorFilter.cs:159`); Weaviate tests presence (`Weaviate/Runtime/WeaviateFilter.cs:70`).
3. **Eq with a set value.** Qdrant silently keeps the first value (`Qdrant/Runtime/QdrantFilter.cs:229`); others
   throw or translate as In.
4. **Retry scope (E6/V8).** SE retries only read-only calls (`src/Koan.Data.Vector.SearchEngine/SearchEngineClient.cs:110`);
   Chr, Mil, Qdr, Wea retry every verb, writes included (`Qdrant/Runtime/QdrantClient.cs:68`,
   `Weaviate/Runtime/WeaviateClient.cs:60`); driver adapters do not retry. Over the same SE client, OS retries 6
   times at 100 ms × attempt and ES 3 times at 50 ms (`OpenSearch/Infrastructure/Constants.cs:28`,
   `ElasticSearch/ElasticSearchDialect.cs:15`); SE's own defaults (3, 50 ms) are never read.
5. **Write visibility (V9).** Wea polls `v1/nodes` after every write (`Weaviate/Runtime/WeaviateRepository.cs:64, 215`);
   Mon polls a search per written point (`MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:81, 624`); Qdr uses
   `wait=true`, SE `refresh=true`, Mil a load-state wait plus Strong consistency; Red does nothing
   (`RedisVector/RedisVectorVectorAdapterFactory.cs:45`); Chr is unknown. All declare the same `Session` visibility.
6. **Candidate window (V2).** Redis asks for `MaxSearchCandidates` every time and takes Top in memory
   (`RedisVector/Runtime/RedisVectorRepository.cs:236`); seven others start at Top+1 and double on a boundary tie.
7. **Batch atomicity (V1).** Sql writes the batch in one transaction and declares `AtomicBatch`
   (`SqliteVec/Runtime/SqliteVecRepository.cs:91`); Weaviate sends one request per point
   (`Weaviate/Runtime/WeaviateRepository.cs:89`); the rest send one native call and report `NotGuaranteed`.
8. **Clear with an empty scope.** Qdrant posts an empty `must` that matches every point
   (`Qdrant/Runtime/QdrantRepository.cs:221`); Sql deletes the whole table (`SqliteVec/Runtime/SqliteVecRepository.cs:251`);
   Redis `Flush` clears only the unscoped token (`RedisVector/Runtime/RedisVectorRepository.cs:312`).
9. **Query values (D4).** Milvus inlines filter literals (`Milvus/Runtime/MilvusFilter.cs:101`) and Weaviate
   concatenates GraphQL (`Weaviate/Runtime/WeaviateRepository.cs:450`), against parameters or JSON bodies elsewhere.
10. **Identifier quoting (D3).** Sql quotes without escaping (`SqliteVec/Runtime/SqliteVecRepository.cs:597`);
    Pgv doubles quotes (`PgVector/Runtime/PgVectorRepository.cs:981`); its sibling Sqlite adapter doubles them too.
11. **Meaning of `auto` (F5).** Discovery in Chr, Mil, SE; only on the legacy connection string in Qdr and Wea
    (`Weaviate/WeaviateOptionsConfigurator.cs:29`); "unconfigured" in Pgv (`PgVector/PgVectorOptionsConfigurator.cs:74`);
    a throw without discovery in Mon (`MongoAtlasVector/Runtime/MongoAtlasVectorClientManager.cs:152`).
12. **Failure mapping by message text (F4).** Mil (`Milvus/Runtime/MilvusClient.cs:90`), Mon
    (`MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:359`), Red (`RedisVector/Runtime/RedisVectorRepository.cs:562, 617, 801`);
    the others map on status or code only.
13. **Index creation failure (E2).** SE tolerates HTTP 400 on create and fails only at the following inspection
    (`src/Koan.Data.Vector.SearchEngine/SearchEngineVectorRepository.cs:312`); Mon ignores codes 68/85/86 and
    "already exists"; Red ignores "Index already exists"; Chr, Wea, Mil throw.
14. **Readiness of a missing store (E4).** Pgv discovery treats SQLSTATE 3D000 as healthy, its health probe does not
    (`PgVector/Discovery/PgVectorDiscoveryAdapter.cs:71`, `PgVector/PgVectorHealthContributor.cs:19`); Red counts a
    missing index as healthy (`RedisVector/RedisVectorHealthContributor.cs:26`).
15. **Relative SQLite path (V10).** SqliteVec anchors to the process working directory, its sibling to
    `ContentRootPath` (`SqliteVec/Runtime/SqliteVecRepository.cs:338` vs `Sqlite/Runtime/SqliteConnections.cs:50`).
16. **Naming capability (D1).** Mon caps identifiers at 120 bytes, its sibling at 190; SqliteVec and RedisVector
    hard-code naming that their siblings read from options.

## Offered and not used

| Shared thing | Used by | Implemented again by |
|---|---|---|
| SearchEngine sub-layer (client, retry, filter compiler, shape ensure, tie loop, similarity, batch outcomes) | ES, OS | Chr, Mil, Qdr, Wea each own an HTTP client, retry loop, filter compiler, shape ensure and tie loop of the same shape |
| `AdapterConnectionResolver` | Mil, Chr, Qdr, Wea, Pgv, Red, Sql, SE | Mon re-implements layered resolution (`MongoAtlasVector/Runtime/MongoAtlasVectorRoute.cs:15`); Red hand-reads the database setting |
| Sibling data adapter's client/connection manager | Red (`IRedisConnectionProvider`) | Mon copies `MongoClientManager` (~110 lines); Sql copies `IsMemory`, `Parse`, memory keeper |
| `DictionaryFilterEvaluator` (documented filter oracle) | InM | — ; `VectorFilterConvergenceSpecsBase` runs only on InM and Sql, and Sql has no filters, so no native filter translator is checked against the oracle |
| `VectorAdapterHealthContributorBase` | all but InM | — |
| `VectorAdapterNaming.GetOrCompute` | all | then 7 adapters rewrite the result (D1) |
| `IOverlayNamingAware` | none | Weaviate encodes keys as base64url instead (`Weaviate/Runtime/WeaviateFilter.cs:133`) |
| `VectorCaps.Hybrid`, `NativeContinuation`, `StreamingResults`, `MultiVectorPerEntity` | none | — |
| `ScopedVectorRepository` search-predicate AND (`ScopedVectorRepository.cs:238`) | all | Mon also merges the scope predicate itself (`MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:229`) |
| `IHttpClientFactory` | runtime clients | every HTTP adapter's discovery probe uses `new HttpClient` (Chr, Mil, Qdr, Wea, ES, OS discovery `:23`) |

## Irreducible per adapter

Merged G1: what a thin adapter for that store would still contain.

- **Chroma**: `api/v2/tenants/{t}/databases/{d}` paths; collection body `configuration.hnsw.space`, `get_or_create`;
  `$eq…$nin`, `$and/$or`; always-true `__koan_id $ne ""` because Chroma refuses an empty `where`; `query_embeddings`,
  `n_results`, `include`; space names `cosine/l2/ip`; distance semantics; bearer header.
- **Milvus**: REST v2 paths; collection schema (VarChar PK, FloatVector, JSON metadata, contract Bool field);
  HNSW params and `COSINE/L2/IP`; provider codes 1804, 100/1001/1100; `json_contains*`, `is null`; 230-char name
  limit; load-state wait; `consistencyLevel`.
- **Qdrant**: filter JSON (`must`, `should`, `must_not`, `is_null`, `is_empty`, `values_count`, `range`, `match`,
  `has_id`); points paths; named vector with `using`; `Cosine/Euclid/Dot`; UUIDv5 or numeric point ids;
  `status: completed`; 409 on create; `/readyz`, `api-key`.
- **Weaviate**: GraphQL `nearVector`/`where`/`_additional`; REST `v1/schema|objects|nodes|graphql`;
  `consistency_level=ALL`; class body (`vectorizer none`, `hnsw`, `indexNullState`); `ContainsAny/All/None` on
  `koanTerms`; `vectorQueueLength`/`READY`; UUIDv5 ids; `cosine/l2-squared/dot`.
- **MongoAtlasVector**: `$search.vectorSearch` with `exact`, `$meta searchScore`; search-index create/list;
  index definition (`lucene.keyword`, `numDimensions`, `similarity`); `compound/should/mustNot`, `range`, `exists`;
  error codes 26/48/68/85/86; `BulkWriteAsync` models; `MongoClientSettings` timeouts.
- **PgVector**: `<=> <-> <#>`; `vector(N)`; `SET LOCAL enable_*scan`; `ON CONFLICT (scope,id)` with CTE; catalog
  inspection; `COMMENT ON TABLE` marker; advisory lock; `CREATE EXTENSION vector`, 42501; `CREATE DATABASE`;
  jsonb operators; `COLLATE "C"`; `DELETE … USING VALUES`.
- **RedisVector**: `FT.CREATE` (HASH, TAG, VECTOR FLAT FLOAT32), `FT.ALTER`, `FT.SEARCH` KNN with `PARAMS BLOB`,
  `DIALECT 2`; RESP2/RESP3 parsing; `FT.INFO`; Lua replace script; tag and range syntax; `LockTake`; db 0 only.
- **SqliteVec**: `CREATE VIRTUAL TABLE … USING vec0` with `PARTITION KEY`, `+metadata`; `MATCH … AND k =`;
  extension loading and pinned native payload; `vec_version()`; float32 blob; cosine/L2 only.
- **InMemory**: route key; lock-guarded dictionary; `TensorPrimitives` metrics; bounds.
- **SearchEngine (shared Lucene dialect)**: `_doc`, `_bulk` NDJSON, `_delete_by_query`, `_search`; `refresh=true`,
  `require_alias`; mapping keys; bool DSL and `term/terms/range/wildcard/nested`; `_meta` contract; alias
  `is_write_index`; ApiKey/Basic auth.
- **ElasticSearch** (over SE): `dense_vector`, `dims`, `similarity`; `cosine/l2_norm/max_inner_product`; kNN body
  `field, query_vector, k, num_candidates`; shard/replica settings; `exclude_source_vectors`; env and Aspire keys;
  container defaults.
- **OpenSearch** (over SE): `knn` index setting; `knn_vector`, `hnsw`, `lucene`, `space_type`;
  `cosinesimil/l2/innerproduct`; `knn` query wrapper; env and Aspire keys; container defaults.

What ES and OS still contain besides that spelling: a 13–18-line mapping validator, a 7-line metric switch, a 4-line
"write a filter when a filter or scope identity is present" condition, discovery (~50 lines each, with
`new HttpClient`), a ~21-line provenance report, module registration, and a constants file. The repository,
filter, client, schema ensure, retry, naming, score formula and health base are all in SE.

## Candidates

Observations for the consultant, not decisions. Tags as ARCH-0151 defines them.

1. `mandate` — **one similarity formula per metric**, the adapter supplying only "native score → canonical
   distance". Affects all 11. Today: eleven variants (row 1 above).
2. `mandate` — **filter meaning** (Eq null, Ne over missing, Eq with a set, case) fixed at the vector layer and
   checked against `DictionaryFilterEvaluator` on every adapter, not only InMemory. Affects Chr, Mil, Qdr, Wea, Mon,
   Pgv, Red, SE.
3. `tool` — **vector filter compiler skeleton** (boolean walk, negation push-down, operator dispatch, rejection),
   the adapter supplying leaf spelling. Own compilers today: Chr ~190, Mil ~140, Qdr ~195, Wea ~180, Mon ~250,
   Pgv ~150, Red ~140, SE ~323 lines.
4. `tool` — **canonical metadata value encoding and projection** (write and filter use one function; numbers,
   dates, GUIDs, hashing of paths). Six adapters plus SE each own 25–73 lines.
5. `tool` — **search orchestration**: request validation, Top/MinimumSimilarity bounds, Top+1 candidate window
   with tie doubling, stable-id tie-break, threshold, result assembly. Seven own copies of 17–34 lines plus SE.
6. `init step` — **space provisioning**: memoised gate, inspect, create, re-inspect, validate, marker; the adapter
   supplies "describe", "create", "compare". Nine copies of 60–110 lines; eight never invalidate the ready memo.
7. `capability` — **write visibility**: an interface whose presence means "a search after this write sees it"
   (Qdr `wait`, SE `refresh`, Mil load, Wea and Mon polling), so `Session` is no longer a factory-side boolean every
   adapter checks. Affects all.
8. `tool` — **HTTP JSON client with bounded response, transient retry and a declared retry scope**. SE has one;
   Chr, Mil, Qdr, Wea each own 20–45 lines with a different retry scope.
9. `tool` — **endpoint precedence and discovery fallback** (explicit, legacy, ConnectionStrings, discovery, meaning
   of `auto`). Chr, Mil, Qdr, Wea, SE own 45–53 lines each, with three meanings of `auto`.
10. `mandate` — **batch save outcome**: who pre-reads for Inserted/Updated, what atomicity is reported, chunking by
    `MaxBatchPoints` instead of throwing. Affects all.
11. `capability` — `AtomicBatch` and per-store batch limits as interface members (Sql atomic; Wea per-point;
    SE byte cap).
12. `mandate` — **embedding validation** (dimension, finite, cosine zero-norm). Ten copies of 10–16 lines; Sql and
    InM omit the zero-norm check.
13. `contribution point` — **physical name shaping** (prefix, case, allowed characters, max length, digest) as data
    the adapter declares, applied by `VectorAdapterNaming`. Seven adapters rewrite the shared name today.
14. `tool` — **sibling data-adapter connection reuse** for paired stores: Mon, Pgv, Red, Sql each re-resolve
    and duplicate parts of the sibling's connection, quoting or memory handling (V10).
15. `capability` — a search-engine-style **dialect interface for HTTP vector stores**: Chr, Mil, Qdr, Wea have the
    same repository shape SE already factors (A1 sizes 734–816 lines each).
16. `mandate` — **failure mapping**: no matching on message text (Mil, Mon, Red).
17. `mandate` — Clear with an empty scope means "this space", stated once (row 8 above).

## Spec adoption

Shared kit `tests/Suites/Data/VectorAdapterSurface/Koan.Data.VectorAdapterSurface.TestKit`. Per-adapter projects
`Koan.Data.VectorAdapterSurface.<Adapter>.Tests`; one search for derived bases.

| Base | Adapters deriving |
|---|---|
| `VectorAodbConformanceSpecsBase` | all 11 |
| `VectorAdapterSurfaceSpecsBase` | InM, Sql |
| `VectorPartitionSpecsBase` | InM, Sql |
| `VectorFilterConvergenceSpecsBase` | InM, Sql |
| `VectorSemanticSpecsBase` | Sql |
| `IVectorAdapterTestFactory` implemented | InM, Sql only; the other nine test factories are plain `IAsyncLifetime` |

The suite's own `README.md` still lists Weaviate 25/25, ES and OS 29 pass, Milvus wired — those surface specs are
not derived in those projects today. SE has no test project of its own; it is exercised only through ES and OS
Aodb conformance. Other vector tests exist outside the kit (`tests/Suites/Data/Core/Koan.Tests.Data.Core/Specs/Vector`)
and were not mapped to adapters.

## Confidence

- **Spot checks**: 3 rows per report, from different sections, 36 rows over 12 reports. 34 held.
  - Wrong: ES E6 (claimed retry on 503/504; source retries 429/502/503/504,
    `src/Koan.Data.Vector.SearchEngine/SearchEngineClient.cs:132`). OS E2 (claimed index-create PUT failure throws;
    shared code passes `allowBadRequest`, `SearchEngineVectorRepository.cs:312`).
  - Held: Mil D1, V2, E6; InM A4, V2, E5; SE D1, E6, V9; Chr V2, E5, V8; Qdr V3, V9, F2; Wea D1, V9, B3/F1;
    Red V2, E2, F4; Sql B1, V2, D3; Mon V2, V9, F4; Pgv B1, E2, D3; ES V2, F7; OS A4, V8.
- **Redone on Sonnet**: ElasticSearch, OpenSearch. Both redos confirm the matrix cells above (retry on
  429/502/503/504 for read-only calls; create PUT tolerates 400 and the confirming GET throws) and add the
  per-dialect retry counts in row 4.
- **Remaining `UNSURE`**:
  - Mil V4: whether filter literal formatting of dates, GUIDs and TimeSpans matches `VectorMetadata.ToJson` on
    write (`Milvus/Runtime/MilvusFilter.cs:101`).
  - Chr V9: whether Chroma reflects a write before the next query; nothing in the adapter waits.
  - Chr C3: Chroma `$ne` over absent keys.
  - Mon V8: retried verbs are driver defaults, not set in the adapter.
  - Pgv V10 (×2): sibling naming and serialization not compared.
  - Sql F3: options of `VectorMetadata` serialization (shared; not read per rule).
  - SE E2: index kinds live in the dialects (answered by the ES and OS reports).
  - OS E5b: whether `VectorAdapterNaming.GetOrCompute` memoizes (shared; not opened).
  - InM C3/V3: resolved here — the adapter calls `DictionaryFilterEvaluator`, the documented oracle
    (`src/Koan.Data.Abstractions/Filtering/DictionaryFilterEvaluator.cs:25`).
- Workers also answered B and C for Chr, Wea, Mon, Pgv, Sql, InM; those rows are in the raw files and not merged.
- Line counts in `OWN(n)` are the workers' approximations.
