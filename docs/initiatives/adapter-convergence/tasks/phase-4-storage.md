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
| ST7 | S3 rebuilt | ~18 | |
| ST8 | Replicated as a node over two nodes, on the worker | ~16 | after ST8 |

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
