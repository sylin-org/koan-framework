# Sylin.Koan.Storage.Connector.Local technical contract

## Activation and options

`LocalStorageModule` binds `Koan:Storage:Providers:Local`, registers `LocalStorageProvider`, and reports its resolved
configuration/capability posture. `BasePath` defaults to `.koan/storage`, so a bare reference composes; an explicitly empty value still fails
validation. Relative paths resolve against the process working directory once when the singleton provider is
constructed; nothing is created then.

The store is the node `storage:local`, its route the base directory. Reaching no network, it has no probe. Its
Validate step creates the base directory when absent and writes and removes a file in it; a refusal leaves the node
unable to start, with the correction naming `BasePath`, and never stops the host. Its Provision step is the sweep
(below). `LocalSweeper`, an `AdapterWorker`, rechecks the node every `SweepInterval` (default 1 h) on the host's
`TimeProvider`, so the sweep runs again; it does nothing while no profile elects the store.

## Physical layout and safety

Keys and containers are lower case (declared in Local's `StorageNames`, applied by the layer before the provider is
called), so a case-insensitive volume never folds two names into one file: on Local `Acme.pdf` and `acme.pdf` are one
object, and `Head` and listings return the lower-case key.

The store is content-addressed within a container (owner decision, 2026-12-03):

```text
<base>/<container>/blobs/<h0h1>/<h2h3>/<sha256>[.ext]       the bytes, once per distinct content
<base>/<container>/blobs/<h0h1>/<h2h3>/<sha256>.koan.json   length, first writer's content type and extension, instance count
<base>/<container>/names/<key>.koan.json                     one instance per key: key, key as given, hash, length,
                                                             content type, last change
<base>/<container>/tmp/                                      every file is written here first
```

`names/` is the truth; a blob's instance count is a cache of it. Bytes are shared within one container only: two keys
with the same bytes are two instances of one blob, the same key in two containers is two blobs. The extension is the
first writer's: after the last `.` of the key's last segment, 1 to 16 of `[a-z0-9]`, else none. The instance keeps the
key as the caller gave it as metadata, never for lookup. Lookup by hash is the exact record name, never a scan. The
base is a `Koan.Core.Routes.LocalRoute`: every path is placed with `LocalRoute.Combine`, which refuses a result outside
the base, so container or key input cannot escape the root.

A write drains the content (`HashedContent`) into `tmp/`; under the (container, hash) lock an existing blob gains an
instance and the copy is discarded, else the copy is renamed into place and its record written; then, under the
(container, key) lock, the instance is committed and the blob it named before gives one up. The last instance removed
takes the blob and its record. Every record and blob is committed with core's `LocalRoute.Replace`, so a reader sees
the old file or the new; readers open with read and delete sharing, and a read that finds its blob released by an
overwrite reads the key again. The locks are in-process: one process per base directory.

The sweep reconciles each container with `names/`: an instance whose blob is missing is removed and logged once with
container and key, and shows the node Degraded until a sweep finds none; a blob's count is set from the instances that
name it; a blob no instance names, a blob file without a record, and a temporary file are removed, then the empty
directories under `names/` and `blobs/` (a write that loses that race makes its directory again). Anything changed
within `SweepGrace` (default 10 min) is left to a later sweep, so a write in flight is never taken for debris. There
is no migration from the earlier shard layout.

## Capability declaration

The provider declares sequential read, seek, stat, list, and server-side copy. `Head` reads the key's instance alone,
never the blob: length, the content type written, the instance's last change, and the content hash as the ETag. It implements the matching optional
interfaces and declares `StorageProviderPlacement.Local`. Presign tokens/interfaces are intentionally absent.

`OpenReadRange` returns the bytes from the start to the clamped end as a `BlobStreams.Slice` over the file, without
buffering; a start past the end returns no bytes, and the layer gives that its meaning. `ListObjects` walks the container's directory, recovers each
key through the layout, applies a prefix ordinally, ignores temporary files, and tolerates concurrent removal. Copy
within a container is a new instance of the same blob, with the source's content type; across containers it copies the
bytes.

## Failure semantics

The provider's `FailureMap` classifies `FileNotFoundException` and `DirectoryNotFoundException` as `NotFound`, so a
missing object or container reads as absence through the layer. Its `StorageNames` forbid `< > : " | ? * \` in keys
(and a key segment ending in `.koan.json`, the ending of its own records) and, with `/`, in container names, so a key written on one host reads on every other; the layer refuses a traversal
segment or any of those characters with `ArgumentException` before the provider is called. Filesystem authorization,
capacity, sharing, and IO failures remain visible to callers.
