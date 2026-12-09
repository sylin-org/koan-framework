# Vector-adapter playbook

Authority: [adapter standards](../../../../docs/engineering/adapter-standards.md) and the code in `Koan.Data.Vector.Abstractions` and `Koan.Data.Vector`. The general rules (package mechanics, truth gates, AOT, staging) are in [data.md](data.md) and `docs/engineering/adding-a-connector.md`; this file covers the vector seam. Exemplars: **Weaviate** and **Qdrant** (HTTP, over `HttpSource`), **Chroma**, **Milvus**, **ElasticSearch** and **OpenSearch** (over `Koan.Data.Vector.SearchEngine`), **PgVector** (over the Npgsql connector), **SqliteVec** (over the SQLite connector), **RedisVector** (over `Koan.Redis`), **MongoAtlasVector** (over `Koan.Mongo`), and **InMemory** (the oracle store).

## What an adapter is

A vector adapter is a store. `VectorPipeline<TEntity, TKey>` (`Koan.Data.Vector`) owns everything the application meets: isolation and naming (the space name folds entity, partition and source), storage-id issuing, embedding validation, batching, reserved metadata keys, the residual filter, canonical similarity, deterministic ordering, the visibility wait and the receipts. The adapter implements:

| Piece | Contract |
|---|---|
| Factory | `IVectorStoreFactory` (`IVectorAdapterFactory`): `StoreProfile`, `VectorProfile`, `CreateStore<TEntity, TKey>(services, IDataStoreBinding, VectorSpacePlan)`. Also `IDataSourceNodeFactory` to declare its source node. Registered as `IVectorAdapterFactory`. |
| `VectorProfile` | `Metrics` (default cosine, euclidean, dot), `MaxDimensions`, `MaxBatchPoints`, `MaxSearchCandidates`, `IdForm` (`StorageIdForm.Any`, `Uuid` or `Hex(n)`), `IndexedValueForm` (`Native` or `CanonicalString`), `BatchAtomic`, `Accuracy` (`Approximate` or exact), `ReportsWriteOutcomes` |
| Store | `IVectorStore<TKey>`: `Write(VectorWriteBatch, VectorSpace)` returning per-item `WriteOutcome` when the profile says so, `Read(ids, space, withEmbedding)`, `Remove(ids, space)` returning per-id existence, `Nearest(NearestRequest, space)` returning `NativeHit` with the native score, `Clear(space)`, and `ToCanonical(metric, nativeScore)` |
| Shape | `IVectorSpaceShape`: `Describe(space)` returns the `NativeShape` (dimensions, metric) or null when absent, `Create(space)`, `Compare(space, found)` returning `ShapeMismatch` entries. The lifecycle validates and provisions through it under the source's policy. |
| Filters (optional) | `IFilteredNearest<TNode>` over an `IFilterSpelling<TNode>`: `Nearest(request, filter, space)` and a scoped `Clear`. Declare the `FilterSupport` you proved. A clause the store does not declare is a residual the pipeline evaluates over widened candidates. |
| Visibility (optional) | `IVisibilityBarrier` (`MaxWait`, `MakeVisible(space, written, present)`) when a write is not visible at once; prefer the store's native flag (`wait=true`, `refresh`) and use `VectorVisibilityPoll` only when there is none. |

## Tools you call, not rewrite

`VectorStorageIds` (issues a `StorageId` in the profile's `IdForm`: an id that is already a UUID stays itself, anything else a deterministic UUIDv5; the logical key rides in the store), `VectorEmbeddings` (dimension, finiteness, non-zero norm for cosine), `VectorBatching`, `VectorCanonicalValues` (reserved `__koan_` prefix, metadata byte estimates, indexed value forms), `VectorSearchOrchestrator` (candidate widening at the boundary tie, residual filter, canonical similarity, order), `VectorVisibilityPoll`. Metadata is a `DataObject`; the reserved prefix is `StoreProfile.ReservedMetadataPrefix`.

## Source node

HTTP stores declare an `HttpSourceDeclaration` and call `HttpSource` for route, credential, probe, source node and client; the factory is about 115 to 275 lines. A native probe stays the factory's own (Milvus's coded probe). Non-HTTP stores take their connector: PgVector `NpgsqlConnector`, SqliteVec the SQLite `IRelationalConnector` (`vec0` loaded through `OnOpen`), RedisVector the shared Redis connection (and asks `COMMAND INFO FT.CREATE` and `FT._LIST` rather than reading an error), MongoAtlasVector Mongo's route and client provider. A `zen-garden://` intent is resolved at reach by `AdapterGraph`; no factory parses it.

