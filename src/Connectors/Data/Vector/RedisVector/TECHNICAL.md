# RedisVector adapter technical contract

## Ownership

`VectorSpacePlan` owns source, name, dimensions, metric, visibility, and model. `DataSourcePlan` owns access and
storage lifecycle. `RedisVectorOptions` owns bounded vector work only. `Koan.Redis` remains the single discovery,
connection-pooling, multiplexer, and disposal owner; this connector neither registers nor disposes a Redis client.

`RedisVectorVectorAdapterFactory` declares the vector source as a node over `IRedisConnectionProvider` and the
shared `redis` node, then creates stores from that connection. `RedisVectorStore` executes StackExchange.Redis hash
and Redis Search commands. `RedisVectorSpelling` is the only metadata projection and filter spelling. There is no
connector-local route, repository, health contributor, or pass-through client wrapper.

## Index and key shape

The shared naming service composes Entity, source, partition, and segmentation particles with a `_vector` anchor.
Each container owns one `koan_vector_*` Search index, one hash-key prefix `koan:v:{container}:point:`, and one
immutable marker. `StorageId` is the point identity: its value is the hash key suffix and its logical key is stored
beside it, so no second key encoding or digest exists. The marker and `FT.INFO` must agree on HASH storage, prefix,
exact FLAT algorithm, FLOAT32 dimensions, metric, space, and model. Shape disagreement fails before mutation and is
never repaired.

The store addresses the logical database of the shared multiplexer. A paired record or cache source can keep its
own logical database on the same Redis process; the vector plane does not retarget it. Readiness probes the
low-privilege `FT.INFO` Search surface and leaves vector-shape validation to the declared space boundary instead of
requiring the administrative `FT._LIST` command.

## Metadata and filtering

Hashes store the logical and storage identity, compiled scope, little-endian FLOAT32 embedding, and lossless
`VectorMetadata` JSON. Atomic replacement removes stale projected fields before every upsert.

Four fixed TAG fields carry hashed path-presence, typed scalar, typed array-element, and positive array-size
tokens. The schema is created once and never altered: no `FT.ALTER`, no schema lock, and no per-path NUMERIC
fields. Filter compilation implements the neutral missing/null rules, nested paths, `Eq`, `Ne`, `In`, `Nin`,
`Has*`, `Size`, `Exists`, `All`, `Any`, and `Not`. Numeric ranges and string-prefix operators are not pushed; the
shared vector layer evaluates them as residuals and widens candidates, reporting `Approximate`. A value type the
adapter cannot encode throws `NotSupportedException`; there is no silent omission.

Hash tokens avoid query escaping and prevent one user's metadata value from becoming query syntax.

## Search and lifecycle

Search executes `FT.SEARCH` with a native scope/filter precondition and an exact FLAT KNN clause. The store returns
native distances; the layer applies the portable similarity, order, top bound, threshold, and widening rules.
`ToCanonical` maps cosine distance to `1-d`, Redis's squared L2 distance to `sqrt(d)`, and inner-product distance
`1-dot` to `1-dot`.

`Describe`, `Create`, and `Compare` own the index and marker shape. The variant lifecycle owns access and
storage-lifecycle policy, provisioning consent, and readiness; the store performs no policy decision of its own.
Reads never create shape. Clear deletes only keys admitted by the active native scope. Awaited mutations are
Session visible; `Sync` is therefore a no-op barrier. External/read-only ceilings are enforced at their owning
boundary.

Save uses an atomic per-point Lua hash replacement; save/delete batches are pipelined through the shared
multiplexer and preserve per-item outcomes while truthfully reporting `NotGuaranteed` whole-batch atomicity. Store
disposal marks the store unusable and never disposes the shared multiplexer.
