# Sylin.Koan.Storage technical contract

## Runtime ownership

`StorageModule` is the only supported registration path. It binds `Koan:Storage`, compiles one provider catalog and
one immutable routing plan, registers the physical-identity decorator, forces plan construction during module start,
and projects the same decisions into composition facts. Contract vocabulary lives under `Koan.Storage.Abstractions.*` in
`Sylin.Koan.Storage`.

## Provider catalog and routing plan

Core `ProviderCatalog<IBlobStore>` owns normalized identities, priority metadata, stable ties, and duplicate
rejection. Storage specializes it with provider placement, each store's `CapabilityBinding` (read once, from the
interfaces it implements), profile semantics, and corrections.

Every configured profile compiles to one `StorageRoute`: store or composite instance, container, capability binding, and
`ProviderSelectionReceipt`. Explicit pins are required intent. Automatic routes select the highest-priority candidate
within a placement. A single profile becomes the implicit default; multiple profiles without `DefaultProfile` remain
valid only for explicitly addressed operations.

Replication is a compiled composite: one `ReplicatedStorageProvider` per replicated profile, a node of its own
(`storage:replicated:<profile>`) over its two tiers' nodes. Explicit Replicated mode requires Local and Remote
candidates. Automatic mode composes them when both exist; one candidate remains a single-tier route.

A replicated write lands in the cache tier and is journalled; `ReplicaSync`, core's `AdapterWorker`, pushes the journal
to the durable tier every 5 s on the host's clock. The journal keeps one change per `(container, key)`, the latest; a
change the durable tier refuses is retried on a `RetrySchedule` (5 s doubling to 5 min, ten retries), and the node shows
Degraded, "Behind by n", until the tier takes it. A change past its retries waits for a newer change of its object or
the next start. The manifest (length, entity tag, content type, whether each tier holds the object) and the journal
live under `LocalCache:StatePath` (default `.koan/storage-replica/<profile>`), are loaded by the node's provision step
before it serves, and are committed whole through `LocalRoute.Replace`. A read the cache misses falls through to the
durable tier and is pulled into the cache with the durable copy's content type; eviction keeps the cache under its
quota by dropping objects the durable tier already holds. Every call waits for the node to serve. A tier's failure
reaches the layer with the meaning the tier's own failure map gives it.
Storage options are composition inputs and are not silently reinterpreted on each operation.

## Identity and segmentation

`ScopedStorageService` is the physical-identity chokepoint. It combines the immutable Storage identity plan with an
operation's Entity/host scope, applies guards, maps logical keys to physical keys, and maps results back without
changing Entity identity. Cross-cutting modules contribute generic segmentation; Storage contains no tenant branch.
`StorageKeyParticleFormatter` writes each segmentation value as an injective lower-case particle (an upper-case
scalar is `!` and its lower case, `!` is `!!`, a scalar whose lower case another shares is `!~` and six hex digits),
so a store's lower-casing never merges two values; nothing decodes it, since a logical key is projected by stripping
the particle as built.

## Operations and optional capabilities

`StorageService` is a thin executor over the compiled route. Every store implements `IBlobStore` (`Write`, `OpenRead`,
`Head`, `Delete`); `Write` returns what the store stated about the object it wrote (`WrittenObject`: entity tag and last
change, as its `Head` would report them), so the layer never asks again, and `StorageObject.ETag` carries it; `Exists` is the layer's, answered from `Head`. What a store can do beyond that is an interface it
implements: `IRangedRead`, `IServerSideCopy`, `IListOperations`, `IPresignOperations` (with `MinExpiry` and
`MaxExpiry`; an expiry outside them is refused before any URL exists). The service asks the route's binding and never
casts the store. A listing or presigned URL has no stand-in: on a store without it the call fails with
`NotSupportedException` naming the profiles whose store has it, and `TryPresignRead` returns null.

A listing has two surfaces. A store lists `ListedBlob` (key, length, last change, entity tag) and nothing more. The
application's `StorageObjectInfo` keeps the content type, composed in one place, `StorageService.ListObjects`: from the
store's `ITypedListing` where it has one, otherwise from `Head` per item, asked ahead of the caller with at most eight
in flight and cancelled when the caller stops. `StorageListing.Fast` returns the store's listing as it is, with no
content type. While the Entity catalogue is kept and the container is current, the catalogue answers instead (below),
with the content type and, where known, `ContentHash`. A server-side copy is attempted only when both profiles use the
same store and it implements `IServerSideCopy`.

## Names, absence and ranges

The layer builds every name a store receives, once per call, through the elected store's `StorageNames`. An
`ObjectKey` is `/`-separated segments with no leading `/`, no empty, `.` or `..` segment and no control character,
within the store's byte limit and without the characters it forbids (Local: the file-name characters some host
refuses). A `ContainerName` carries the application's name and the store's: a store whose names are global declares a
`Namespace` that is composed in front of the container by `IdentifierComposer`, then cased and checked against the
store's container rules (S3: `<prefix>-<container>`, 3 to 63 lowercase letters, digits and hyphens). A name either
rule refuses fails with `ArgumentException` before any store is called.

