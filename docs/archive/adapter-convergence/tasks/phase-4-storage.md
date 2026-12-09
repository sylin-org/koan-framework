---
type: GUIDE
domain: storage
title: "Adapter convergence: phase 4 cards (storage)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: draft
  scope: task cards for the storage family (layer, Local, S3, Replicated); paths and counts are as of authoring and must be verified
---

# Phase 4: storage

Read [BOOTSTRAP.md](../BOOTSTRAP.md), then [specs/core.md](../specs/core.md) and
[specs/storage.md](../specs/storage.md). Phase 1 is done. The lane works on branch `adapter/storage` in its own
worktree, one commit per card ("(adapter convergence phase 4, storage N)"), and keeps its record in
[LEDGER-storage.md](../LEDGER-storage.md). Run the cards in order. Every card's proof also includes the
acceptance contract in [README.md](../README.md), `forge-verify -DockerFree` and docs-lint.

`L` = `src/Connectors/Storage/Local/LocalStorageProvider.cs`, `S3` = `src/Connectors/Storage/S3/S3StorageProvider.cs`,
`R` = `src/Koan.Storage/Replication/ReplicatedStorageProvider.cs`, `SS` = `src/Koan.Storage/StorageService.cs`.

**Tree against the spec (verified 2026-12-03).** The spec's "lines today" (Local 316, S3 1,214, Replicated 1,082)
do not match the tree: `L` is 220 lines (C4 moved its containment onto `LocalRoute`), `S3` is 889, `R` is 648 plus
its manifest, journal and options (about 370). The removals the spec names are all present. Targets scale with the
tree; the ledger records each before and after. Storage has no health contributor of its own, so register row R22
does not apply here.

| Card | Title | Files (est.) | Merge point |
|---|---|---|---|
| ST1 | The storage kit, lifted from S3; Local's gaps recorded | ~10 | |
| ST2 | The contract: `IBlobStore`, `IRangedRead`, capabilities bound | ~22 | |
| ST3 | Layer values and meanings: `ObjectKey`, `ContainerName`, not found, range | ~20 | |
| ST4 | `BlobStreams` (T1) | ~10 | after ST4 |
| ST5 | Providers as nodes; provisioning step P1 | ~16 | |
| ST6 | Local rebuilt | ~10 | |
| ST6a | Keys are lower case on every store (owner decision) | ~14 | |
| ST6b | Local content-addressed (owner decision) | ~22 | |
| ST7 | S3 rebuilt | ~18 | |
| ST8 | Replicated as a node over two nodes, on the worker | ~16 | after ST8 |
| ST9 | The Entity catalogue of instances (owner decision; not started without the consultant) | open | |

## ST1 · The storage kit, lifted from S3; Local's gaps recorded

**Spec.** storage 9, 11 step 2.
**Start here.** `tests/Suites/Storage/Koan.Storage.Connector.S3.Tests/Conformance/S3ProviderConformanceSpecs.cs`
(20 specs, its fixture hooks `BackendOptions`, `CreateBareHttpClient`, `MoveClockPast`).
**Deliver.** `tests/Suites/Storage/Koan.Storage.TestKit` with `StorageProviderConformance`: the provider-generic
specs (round trip, unknown-length stream, odd keys, head, range, not found, list, delete, exists, copy) driven
through the layer on a real `AddKoan()` host; the S3-only specs (bucket creation, `BucketPrefix`, presign, wrong
credentials) stay in the S3 project until their card. S3's oracle and emulator classes derive the kit.
**Move.** The lifted specs out of `S3ProviderConformanceSpecs`.
**Record, do not commit.** A scratch derivation on Local runs the kit; every failure goes into the ledger as a
gap with its mandate. Local derives the kit in ST6, when it passes.
**Proof.** S3 oracle suite green (same count); the AWS emulator suite on Docker; Local's gap list in the ledger.
**Not here.** Mandate specs that do not exist yet (they arrive with the card that delivers the mandate).

