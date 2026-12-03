---
type: GUIDE
domain: data
title: "Layer spec: vector"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: proposal for the vector layer of ARCH-0151 beneath the accepted data and core specs, written from the
    vector inventory of 2026-12-02; nothing is implemented; statements about today's code cite the inventory
---

# Layer spec: vector

Method: [README](README.md). Parents: [data](data.md) (**D**) and [core](core.md) (**C**); "from data" and "from
core" mean a rule stated there and not restated here. Evidence: [vector inventory](../inventory/vector.md) (**V**;
"V row n" is its "Same question, different meaning" list, "V cand n" its candidates) and `raw/vector-*.md`.

## 1. Scope and chain

```
core                 profile, probe, failure kinds, AdapterHttp, credentials, memo, nodes, routes     C
  data               catalog, operation context, issued names, scope, FilterWalker, init tiers        D
    vector           search orchestration, similarity, storage ids, batch, provisioning, visibility   this page
      search engine  Lucene DSL shared by Elasticsearch and OpenSearch (exists)                        §5.2
```

Eleven adapters. Three groups, by what they take from outside this layer:

| Group | Adapters | Takes from |
|---|---|---|
| HTTP stores | Chroma, Milvus, Qdrant, Weaviate | core `AdapterHttp` directly; no sub-layer (§5.1) |
| Search engine | ElasticSearch, OpenSearch | the search-engine sub-layer over `AdapterHttp` (§5.2) |
| Paired stores | PgVector, SqliteVec, MongoAtlasVector, RedisVector | the sibling driver's published connection and quoting tool (§5.3) |
| Reference | InMemory | nothing |

Per D §14 (vector 5, 6): vector keeps its own store contract; it shares the catalog, operation context, issued
names, scope application and init tiers.

**Inventory candidates (V cand 1–17).** Accepted here: 1 similarity, 4 canonical values, 5 search orchestration,
6 provisioning, 7 visibility, 12 embedding validation, 14 sibling reuse. Up to data: 2 filter meaning (D §4),
3 filter walker (D §6), 10 batch outcome and chunking (D §6, vector supplies limits), 11 atomic batch (D §5),
13 name shaping (D §6 `StoreProfile`), 16 failure by code (D §4, C §3), 17 clear with empty scope (D §4). Up to
core: 8 HTTP client and retry scope (C §5.5), 9 endpoint precedence and `auto` (C §5.4). Rejected: 15 a dialect
interface for the four HTTP stores (§5.1 says why).

## 2. What an adapter is, after

From core: `IAdapter`, `IAdapterProbe`, `AdapterProfile`, `FailureMap` (C §2). From data: `StoreProfile` (D §4).
Vector adds one contract, one shape interface and one profile:

```csharp
public interface IVectorStore<TKey> where TKey : notnull           // (new) replaces IVectorSearchRepository as the adapter contract
{
    double ToCanonical(VectorMetric metric, double nativeScore);    // §3.2
    Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct); // null = store cannot tell
    Task<IReadOnlyList<StoredVector?>> Read(IReadOnlyList<StorageId> ids, VectorSpace space, bool withEmbedding, CancellationToken ct);
    Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct);
    Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct);
    Task<long?> Clear(VectorSpace space, CancellationToken ct);      // this space and scope identity (D §4)
}

public interface IVectorSpaceShape                                 // (new) the provision step's three questions
{
    Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct);   // null = absent
    Task Create(VectorSpace space, CancellationToken ct);
    IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found);
}
```

`VectorSpace` (new) is the variant's finished value: issued `ContainerName`, `VectorSpacePlan` (exists:
dimensions, metric, visibility, model), the scope identity. `NearestRequest` carries the embedding and the
candidate count the layer chose. `NativeHit` is `(StorageId, double nativeScore, DataObject? metadata)`. The
adapter never sees `Top`, `MinimumSimilarity`, a `VectorScope` to interpret, or a key it must hash.

**Declared data, one fact in one place:**

