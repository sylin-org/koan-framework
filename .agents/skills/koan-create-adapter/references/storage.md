# Storage-adapter playbook

Authority: [adapter standards](../../../../docs/engineering/adapter-standards.md), the storage layer spec (`docs/initiatives/adapter-convergence/specs/storage.md`, a design record) and the code in `Koan.Storage`. Package mechanics and gates are in [data.md](data.md) and `docs/engineering/adding-a-connector.md`. Exemplars: **Local** (`src/Connectors/Storage/Local/`, a directory) and **S3** (`src/Connectors/Storage/S3/`, the AWS SDK, with an emulator adoption path); `Replicated` and the Entity catalogue are layer features composed over stores, not connectors.

## What an adapter is

A storage provider is an `IBlobStore` (`src/Koan.Storage/Abstractions/Contracts/IBlobStore.cs`):

| Member | Rule |
|---|---|
| `Name`, `Placement` (`StorageProviderPlacement`), `Names` (`StorageNames`), `Failures` (a `FailureMap`, default `StorageFailures.None`), `Node` | the provider's identity, where it lives, its container and key grammar as data, its native failure codes, and its node `storage:{Name}` |
| `Write(ContainerName, ObjectKey, HashedContent, contentType)` | returns a `WrittenObject`; an overwrite is atomic: a reader sees the old object or the new one, never part of either. The content is a `HashedContent` stream whose one read the layer hashes |
| `OpenRead(container, key)` | a stream; a missing object or container is `NotFound`, by code through the `FailureMap` |
| `Head(container, key)` | an `ObjectStat?` or null; carries the content type `Write` received and an entity tag that changes when the bytes change |
| `Delete(container, key)` | `true` when the object existed |

Optional interfaces, each a native feature: `IRangedRead` (`OpenReadRange(container, key, from, to)` returning the stream and length), `IListOperations`, `IPresignOperations`, `IServerSideCopy`, `IContentHashes`, `IContainerProvisioning`. The layer asks the capability binding; a store without `IRangedRead` is read by the layer (open, skip, limit), and a missing listing or presign fails with a correction.

## What the layer does so you do not

- **Key grammar.** `ObjectKey` and `ContainerName` are values the layer builds once (`/` separators, no leading `/`, no empty, `.` or `..` segment, no control character, lower case on every store). A key one store refuses is refused before any store sees it. Your `StorageNames` adds only the store's own forbidden characters and bucket or directory grammar (S3: 3 to 63, lower case, digits, hyphen). Never sanitise a key yourself.
- **Meaning of absence and range.** `NotFound` is one answer whichever way the store reports it. A range is inclusive, `to` clamps to the last byte, a range past the end fails with the range-not-satisfiable kind, and any range of an empty object is empty. Return bytes and length; the layer applies the meaning.
- **Transfer.** `BlobStreams` bounds buffering for a non-seekable input (memory up to a bound, then a `LocalRoute` temp file), bridges a callback to a stream, and slices a range over a plain stream.
- **Hashing.** `HashedContent` is the one pass that gives the layer its SHA-256 and length.

## Node and failure

The provider is a node (`storage:{Name}`) with provisioning step P1 (container creation under consent through `ProvisioningGate`). A provider reached over a network has an `IAdapterProbe` returning `ProbeResult`; Local has none. S3 sends through the SDK with `HttpProfile.TrustedRoots` for a private root; the emulator is adopted only through the shared `AwsEmulatorDiscovery` and a named `KoanMagic`. Classify native codes in the `FailureMap` (S3 error codes, Local IO exceptions); never match message text. Time comes from `TimeProvider`.

## Oracle

Derive `StorageProviderConformance` (`tests/Suites/Storage/Koan.Storage.TestKit/`), as `LocalStorageConformance` does: name the `Store`, implement `Point` (and `Configure`) to aim the store at its backend under the kit's unique `Prefix`, and dispose what you created. The kit also derives `AdapterConformance`, so `ProbeContract`, `SecretRedaction` and `HostClock` run on `storage:{Store}`. It adds a profile with the ranged read hidden (so the layer's fallback runs) and one that reports every absence as a thrown `NotFound`. A remote store needs a real or emulated backend: the S3 oracle (`Koan.Storage.Connector.S3.Tests`) and the AWS emulator suite are the pattern. Run the storage suites Docker-free for Local and with the emulator for S3.