## ST2 · The contract: `IBlobStore`, `IRangedRead`, capabilities bound

**Spec.** storage 2, 4; core 4; tool T6, T7.
**Start here.** `src/Koan.Storage/Abstractions/Contracts/` (8 files), `StorageCaps.cs`, `SS` (flag-and-cast checks
at `:100, :149, :182, :220, :226, :243, :250`), `StorageRoutingPlan.cs:368`, `StorageProviderCatalog.cs`.
**Deliver.** `IBlobStore` (renamed from `IStorageProvider`): `Write`, `OpenRead`, `Head` (mandatory), `Delete`,
`CreateContainer`. `IRangedRead` (from `OpenReadRange`). `IServerSideCopy`, `IListOperations`, `IPresignOperations`
kept; `IPresignOperations` gains `MinExpiry` and `MaxExpiry`. The route holds a `CapabilityBinding`; the service asks
it (a null test) and never casts. `Exists` is answered by the layer from `Head` (T6). A missing native operation
(list, presign) fails with a correction naming the profiles that have it; `TryPresignRead` returns null.
**Move.** Local, S3 and Replicated onto the contract with no change of behaviour (string keys still; ST3 changes
them). The fakes that implement the contract in other suites (AI unit switchboard, Tenancy) follow, by ruling.
**Delete.** `StorageCaps`, `IStatOperations`, `IStorageProvider.Exists` and its three implementations,
`IDescribesCapabilities` on storage, `Describe` on the three providers.
**Proof.** Build; Storage core, Local, S3 oracle suites; AI unit; Tenancy; Media web.
**Not here.** The fallback for a hidden `IRangedRead` (ST4 delivers T1, which it needs).

## ST3 · Layer values and meanings: `ObjectKey`, `ContainerName`, not found, range

**Spec.** storage 3 (Key grammar, Not found, List prefix, Range meaning), 5 (T2, T3, T5), core 5.7, 5.8.
**Start here.** `L:130-150` (`SanitizeKey`), `S3:580-599` (`ResolveBucket`), `R:595-611` (`IsNotFound`),
`L:68-86` and `S3:109-176` (range checks), `StorageIdentityPlan.cs`.
**Deliver.** `ObjectKey` and `ContainerName`, constructible only by the layer: the key grammar once (separators,
no leading `/`, no empty, `.` or `..` segment, no control character) plus the store's forbidden characters as
profile data; container grammar as profile data (S3: 3 to 63, lowercase, digits, hyphen), with the host particle
when the profile declares a shared namespace. The layer wraps each store call and classifies through the store's
`FailureMap`: not found is `AdapterFailureKind.NotFound`, `Head` null, `Delete` false, a missing container the same
as a missing object. `StorageFailureKind.RangeNotSatisfiable` over core's kinds. The layer applies the range meaning
(inclusive, clamp, past the end fails, empty object is empty); the store returns bytes and length. Listing prefix is
ordinal.
**Move.** Every store member to take `ContainerName` and `ObjectKey`. `MediaRefSource.cs:91` catches the kind, not
`FileNotFoundException`, by ruling.
**Delete.** `SanitizeKey`, `ResolveBucket`'s request-time prefix and write-back, `IsNotFound`, the per-store range
checks.
**Proof.** Kit specs `KeyGrammar`, `NotFoundMeaning`, `ListPrefix`, `RangeMeaning` (new or lifted) on S3 oracle;
Storage core, Local, Media web, Tenancy suites.

## ST4 · `BlobStreams` (T1)