Every store call is wrapped once: what the store throws is classified through its `FailureMap` (`IBlobStore.Failures`)
and leaves as `AdapterFailureException`; a failure the map does not know passes unchanged. A missing object or
container is `AdapterFailureKind.NotFound` on every store: reads fail with it, `Head` returns null, `Delete` returns
false, and a listing of a missing container is empty. A store may report absence from `Head` and `Delete` either by
returning null or false or by failing with `NotFound`; the service makes the two one in a single place (`OrAbsent`),
and the kit proves both ways on every store. The layer owns what a range means: it refuses a negative start or
an end before the start (`ArgumentOutOfRangeException`), the end clamps to the last byte, a range that starts past the
end fails with `StorageFailureKind.RangeNotSatisfiable` (over `InvalidRequest`), and any range of an empty object is
empty. The store returns the bytes it holds and their length. Listing prefixes compare ordinally.

An upload is read once. The layer wraps it in `HashedContent` (`Koan.Storage.Streams`), a forward-only stream that
hashes with SHA-256 as the store reads it, and `IBlobStore.Write` takes that type: the store reads it to its end, and
that read is the stored object's `ContentHash` and `Size`, whether or not the caller's stream could seek. `Expected`
carries a length the caller's stream stated ahead (a store that sends a length first reads it there); the hash and
length throw until the content is read to its end, and a store that returns from `Write` earlier fails the call.
Cross-provider copy reads then writes; move deletes only after target success.

## The Entity catalogue of instances

A rebuildable view of what each store holds (`StoredInstance`, one row per object: store node, physical container and
key, size, content type, `ContentHash`, entity tag, last change), kept by `StorageService` beneath scoping, so one row
describes one stored object whatever scope wrote it. The rows are framework Entities (`[FrameworkEntity]`, internal,
`IAmbientExempt`) on data's default source. Applications read them only through `IStorageService.ListObjects`, which
stays scoped.

- **Active only while data's default source serves.** The catalogue's node, `storage:catalogue`, holds an optional
  dependency on the node that carries data's default-source capability; with none, or none serving, no row is kept and
  the store answers everything as before. A change the layer makes while the catalogue is not kept marks every
  container for a rebuild on its next listing.
- **Kept in step.** Every write, delete and transfer through the layer saves or removes the row after the store
  succeeded, with the entity tag and last change the store's `Write` stated (no extra `Head`). A catalogue write that fails is logged and the container is rebuilt; it never fails the blob operation.
- **Rebuilt per container, lazily.** A container whose state (`StoredContainer`) is not current is rebuilt in the
  background on its first listing by `CatalogueSync`, core's `AdapterWorker`: the store is listed, each object read
  with `Head`, its hash asked of a store that implements `IContentHashes` (Local does; S3 does not, and an entity tag
  is never read as a hash), and rows the store no longer lists are removed, except those the layer changed meanwhile.
  Until it completes the store answers the listing.
- **Forward-only.** A store without `IListOperations` cannot be rebuilt: its rows come from the writes and deletes
  through the layer, and listing it still fails as before.
- **On the node.** Each elected store's node runs a Verify step, `storage:catalogue`: Ready with "Catalogue rebuilding
  for <containers>; listings come from the store." while any is rebuilt, Ready with a forward-only message for a store
  that cannot be listed, plain Ready otherwise.
- **Limits.** A change made to a store outside the layer is not seen until its container is rebuilt; nothing
  reconciles periodically. A container's rows are read whole (`Query`), because not every data adapter pages in its
  store. A replicated profile is one store to the catalogue (`storage:replicated:<profile>`); its own manifest stays.

## Nodes and provisioning

Each store declares its node (`IBlobStore.Node`, `storage:<name>`, family `storage`): its profile and the store as
owner, so a store with something to reach is probed through its `IAdapterProbe`. The routing plan declares the node of
every store a profile elects, required, in the host's `AdapterGraph`; a replicated profile elects both tiers and
declares its own node over them. A store no profile elects is not declared.

A store whose containers exist apart from their objects implements `IContainerProvisioning`. Step P1 runs in the layer
before every write and before a server-side copy's target: per container on first use, the store is asked whether it
exists, and a missing one is created only when core's `ProvisioningGate` allows, asked through the host's graph (in
Production, the store's `ConsentSetting` or that host's `Koan:AllowMagicInProduction`). A refusal is
`AdapterFailureKind.NotFound` naming the consent. A container found or created is held in a bounded memo on the
node's slot; a failure is not held, so the next write asks again. Local's containers are directories under the
application's own route and need no gate.

## Streams a store shares

`BlobStreams` (namespace `Koan.Storage.Streams`) is the stream work stores would otherwise each write: `Buffer` (above),
`FromCallback` for an SDK that hands its bytes to a callback (a failure before the first byte is thrown natively from
the open, so the layer classifies it; a later one from the read that meets it; disposing the stream stops the call),
and `Slice` for a range over a plain stream (a seekable source is positioned, any other is read past, nothing is
buffered). A store without `IRangedRead` still answers `ReadRange`: the layer reads `Head`, gives the range its meaning
as above, and slices `OpenRead`, so the same range means the same bytes on every store.

Provider docs own actual streaming, consistency, range, stat, presign, durability, and atomicity guarantees. Storage
does not normalize a backend into stronger semantics or claim an atomic commit across provider bytes and Data rows.