| Profile | Owner | Vector facts in it |
|---|---|---|
| `AdapterProfile` | core | name grammar (longest name, allowed characters, case; C §5.7); timeouts per operation; route inputs and discovery candidates (env names, Aspire keys, default port); expected credential and secret headers (C §5.6); readiness path |
| `StoreProfile` | data | largest key; physical limits: `MaxRequestBytes`, `MaxMetadataBytes`; reserved metadata prefix (the body-layout entry) |
| `VectorProfile` (new; replaces the draft's `VectorStoreLimits`) | vector | `Metrics` (set); `MaxDimensions`; `MaxBatchPoints`; `MaxSearchCandidates`; `IdForm` (`Uuid`, `Hex(n)`, `Any`); `IndexedValueForm`; `BatchAtomic` (bool) |

Each value is owed a spec (§9). Nothing is stated twice.

**Lines today and kept** (estimates; V A1 and G1):

| Adapter | Today | Kept | What stays |
|---|---|---|---|
| Chroma | 1,581 | ≈350 | paths and bodies, leaf spelling, hnsw shape, `ToCanonical`, profile |
| Milvus | 1,501 | ≈380 | REST v2 bodies, collection schema, JSON-path leaves, codes, load barrier |
| Qdrant | 1,566 | ≈330 | points/collections bodies, filter JSON leaves, named vector, numeric/UUID ids |
| Weaviate | 1,525 | ≈420 | GraphQL text, class body, `koanTerms` leaves, nodes barrier |
| MongoAtlasVector | 2,036 | ≈450 | `$search.vectorSearch`, search-index definition, compound/range leaves, codes, poll barrier |
| PgVector | 1,960 | ≈380 | distance operators, `vector(N)`, `ON CONFLICT` with CTE, catalog shape, extension, jsonb leaves |
| RedisVector | 1,867 | ≈480 | `FT.*` commands, RESP2/RESP3 parsing, Lua script, tag/range leaves, schema lock |
| SqliteVec | 1,060 | ≈260 | `vec0` DDL and `MATCH`, extension load and pinned payload (≈100) |
| InMemory | 591 | ≈150 | dictionary store and metric primitives |
| ElasticSearch | 325 | ≈120 | `dense_vector` mapping, kNN body, metric tokens, profile |
| OpenSearch | 335 | ≈120 | `knn_vector` mapping, `knn` query, metric tokens, profile |
| (search engine) | 1,876 | ≈800 | Lucene DSL leaves, `_bulk`/`_search`/`_delete_by_query`, mapping and `_meta` helpers |

## 3. Mandates

### 3.1 Required members

`IVectorStore<TKey>` and `IVectorSpaceShape` (§2); `VectorProfile`. From core and data: probe, failure map,
profiles.

### 3.2 Similarity: one formula per metric

The adapter returns the metric's **canonical measure**; the layer returns similarity. InMemory's formulas are the
reference (`raw/vector-inmemory.md` V2).

| Metric | Adapter returns | Layer returns |
|---|---|---|
| Cosine | cosine similarity `c` ∈ [−1, 1] | `(c + 1) / 2` |
| Euclidean | true L2 distance `d ≥ 0`, not squared | `1 / (1 + d)` |
| DotProduct | inner product `p` | `σ(p) = 1 / (1 + e^−p)` |

The layer clamps to [0, 1], maps a non-finite value by sign, applies `MinimumSimilarity`. Today 11 formulas
exist for 3 metrics (V row 1). `ToCanonical` per store, where the code fixes it:

| Store | Cosine | Euclidean | Dot |
|---|---|---|---|
| InMemory | identity | identity | identity |
| PgVector | `1 − d` (`<=>`) | identity (`<->`) | `−d` (`<#>`) |
| Weaviate | `1 − d` | `√d` (`l2-squared`) | `−d` |
| search engine | `2s − 1` | `√(1/s − 1)` | `s ≥ 1 ? s − 1 : 1 − 1/s` |
| Mongo, Milvus, Chroma, Qdrant, Redis, SqliteVec | Open question 1 | Open question 1 | Open question 1 (SqliteVec: no dot) |

Changes: every adapter but InMemory. Proved by `SimilarityConvergence` (new): one corpus per metric, compared to
InMemory within a tolerance.

### 3.3 Filter

From data: the meaning (D §4), `FilterWalker` and `IFilterSpelling<TNode>` (D §6), and the receipt reporting
its `Approximate` and `CandidatesConsidered` (D §4). An adapter that filters implements `IFilterSpelling<TNode>` for its
native form (Qdrant JSON, Milvus expression, Weaviate GraphQL, Mongo BSON, Redis query text, PgVector SQL with
parameters, search-engine DSL, Chroma `where`).

**What vector adds to the data interface**, and only this: the walked `TNode` must reach the search and the
clear. A store that spells filters therefore implements

```csharp
public interface IFilteredNearest<TNode> : IFilterSpelling<TNode>  // (new)
{
    Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, TNode filter, VectorSpace space, CancellationToken ct);
    Task<long?> Clear(VectorSpace space, TNode scope, CancellationToken ct);
}
```

No vector-specific leaf spelling. A value in a leaf is the indexed form from the canonical-value tool (§5), the
same function used on write.

**Widening (vector's rule for the D §14 ruling):** the layer pushes what `FilterSupport` allows, evaluates the
residual with `DictionaryFilterEvaluator` on returned metadata, and doubles the candidate count until `Top`
survive or `MaxSearchCandidates` is reached. The scope part is never residual: compose fails when a scope
predicate beyond the identity is active and the adapter lacks `IFilteredNearest` or cannot push it (today's
fail-closed in `ScopedVectorRepository`, moved to compose).

Changes: Chroma, Qdrant, Weaviate (V row 2–3); SqliteVec and InMemory filter through the layer;
`VectorFilterCoordinator`'s residual-is-error goes. Proved by `FilterConvergence` (D §9) with the vector corpus, on
every adapter, with `IFilteredNearest` hidden and present.

### 3.4 Other behaviours

| Mandate | Decision | Changes | Proved by |
|---|---|---|---|
| Storage id | The layer issues `StorageId` from (space, scope identity, key) in `VectorProfile.IdForm`: UUIDv5 with one namespace, a SHA-256 prefix, or the composite as is | Chroma, Qdrant, Weaviate (own UUIDv5); Milvus, SE, Mongo (own SHA-256); Pgv, Red, Sql, InM (composite) | `ScopedIdentity` (new) |
| Isolation | From data (D §5): a store satisfies it when the scope value is part of the issued key. Every vector store does, through `StorageId` | none | `ConformanceTenancy`, `ScopedDeleteRace` |
| Embedding validation | Dimension equals the plan, values finite, cosine rejects a zero vector; on write and query, by the layer | all (ten copies; Sql and InM lack zero-norm) | `EmbeddingValidation` (new) |
| Result order | Similarity descending, then `StorageId` ordinal | none (moves to the layer) | `VectorAodbConformance` |
| Read your writes | From data (D §4). Vector's statement per store: native on the acknowledged write for Qdrant (`wait=true`), search engine (`refresh=true`), PgVector, SqliteVec, InMemory; `IVisibilityBarrier` for Milvus, Weaviate, MongoAtlasVector; Chroma and Redis per Open question 2. `Eventual` in the plan skips the barrier; every adapter accepts it | all factories (today `Session` only, V V9) | `ReadYourWrites` (D §4) |
| Batch outcome | `Write` returns outcomes when the store knows them (PgVector's CTE); `null` makes the layer pre-read the ids | 9 adapters drop their pre-read (V V1) | conformance base |
| Metadata | One per-point cap from `StoreProfile`; user keys in the reserved prefix refused by the layer; managed values stamped by data's contributor | SE, Wea, Qdr, Pgv, Sql, InM caps; Mongo, Redis rejection | `ManagedFieldNoLeak` |

## 4. Capabilities

From data: dispatch by interface, no empty interface, a property is profile data (D §5, C §4).

| Interface | Kind | Limit members | When absent | Has it |
|---|---|---|---|---|
| `IFilteredNearest<TNode>` (new, §3.3) | mechanism | `FilterSupport` (exists, from `IFilterSpelling`) | widening with `DictionaryFilterEvaluator` | all but SqliteVec, InMemory |
| `IVisibilityBarrier` (new, vector layer; no record store needs it, D §15): `MakeVisible(VectorSpace, IReadOnlyList<StorageId> written, bool present, CancellationToken)` | guarantee | `MaxWait` | the write is acknowledged as visible; `ReadYourWrites` proves it | Milvus (load state), Weaviate (`v1/nodes`), Mongo (delegates to the layer's poll tool, §5) |
| `IHybridVectorSearch` (new): `Hybrid(NearestRequest, string text, double weight, VectorSpace, CancellationToken)` | native operation (C §4) | `MaxTextLength` | corrective error | none |
| atomic batch | guarantee, profile data `VectorProfile.BatchAtomic` | — | sequential, warn; fail when required (D §5) | SqliteVec |
| batch limits | profile data | `MaxBatchPoints`, `MaxRequestBytes` | the layer chunks; it never throws over a limit | all |
| metrics | profile data | `Metrics` | the space is unavailable on that source with a corrective error (a declared guarantee) | SqliteVec lacks DotProduct |

## 5. Tools

| Tool | Replaces (V) | The adapter still supplies |
|---|---|---|
| **Search orchestration**: validate (`0 < Top < MaxSearchCandidates`, no continuation), window `Top + 1`, double on a boundary tie or a short residual, order, threshold, take, `VectorSearchExecution` | 8 tie loops of 17–34 lines; Redis fixed-K window (V row 6) | `Nearest` with the count given |
| **Similarity** (§3.2) | 11 formulas | `ToCanonical` |
| **Canonical values**: metadata value → indexed form (type tag, invariant decimal, date `O`, GUID `D`), on write and in leaves; path hashing issued as `FieldName` | Chr, Qdr, Wea, Mon, Red, Pgv, SE (25–73 lines each) | `IndexedValueForm` |
| **Batch** (over D §6 batching): chunk by `MaxBatchPoints` and estimated bytes; outcomes; pre-read when `Write` returns null | every adapter throws over 1,024 (V V1) | `Write` of one chunk |
| **Provisioning**: single-flight gate on the variant (C §5.1 memo), `Describe` → `Create` behind the provision gate (C §7) → `Describe` → `Compare` → verdict on the variant | 9 ensure copies of 60–110 lines; 8 ready sets never invalidated (V E1, E3, E5) | `IVectorSpaceShape` |
| **Storage id** and **embedding validation** (§3.4) | UUIDv5 ×3, SHA-256 ×3; 10 validation copies | `IdForm` |
| **Visibility poll**: `Nearest` with an id filter until the ids appear or vanish, bounded by `MaxWait` | Mongo `AwaitVisible` (≈44 lines) | a barrier that calls it |

### 5.1 HTTP stores: no sub-layer

Chroma, Milvus, Qdrant and Weaviate implement `IVectorStore` directly over `AdapterHttp` (C §5.5). Probe is
`IAdapterProbe` (C §3); failures map onto `AdapterFailureKind` (C §5.8); credentials and secret header names
come from `CredentialResolver` and the profile (C §5.6). Retry scope per call:

| Store | `Safe` | `Never` |
|---|---|---|
| Chroma | `query`, `get`, collection `GET`, `count`; `upsert` and `delete` by ids (idempotent by id) | collection create |
| Milvus | `search`, `query`, `get`, `describe`, load state; `upsert` (fixed primary key); `delete` by id list | collection create, index create, `load` |
| Qdrant | `points/query`, `points/scroll`, `points` read; `PUT points` upsert by id; `points/delete` by ids | collection `PUT` |
| Weaviate | `v1/graphql` reads, object `GET`, `v1/nodes`, schema `GET`; object `PUT` (replace by id); object `DELETE` | object `POST` (create), schema `POST` |

Today all four retry every verb (V row 4). After core and this layer take their parts, what a shared HTTP
sub-layer would hold is "build a JSON body, send it, read the JSON answer": a dialect interface with seven request
builders and four response readers per store, which `AdapterHttp` plus `IVectorStore` already express. No rule or
copy is left that more than one of these stores would share. Under README's rule it does not earn a place: the
draft's HTTP store sub-layer and V cand 15 are rejected.

### 5.2 Search engine (exists)

Kept for its Lucene DSL, which ElasticSearch and OpenSearch share verbatim: bool and leaf spelling (as their
`IFilterSpelling`), `_bulk`, `_delete_by_query`, `_search`, mapping and `_meta` helpers, alias handling. It
moves onto `AdapterHttp`: `SearchEngineClient` goes, and `_search` and reads are `Safe`; `PUT _doc/{id}`, `_bulk`
with explicit ids, and `_delete_by_query` over a scope are `Safe` (idempotent by id); index create is `Never`.
Its tie loop, similarity, batch outcomes, filter skeleton and shape gate move to this layer.
`ISearchEngineVectorDialect` keeps `MapMetricToken`, `WriteIndexDefinition`, `ValidateEngineMapping`,
`WriteKnnSearchBody`; it loses `HttpClientName`, `HealthPath`, `MaxAttempts`, `RetryDelayMilliseconds` (profile and
core; OS 6 × 100 ms vs ES 3 × 50 ms today, V row 4).

### 5.3 Paired stores

Per D §14 (vector 6) and C §5.4, each reads its sibling driver's published tool and never the sibling's repository.

| Adapter | Tool it reads | Removes (V V10) |
|---|---|---|
| RedisVector | `Koan.Redis` `IRedisConnectionProvider` (exists) | route class and database lookup; own key encoding and digest (now `StorageId`) |
| PgVector | the Npgsql sub-layer's `IRelationalConnector` and `IRelationalDialect.Quote` (relational spec) | 168-line route, discovery URI build, defaults; two quote functions |
| SqliteVec | the SQLite adapter's `IRelationalConnector` and `Quote`, over core `LocalRoute` (C §5.4); `vec0` is loaded by the connector's per-connection initializer (relational spec) | `IsMemory`, `Parse`, memory keeper, unescaped quote, working-directory anchoring (V row 15) |
| MongoAtlasVector | the Mongo adapter's client-per-route tool (document spec; C §5.4) | ≈110-line copy of `MongoClientManager`; route layering |

Pairing (a vector source with no connection of its own uses the same-named sibling source) is route resolution
in core.

## 6. Contribution points

None new. From data: container-name particle, stored managed value (stamped into metadata), read scope (pushed
or refused per §3.3), write guard, field transform. Operation-sourced values (soft delete) are excluded from the
vector read scope by provenance, as `Aodb.CombineWriteStamped` does today
(`src/Koan.Data.Vector/ScopedVectorRepository.cs:39`).

## 7. Initialization steps

| Tier | Vector step |
|---|---|
| Compose | bind `IVectorStore`, `IVectorSpaceShape`, capability references; plan metric in `Metrics`, dimensions within `MaxDimensions`; scope pushable (§3.3) |
| Reach | from core |
| Validate | `Describe` and `Compare` when the space exists |
| Provision | `Create` when absent, then `Describe` and `Compare` |
| Verify | visibility path (native or barrier) recorded as a fact |

## 8. Catalog slot

| On | Holds |
|---|---|
| Source binding | the entity's `VectorSpacePlan`s; store, shape and capability references; `VectorProfile`; compiled `FilterSupport` |
| Variant | issued `ContainerName`; `VectorSpace`; provisioning verdict and native shape; status |

Replaces `VectorConfigs`, `VectorAdapterNaming`'s memo, every adapter's ready set and name-to-id map.

## 9. Specs

- **Every adapter:** `VectorAodbConformance` (exists, all 11); the kit's surface, partition and semantic bases
  (today InMemory and SqliteVec only); `SimilarityConvergence`, `ScopedIdentity`, `EmbeddingValidation` (new); from
  data `FilterConvergence`, `ReadYourWrites`, `ConformanceTenancy`, `ManagedFieldNoLeak`, `FailureClassification`,
  `NameLimits`; from core `ProbeContract`, `SecretRedaction`, `RetryScope`.
- **Profile values:** `MaxBatchPoints` and `MaxRequestBytes` (a batch above each succeeds), `Metrics` (an
  undeclared metric is refused at compose), `BatchAtomic` (`AtomicBatch`), `IdForm` (`ScopedIdentity`).
- **Capability:** `IVisibilityBarrier` (`ReadYourWrites` with the barrier on), `IHybridVectorSearch`.
- **Fallback:** filtering with `IFilteredNearest` hidden.
- Every test factory implements `IVectorAdapterTestFactory` (today 2 of 11).

## 10. Removed

`IVectorSearchRepository` as an adapter contract, with `Upsert`, `UpsertMany`, `Search(VectorQueryOptions)`,
`GetEmbedding(s)` (covered by `Read`), `Flush`, `Sync`, `ExportAll` (no adapter implements it); `VectorCaps` and
its `Describe`; `IOverlayNamingAware` (no implementer; character rules are `AdapterProfile` grammar);
`ScopedVectorRepository`; the residual-is-error rule; per-adapter `Similarity`, `ValidateEmbedding`, `EnsureShape`,
`PhysicalName`, key hashing, tie loops, ready sets, HTTP clients and retry loops, discovery adapters' raw
`HttpClient`; the `Session`-only check in every factory; `SearchEngineClient` and the dialect's transport members.

## 11. Order of work

After data steps 1–7 and core steps 1–7.

1. On all 11, before any rebuild: `SimilarityConvergence`, `FilterConvergence`, `ReadYourWrites`, the kit bases;
   every test factory on `IVectorAdapterTestFactory`. This answers Open questions 1 and 2.
2. `IVectorStore`, `IVectorSpaceShape`, `VectorProfile`, `StorageId`, the vector pipeline replacing
   `ScopedVectorRepository`, and the §5 tools. Rebuild **InMemory** (reference).
3. `IFilteredNearest` over data's `FilterWalker`; widening.
4. **Prove with Qdrant** (HTTP store over `AdapterHttp`: own compiler, UUIDv5 ids, `wait=true`, every-verb retry
   today).
5. **Prove with PgVector** (paired store over the Npgsql tools: sibling quoting and connection, SQL leaves,
   168-line route today, `ON CONFLICT` outcomes).
6. Search engine onto `AdapterHttp`, then ElasticSearch, OpenSearch; Chroma, Milvus, Weaviate; SqliteVec,
   RedisVector, MongoAtlasVector (after the Mongo client tool of the document spec).
7. Delete §10.

## 12. Open questions

| # | Question | Options | Recommendation |
|---|---|---|---|
| 1 | What the native score means per metric in MongoAtlasVector, Milvus (L2 squared?), Chroma (`l2` squared?), Qdrant, RedisVector (`L2` squared?) and SqliteVec. The adapters' formulas disagree (V row 1) and were not checked against the stores | store documentation; or measure | Measure with `SimilarityConvergence` against InMemory (step 1) and fix each `ToCanonical` from the result |
| 2 | Is a write visible to the next search on Chroma and RedisVector? Neither adapter waits (V Confidence; Red V9) | assume native; or require a barrier | Treat as unverified until `ReadYourWrites` passes without a barrier; a store that fails implements `IVisibilityBarrier` |