**Spec.** storage 5 (T1, T4).
**Start here.** `SS:23-120` (`Put` buffering), `S3:178-327` (pipe producer and `S3PipeReadStream`), `L:68-86` and
`:208-218` (range slice), `R:530-567` (pull-through buffering).
**Deliver.** `BlobStreams` in the layer: bounded buffering for a non-seekable input (memory up to a bound, then a
temp file on `LocalRoute` under `.koan/storage-temp`), a callback-to-stream bridge, a range slice over a plain
stream. `Put` hashes while it buffers. A hidden `IRangedRead` falls back to the slice.
**Move.** `Put`, S3's `GetObject` callback, Local's range read, Replicated's pull-through onto it.
**Delete.** S3's pipe producer and `S3PipeReadStream`; Local's `CopyRange`; the whole-object memory buffer in `Put`.
**Proof.** Kit fallback spec (`IRangedRead` hidden: same bytes, same meaning); the unknown-length stream spec;
Storage core, Local, S3 oracle. **Merge point** after this card.

## ST5 · Providers as nodes; provisioning step P1

**Spec.** storage 7, 8; core 5.2, 5.3, 7, 9.
**Start here.** `StorageModule.cs`, `StorageRoutingPlan.cs`, `S3:416-471` (bucket memo and `AutoCreateBuckets`),
`src/Koan.Redis/RedisAdapter.cs:65` (the node reference).
**Deliver.** Each store declares a node (`storage:local`, `storage:s3`): profile, failure map, probe where it has
something to reach; required when a profile elects it. Step P1: per container on first use, `CreateContainer` through
`ProvisioningGate`, verdict held in a `BoundedMemo` on the node's slot, a failed verdict not kept. The kit derives
`AdapterConformance`, so `ProbeContract`, `SecretRedaction` and `HostClock` run on each store.
**Delete.** S3's `_ensuredBuckets` and `AutoCreateBuckets`.
**Proof.** Core conformance on S3 (oracle) and Local; a missing bucket is created in Development and refused in
Production without consent; Storage core, S3 oracle, Local; `Koan.Core.Tests` only if a core change was ruled.

## ST6 · Local rebuilt

**Spec.** storage 2 (Local row), 3 (Content type and ETag, Atomic overwrite, Identity), 7 (Local column).
**Start here.** `L` after ST2 to ST5.
**Deliver.** The content-type sidecar per object at `<base>/.koan-meta/<container>/<shard>/<key>` (ruling Q11 (b):
the shard layout stays exactly as it is), skipped by listing; ETag from ticks and length; temp file and
`File.Move` commit kept; shard walk kept. Local derives the kit once, in its own test project.
**Delete.** Whatever of `GetContainerPath` and the range code ST3 and ST4 left.
**Proof.** Kit on Local, all green, with `ContentTypeRoundTrip`, `AtomicOverwrite`, `ContainerIndependence` (new);
Local suite; lines before and after.

## ST6a · Keys are lower case on every store (owner decision, 2026-12-03)

