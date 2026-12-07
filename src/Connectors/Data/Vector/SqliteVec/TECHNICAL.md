---
title: Sylin.Koan.Data.Vector.Connector.SqliteVec - Technical Reference
description: Durable embedded exact Vector provider for Koan.
packages: [Sylin.Koan.Data.Vector.Connector.SqliteVec]
source: src/Connectors/Data/Vector/SqliteVec/
---

## Composition

`SqliteVectorModule` registers typed options and one host-owned factory. The factory declares the vector source as a
data node over the SQLite adapter's `SqliteConnector`: placement, memory keeper, pooled connections, and posture are
SQLite's own route (`IRelationalConnector` / `LocalRoute`), and identifier quoting is the SQLite dialect's. The pinned
`vec0` extension is registered through `IRelationalConnector.OnOpen`, so every connection SQLite opens for that route
loads it exactly once. Vector Core elects the provider, compiles `DataSourcePlan` and `VectorSpacePlan`, enforces
operation policy, and owns search orchestration, filtering, visibility, and batching.

The implementation has four runtime responsibilities:

1. `SqliteVecAdapterFactory` resolves the paired SQLite route, declares the source node, and creates stores.
2. `SqliteVecNative` selects one exact RID payload and verifies its hash, entry point, and reported version.
3. `SqliteVecStore` implements `IVectorStore<TKey>` and `IVectorSpaceShape` over vec0.
4. `VectorMetadata` encodes the closed neutral algebra without reflection or provider objects.

## Physical model

Each compiled Entity/source/partition/space name resolves through the shared naming layer to one deterministic
container, which is one `vec0` virtual table:

```sql
CREATE VIRTUAL TABLE <container> USING vec0(
  id TEXT PRIMARY KEY,
  embedding float[N] distance_metric=cosine|L2,
  scope TEXT PARTITION KEY,
  +logical TEXT,
  +metadata TEXT
)
```

The composite `StorageId` is the primary key, the scope identity is vec0's partition key, and Koan hard scopes are
therefore isolated by the store while the layer stays unaware of the mechanism. Arbitrary metadata predicates are
not pushed into vec0; the shared vector layer evaluates them as residuals over exact candidates.

Existing tables are validated for dimensions, metric, identity, scope, logical key, and metadata columns through the
declaration SQLite keeps in `sqlite_master`. Incompatible External shape rejects; it is never repaired. Managed shape
creation is guarded by `DataSourcePlan.Demand`. Missing reads return empty without creating a directory, file, table,
or native extraction.

## Mutation and search

Single save and batch save execute delete-plus-insert per point inside one `BEGIN IMMEDIATE` transaction and report
each point's `Inserted` or `Updated` outcome. Delete batches also use one transaction and report each input position.
`Clear` deletes only the current container/scope; it does not drop shape.

Search sends a float32 query blob to native vec0 exact KNN with `k` given by the layer. The store returns native
distances; `ToCanonical` maps vec0 cosine distance to `1 - d` and L2 distance to `d`, and the layer applies the
portable similarity, ordering, threshold, and candidate-widening rules. There is no adapter tie loop and no
`IFilteredNearest`.

Connections come from SQLite's route: a file-backed route uses its pooled connections and shared in-memory
placement keeps SQLite's host-owned keeper. The adapter owns no global connection, semaphore, or public reset path.

## Native supply chain

The package embeds sqlite-vec v0.1.9 for win-x64, linux-x64, and linux-arm64. Extraction targets a versioned temporary
path and uses race-safe replacement. The loader accepts only `sqlite3_vec_init`, verifies the embedded SHA-256 before
loading, and requires `SELECT vec_version()` to return `v0.1.9`. Platform, integrity, load, entry-point, and version
failures are distinct corrective errors.

## Capability truth

The adapter declares exact kNN, cosine and Euclidean metrics, normalized scores reported through the layer,
`StorageIdForm.Any`, atomic batches, per-item write outcomes, and immediate Session visibility. DotProduct is not
declared: a DotProduct space is refused with a corrective error naming the supported metrics. Metadata filters are
served by the shared layer's residual evaluation, not natively. Hybrid search, native continuation, streaming
results, and multi-vector points remain unclaimed and fail closed at the shared Vector boundary.

## Adapter-author checklist

Use this connector as a reference for the execution boundary, not as a template for SQLite-specific mechanics:

- accept an immutable source and space decision;
- read a sibling driver's published tool instead of copying its route, quoting, or connection code;
- keep provider-specific configuration to irreducible placement or bounded work;
- validate complete input before mutation;
- implement isolation on every read and mutation surface;
- make capability declarations executable;
- preserve source policy before any implicit provisioning;
- report exact/approximate, score, visibility, and batch facts honestly;
- keep native/client lifetime host-owned and the warm path free of election, reflection, or fallback branches.

The complete cross-provider contract is the [data adapter development primer](../../../../../docs/architecture/data-adapter-development-primer.md).