## Failure by code

Declare a `FailureMap` on the `StoreProfile` (and on the `HttpProfile` for HTTP: `Failures`, `ReadCodes` for a body code). MongoAtlasVector reuses Mongo's one map (codes 48, 68, 85 and 86 are `Conflict`); PgVector maps SQLSTATE; RedisVector has no code, so it asks before it acts. A lost create race is recognised by `Classify(error).Kind == Conflict`, never by message text. Send writes with `RetryScope.Never` unless repeating the call changes nothing (an id-keyed upsert or delete may declare `Safe`).

## Similarity

Know the store's raw score and map it once in `ToCanonical` into the canonical scale (finite, monotonic, higher is closer, in [0,1]): Qdrant cosine similarity `(s+1)/2`, euclid distance `1/(1+d)`, dot through a sigmoid; Chroma cosine distance `1-sim`, l2 **squared** (take the square root before mapping), ip `1-inner-product`. The kit's `SimilarityConvergence` pins the formulas with numbers. Use the identical mapping for any threshold pushdown, or leave it a residual and request enough candidates to make it honest.

## Oracle

Derive `VectorConformance<TFactory>` (`tests/Suites/Data/VectorAdapterSurface/Koan.Data.VectorAdapterSurface.TestKit/`) with a `TestFactory` fixture as `WeaviateConformance` does. It extends `AdapterConformance` and runs the mandates V-M01 to V-M09 (similarity convergence, scoped identity, embedding validation, filter convergence against `DictionaryFilterEvaluator`, read-your-writes, tenancy, managed fields, failure classification, name limits) and the annex V-01 to V-24 (space plan, embedding boundaries, upsert and delete outcomes, positional get-many, neutral metadata algebra, ordered search, execution truth, session visibility, native prefilter, bulk, atomic batch, export, lifecycle policy, isolation, coordination, failure lifecycle, warm path) plus the AODB isolation modes (row, container, database). A cell the store cannot honour is declined with a reason in the derived class; a silent skip is not conformant. Override the hooks for the store: `SupportsBackendRestart`, `RestartBackend`, `HasReadOnlySource`, `HasExternalSource`, `ExpectedCandidatesConsidered`, `SettingsForBoot` (the sources `VectorConformance`, `SourceA`, `SourceB`, `VectorReadOnly` with `Access=ReadOnly`, `VectorExternal` with `StorageLifecycle=External`), and `Point` for the fixture. A pure vector store also needs a record store for V-22; reference `Koan.Data.Connector.Json`. One container per assembly: `[assembly: Xunit.AssemblyFixture(typeof(<Your>TestFactory))]`. Run `pwsh scripts/forge-verify.ps1 -Adapter <Name> -Plane vector`.

## Provider notes (probed against live stores; re-probe before relying)

- **Chroma 1.5.x.** REST v2 under `/api/v2/tenants/{tenant}/databases/{database}` (the prefix is required). Readiness `GET /api/v2/heartbeat`; the image has no HEALTHCHECK, so wait on the endpoint. Item routes address the collection UUID only; resolve it by name and refresh on 404. `hnsw.dimensions` is not a create field (the dimension pins from the first upsert). `where` operators are single-key; multi-key implicit AND is rejected, so always emit `$and`. Range operators are numeric-only server-side. Never write `null` metadata entries (a server bug leaked metadata across deleted collections); write `{}`. Clear by `where` with an always-true predicate; delete-by-ids cannot express all.
- **Qdrant.** Writes are synchronous with `wait=true`; the id must be a UUID or unsigned integer (`IdForm = Uuid`).
- **Weaviate.** Writes are asynchronous: declare an `IVisibilityBarrier` over the cluster `v1/nodes` object counts. A class name grammar of letters, digits and `_`.
- **Redis Search.** `FT.CREATE` has no code for "exists": ask `FT._LIST` first and again after a failed create to detect a lost race.