**Spec.** storage 3 (Key grammar row, amended in this card's commit as "owner decision"), T2.
**Start here.** `StorageNames` (`Key`, `StorageNameRules.Casing`), `StorageService` (where keys and listing prefixes are
built), `S3StorageOptions`, the kit's case specs (`ListPrefix_is_ordinal_and_case_sensitive`, the odd-keys round trip).
**Deliver.**
- `StorageNames.Keys.Casing` defaults to `Lower`; `Key` applies it (invariant culture), and the layer applies the same
  casing to a listing prefix, so a store never sees a key in another case and has no case logic of its own. The layer
  assumes no store's casing: it reads the declaration.
- Local: fixed at `Lower`. S3 (and any network store): `Lower` by default, with one option on the S3 options,
  `KeyCasing` (`Lower` | `AsGiven`), bound from configuration and read once into the store's `StorageNames`, for a
  bucket that already holds mixed-case objects Koan did not write. No other switch. Containers keep each store's rule.
- The name as the caller gave it is carried as object metadata where the store has a place for it (S3 user metadata
  here; Local's instance record in ST6b), never used for lookup.
**Proof.** Kit on every store (new): two keys differing only in case address one object, and listings return the
lower-case key; the kit's case-sensitive prefix spec asserts against the key as the store's names build it; one S3
spec proves `AsGiven` keeps them distinct. Storage core, Local, S3 oracle, AWS emulator, AI unit, Tenancy, Media web.
**App-visible.** Keys are case-insensitive by default on every store; an existing mixed-case S3 bucket needs
`KeyCasing = AsGiven`. In the ledger and the family docs.

## ST6b · Local content-addressed (owner decision, 2026-12-03)

**Spec.** storage 2 (Local row), 3, 7 (Local column), as amended in this card's commit ("owner decision"); rulings
L1 to L8 and the owner's key-case decision (which replaced ruling L2b). Replaces ruling Q11 (b): the shard layout and the `.koan-meta` sidecars go.
**Start here.** `L` after ST6; `BlobStreams` and `StorageService.Put` (the layer's hashing); `IBlobStore.Write`.
**Deliver.**
- Layout, inside Local only: `<base>/<container>/blobs/<h0h1>/<h2h3>/<sha256><.ext>` (the bytes, once per container),
  beside it `<sha256>.koan.json` (length, content type, extension, instance count), and
  `<base>/<container>/names/<key>.koan.json` (one instance per key: the exact key, the hash, the content type written,
  the last change). Temporary files under `<base>/<container>/tmp/`, committed with core's `LocalRoute.Replace`.
- One hashing owner (L1): `HashedContent` (`Koan.Storage.Streams`), a read-only stream that hashes as it is read and
  exposes SHA-256 and length only once read to its end (earlier, it throws). `IBlobStore.Write` takes `HashedContent`;
  the layer's separate seekable pass goes. Every store and test fake takes the parameter mechanically.
- Write: drain into a temp file; the blob exists, discard the temp, else rename it into place and write its
  `.koan.json`; then commit the instance. Overwriting a key releases its old blob. Lookup by hash is the exact name
  `<sha256>.koan.json`, never a scan. The extension is the first writer's (L8: after the last `.` of the key's last
  segment, lowercased, `[a-z0-9]{1,16}`, else none).
- Bytes shared within one container only; two keys with the same bytes are two instances. Copy within a container is
  a new instance on the same blob; across containers it copies the bytes (L6).
- Delete removes the instance and decrements the count under an in-process lock striped by (container, hash); the
  last instance removes the blob and its `.koan.json`. `names/` is the truth; the count is a cache of it (L4).
- Sweep: once as a step when the node comes up, then on one `AdapterWorker` every `SweepInterval` (1 h) on the host
  clock; recomputes counts from `names/`; removes a blob with no instance older than `SweepGrace` (10 min); removes an
  instance whose blob is missing, logs it once with container and key, and shows the node Degraded with that reason
  until a clean sweep (L5).
- Head from the instance and `.koan.json` without opening the blob; ETag is `"<sha256>"`; LastModified the instance's
  commit time (L7). Listing walks `names/` (prefix = directory walk) and is Local's `ITypedListing`. Ranges read the blob.
- Case: Local's keys are lower case by ST6a (`Keys.Casing = Lower`, fixed). The instance record keeps the name as the
  caller gave it as metadata (what the catalogue shows), never used for lookup.
- Names (L2): Local's `StorageNames` refuse a key with any segment ending in `.koan.json` (it sees lower case only), as
  data with the smallest addition to `StorageNameRules`.
- No migration from the shard layout (greenfield); app-visible in the ledger. Several processes on one base directory
  stay unsupported. Local references no data module.
**Delete.** The shard function and its inverse, the `.koan-meta` sidecars, the layer's seekable hashing pass.
**Proof.** The kit unchanged and green on Local; Local specs (new): dedup within a container, no sharing across
containers, overwrite releases the old blob, last-instance removal, the sweep repairing both crash shapes, a count
corrected by the sweep, concurrent writes of the same bytes under two keys; S3 oracle and emulator (the
`HashedContent` parameter); Storage core; AI unit, Tenancy, Media web (fakes); lines before and after. Split if it
passes about 25 files.

## ST7 · S3 rebuilt

**Spec.** storage 2 (S3 row), 4 (`IPresignOperations` limits), 7 (S3 column); core 5.4, 5.5, 5.6.
**Start here.** `S3` after ST2 to ST5; `S3DiagnosticHandler` (`S3:751-889`); `BuildClient` (`S3:504-565`);
`PresignViaMoss` (`S3:649-724`); `S3StorageOptions.cs`.
**Deliver.** The MinIO client held by a `RouteHolder` and built on `AdapterHttp`'s handler; the HTTP range read and
the Moss presign call on the node's bound `AdapterNode.Http` (declared through `AdapterProfile.Http`, `bbda5c269`;
the adapter builds no `AdapterHttp` of its own; never captured, `RetryScope.Never` for the presign POST); credential through
`CredentialResolver` as a `Secret`; the SDK's not-found types as `FailureMap` entries; presign bounds as
`MinExpiry`/`MaxExpiry`. Route from `ServiceDiscoveryAdapterBase` and the existing `Shared/Aws` adoption, unchanged.
**Delete.** `S3DiagnosticHandler` and `PrefixedReadStream`; the two raw `HttpClient`s; `ResolveEndpoint`;
`PresignSeconds`; `ReplicaSet`.
**Proof.** Kit on the S3 oracle (all green, presign capability specs included); `SecretRedaction`; the AWS emulator
suite on Docker (lane prefix); S3 module report spec; lines before and after.

## ST8 · Replicated as a node over two nodes, on the worker

**Spec.** storage 2 (Replicated row), 3 (Identity, Content type), 7 (Replicated column), 9 (Replicated); core 5.2,
5.9; register R18, R28.
**Start here.** `R` (sync loop `:309-378`, initialize `:60, :471`, dispose `:615`, manifest `:25`, eviction `:455`),
`StorageManifest.cs`, `SyncJournal.cs`, `StorageRoutingPlan.cs:316-400`.
**Deliver.** Replicated declares a node per replicated profile with two dependencies (its cache and durable nodes).
Manifest and journal keyed by `(container, key)`, at `LocalRoute.Of(configured, "storage-replica/<profile>")`,
loaded by a provision step before the node is ready. The sync loop on `AdapterWorker` with a `RetrySchedule`
(backoff, attempt limit); "behind by n" degrades the node. The durable copy keeps the content type; `Delete`
reports what it removed.
**Delete.** `BackgroundSyncLoop`, `RequeueEntries`, the blocking dispose, `IsNotFound` (if ST3 left it),
`ConflictResolution.cs`, `StorageEvent.cs`.
**Proof.** The kit over Local + Local (a second Local store as the durable tier); `ReplicaConvergence` (new): after
the worker drains, the durable tier holds every write and no delete; Storage core suite; lines before and after.
**Merge point** after this card.

## ST9 · The Entity catalogue of instances (owner decision, 2026-12-03)

**Do not start without telling the consultant:** it touches the data pillar and needs the data lane's D3 closed.
**Spec.** storage section 13 (added with this card).
**Rules.**
- A store's own records are always the truth (Local: `names/` and the `.koan.json` files); the store works with no
  data module referenced, and removing the data reference changes nothing in it.
- When `Koan.Data` is active with an adapter, the storage layer (never an adapter) contributes an Entity catalogue of
  instances: a rebuildable view the layer keeps in step on every write and delete. The contribution is active only
  when the data module is.
- A catalogue missing, empty or belonging to another adapter is rebuilt by listing the store in the background; until
  it completes, queries are answered from the store, then from the catalogue. The state shows on the storage node with
  a reason; nothing stops the host. One behaviour, no mode switch, no migration.
- A rebuild by scanning needs `IListOperations`. A store without it gets a forward-only catalogue (kept from the writes
  and deletes through the layer), and its node says so with a reason; nothing fails.
- Content hash: the layer hashes what it streams on write (`HashedContent`, ST6b), so every object written through it
  has one. A store that can state an object's content hash itself declares it by an interface (`IContentHashes`, name
  to be confirmed in the card); an S3 ETag is never read as one. Without it, an object found by scanning has no hash
  until read.
