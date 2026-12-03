# Sylin.Koan.Storage.Connector.Local technical contract

## Activation and options

`LocalStorageModule` binds `Koan:Storage:Providers:Local`, registers `LocalStorageProvider`, and reports its resolved
configuration/capability posture. `BasePath` defaults to `.koan/storage`, so a bare reference composes; an explicitly empty value still fails
validation. Relative paths resolve against the process working directory once when the singleton provider is
constructed.

## Physical layout and safety

Objects live under `<base>/<container>/<sha1-prefix>/<normalized-key>`. The two-byte hash prefix reduces hot
directories without changing the provider key returned to callers. The base is a `Koan.Core.Routes.LocalRoute`: every
container and object path is placed with `LocalRoute.Combine`, which refuses a result outside the base, so container or
key input cannot escape the root.
Each slash-delimited key segment also rejects control characters and the portable Windows-reserved punctuation
`< > : " | ? *` on every host, plus any additional character the current filesystem reports invalid.

Writes copy into a unique sibling temporary file, flush managed buffers, and replace the destination. Cancellation or
failure removes the temporary file. The provider does not promise disk write-through, journal policy, or recovery of
orphan files left by process/host termination between filesystem operations.

## Capability declaration

The provider declares sequential read, seek, stat, list, and server-side copy. It implements the matching optional
interfaces and declares `StorageProviderPlacement.Local`. Presign tokens/interfaces are intentionally absent.

`OpenReadRange` returns the bytes from the start to the clamped end as a `BlobStreams.Slice` over the file, without
buffering; a start past the end returns no bytes, and the layer gives that its meaning. `ListObjects` walks shard directories, reconstructs
logical provider keys, applies a prefix ordinally, ignores temporary files, and tolerates concurrent removal. Copy
uses `File.Copy` within the provider root and overwrites the target.

## Failure semantics

The provider's `FailureMap` classifies `FileNotFoundException` and `DirectoryNotFoundException` as `NotFound`, so a
missing object or container reads as absence through the layer. Its `StorageNames` forbid `< > : " | ? * \` in keys
and, with `/`, in container names, so a key written on one host reads on every other; the layer refuses a traversal
segment or any of those characters with `ArgumentException` before the provider is called. Filesystem authorization,
capacity, sharing, and IO failures remain visible to callers.
