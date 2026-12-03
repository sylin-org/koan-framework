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

Replication is a compiled composite owned and disposed by the routing plan. Explicit Replicated mode requires Local
and Remote candidates. Automatic mode composes them when both exist; one candidate remains a single-tier route.
Storage options are composition inputs and are not silently reinterpreted on each operation.

## Identity and segmentation

`ScopedStorageService` is the physical-identity chokepoint. It combines the immutable Storage identity plan with an
operation's Entity/host scope, applies guards, maps logical keys to physical keys, and maps results back without
changing Entity identity. Cross-cutting modules contribute generic segmentation; Storage contains no tenant branch.

## Operations and optional capabilities

`StorageService` is a thin executor over the compiled route. Every store implements `IBlobStore` (`Write`, `OpenRead`,
`Head`, `Delete`); `Exists` is the layer's, answered from `Head`. What a store can do beyond that is an interface it
implements: `IRangedRead`, `IServerSideCopy`, `IListOperations`, `IPresignOperations` (with `MinExpiry` and
`MaxExpiry`; an expiry outside them is refused before any URL exists). The service asks the route's binding and never
casts the store. A listing or presigned URL has no stand-in: on a store without it the call fails with
`NotSupportedException` naming the profiles whose store has it, and `TryPresignRead` returns null. A server-side copy
is attempted only when both profiles use the same store and it implements `IServerSideCopy`.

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
false, and a listing of a missing container is empty. The layer owns what a range means: it refuses a negative start or
an end before the start (`ArgumentOutOfRangeException`), the end clamps to the last byte, a range that starts past the
end fails with `StorageFailureKind.RangeNotSatisfiable` (over `InvalidRequest`), and any range of an empty object is
empty. The store returns the bytes it holds and their length. Listing prefixes compare ordinally.

Seekable uploads are hashed with SHA-256 while preserving caller position. Non-seekable uploads are read once through
`BlobStreams.Buffer`, hashed as they are read, into a seekable copy: memory up to 4 MiB, then a temporary file under
`.koan/storage-temp` that is deleted when the copy closes. Their reported size remains unknown (`0`). A store therefore
always receives a seekable stream from the layer. Cross-provider copy reads then writes; move deletes only after
target success.

## Streams a store shares

`BlobStreams` (namespace `Koan.Storage.Streams`) is the stream work stores would otherwise each write: `Buffer` (above),
`FromCallback` for an SDK that hands its bytes to a callback (a failure before the first byte is thrown natively from
the open, so the layer classifies it; a later one from the read that meets it; disposing the stream stops the call),
and `Slice` for a range over a plain stream (a seekable source is positioned, any other is read past, nothing is
buffered). A store without `IRangedRead` still answers `ReadRange`: the layer reads `Head`, gives the range its meaning
as above, and slices `OpenRead`, so the same range means the same bytes on every store.

Provider docs own actual streaming, consistency, range, stat, presign, durability, and atomicity guarantees. Storage
does not normalize a backend into stronger semantics or claim an atomic commit across provider bytes and Data rows.