- Deduplication of bytes stays a store's own mechanics; the layer never assumes it. A later "same bytes already here"
  on a network store goes through `IServerSideCopy` where the store has it and is skipped where it does not.
- No capability enum, token or name check comes back for any of this.
- The catalogue is the composition source (b) for an application's listing content type (storage 3), between a
  store's `ITypedListing` and Head per object: an app that wants content type across many objects is what it is for.
**Answers (accepted by the consultant, 2026-12-03).**
1. *The catalogue.* One framework-owned Entity, `StoredInstance : Entity` (`internal sealed`, `[FrameworkEntity]`,
   `IAmbientExempt`), one row per object a store holds, its id from `(store, container, physical key)`: store (the node
   id), container and key (physical), size, content type, content hash (nullable), ETag, last change. A plain Entity,
   never a `StorageEntity`, so `StorageBlobGcContributor` never deletes a blob for a catalogue row. A `StoredContainer`
   row per `(store, container)` holds its state: `Current`, `Rebuilding` or `ForwardOnly`, and the store it was built
   from.
2. *Overlap with the media Entities.* None folded. `StorageEntity`, `MediaEntity` and `MediaDerivation` stay the
   application's (and media's) business rows, with logical keys, tags and relationships; deduplication stays the
   store's mechanics and media's own rule.
3. *What an app may query.* Nothing on the Entity in ST9. The catalogue is written in `StorageService`, beneath
   `ScopedStorageService`, with physical keys at host level; an application reaches it only through
   `IStorageService.ListObjects`, which is already scoped: a complete listing takes content type from it, and
   `StorageObjectInfo` gains `ContentHash` (null when unknown). Tags and owner are the application's rows.
4. *The view over a listing store (S3, Local, Replicated).* A container whose state row is missing, whose rows are
   empty, or whose row names another store is rebuilt in the background on its first listing (`CatalogueSync`, an
   `AdapterWorker`), lazily per container since no store enumerates containers. Until it is `Current` the store answers
   every listing; once it is, the catalogue does. Every write, delete and transfer through the layer keeps the rows in
   step after the store succeeded; a catalogue write that fails is logged and returns the container to `Rebuilding`,
   never failing the blob operation. Recorded limit: a change made to a store outside the layer is not seen until its
   container is rebuilt (the store is the truth, the catalogue a rebuildable view).
5. *Hashes.* A store that can state an object's hash declares `IContentHashes`, asked once per object during a
   rebuild: Local does (its record holds the SHA-256); S3 does not, and an ETag is never read as one. An object found
   by scanning a store without it has no hash until it is written again through the layer.
6. *A store without `IListOperations`.* `ForwardOnly`: rows come from the layer's writes and deletes; a listing still
   refuses, as the catalogue is not complete.
7. *Active only when data is.* Decided by the graph, not by a composition check: the catalogue declares an optional
   dependency on data's default source node, by capability. When data elects nothing, there is no catalogue and the
   store answers everything; when data's node comes up later, the lazy rebuild starts. No cross-pillar construction.
8. *State on the store's node.* While a container rebuilds the store answers every listing, so nothing is degraded:
   the node is Ready with a message ("catalogue rebuilding for <container>; listings come from the store").
   `ForwardOnly` is Ready with its message. No new core reason.
9. *Replicated.* One store to the layer, catalogued as `storage:replicated:<profile>`; its manifest stays, since a
   store's own records stand without data.
