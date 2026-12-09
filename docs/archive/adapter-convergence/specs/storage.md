---
type: GUIDE
domain: storage
title: "Layer spec: storage"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: proposal under ARCH-0151 and the core spec; nothing is implemented; facts cite the storage, cache and
    messaging inventory (SCM), the infra core-needs brief (S) and source
---

# Layer spec: storage

Method: [README](README.md). Parent: [core](core.md). Evidence:
[SCM](../inventory/storage-cache-messaging.md), [S](../inventory/core-needs-infra.md), `raw/storage-*.md`.
`SS` = `src/Koan.Storage/StorageService.cs`; `L` = `src/Connectors/Storage/Local/LocalStorageProvider.cs`;
`S3` = `src/Connectors/Storage/S3/S3StorageProvider.cs`; `R` = `src/Koan.Storage/Replication/ReplicatedStorageProvider.cs`.

## 1. Scope and chain

core → storage → Local, S3, Replicated. The layer is `Koan.Storage` (2,609 lines outside `Replication/`). It already
owns the operation: `StorageService` hashes while streaming, falls back on `Head`, and copies across profiles
(SCM "Layer today"). Replicated is a provider that sits on two provider nodes (core 5.2); it is built by the
layer (`StorageRoutingPlan.cs:361`) and owes the same specs as any provider.

## 2. What an adapter is, after

```csharp
sealed class S3BlobStore : IBlobStore,                     // (new name for IStorageProvider) five members
    IRangedRead, IServerSideCopy, IListOperations, IPresignOperations   // capabilities; limits as members
{
    // from core: Profile (key and container grammar, timeouts), Probe, FailureMap;
    // presign bounds are members of IPresignOperations (MinExpiry, MaxExpiry), section 4
    Task Write(ContainerName c, ObjectKey k, Stream content, string? contentType, CancellationToken ct);
    Task<Stream> OpenRead(ContainerName c, ObjectKey k, CancellationToken ct);  // missing -> NotFound kind
    Task<ObjectStat?> Head(ContainerName c, ObjectKey k, CancellationToken ct); // missing -> null
    Task<bool> Delete(ContainerName c, ObjectKey k, CancellationToken ct);      // missing -> false
    Task CreateContainer(ContainerName c, CancellationToken ct);                // called by the provision step only
}
```

`ContainerName` and `ObjectKey` (new) are values only the layer constructs (core 5.7). `Exists` leaves the
contract: the layer answers it from `Head` (three copies, SCM Matrix S1).

| Adapter | Keeps (SCM "Irreducible") | Lines today → kept |
|---|---|---|
| **Local** | Owner decision (2026-12-03, card ST6b; replaces the shard layout and its content-type sidecar): content-addressed within a container, `blobs/<h0h1>/<h2h3>/<sha256>[.ext]` with `<sha256>.koan.json` (length, first writer's content type and extension, instance count), one instance per key at `names/<key>.koan.json` (key, key as given, hash, length, content type, last change); `names/` the truth, the count a cache; every file committed from `tmp/` with core's `LocalRoute.Replace`; in-process locks striped by (container, key) and (container, hash); the sweep (step and `AdapterWorker`); ETag the content hash | 316 → 659 (258 before ST6b) |
| **S3** | MinIO calls (`S3:83, 340, 368, 393, 460`); SDK presign and the Moss presign contract (`S3:606-723`); HTTP `Range` request on `AdapterHttp` (`S3:109-151`); SDK not-found types as `FailureMap`; folder-marker rule (`S3:492`); emulator file layout (`S3EmulatorAdoption.cs:43-50`) | 1,214 → 531 (ST7) |
| **Replicated** | tier policy: write-through, read fall-through, pull-through; LRU watermark eviction (`R:423-467`); manifest and journal records | 1,082 → 863 (ST8) |

Removed from S3: diagnostic handler (139, core 5.5), pipe reader (150, tool T1), client build (80, core 5.4), bucket
memo (56, step P1), bucket name (20, core 5.7), endpoint parse (12, core 5.4), presign expiry checks (17, profile).
Removed from Local: key sanitising (20, T2), containment (27, `LocalRoute`), range slice (18, T1), `Exists`.

## 3. Mandates

Members: the five above. Behaviours, each settling a row of SCM "Same question, different meaning":

| Mandate | Rule | Changes | Proved by |
|---|---|---|---|
| Key grammar | The layer builds `ObjectKey` once: `/` separators, no leading `/`, no empty, `.` or `..` segment, no control character; the profile adds forbidden characters (Local: invalid file-name set). A key one store refuses is refused before any store sees it. Owner decision (2026-12-03): keys are lower case by default on every store (`StorageNames.Keys.Casing`, applied by the layer to keys and listing prefixes); a store declares otherwise as data (S3 `KeyCasing = AsGiven`); the name as given travels as metadata where the store has a place, never for lookup. | S3 (keys passed raw, `S3:85`); Local loses its copy (`L:144-164`) | `KeyGrammar` (new) |
| Not found | `OpenRead` and `OpenReadRange` fail with core `NotFound`; `Head` returns null; `Delete` returns false; a missing container means the same as a missing object. Classified by `FailureMap`, never by text. | Local (native `FileNotFoundException`, `L:69`); S3 (BCL mapping, `S3:133`); Replicated (message match, `R:595-611`; `Delete` always true, `R:211`) | `NotFoundMeaning` (new; from S3's `Reads_of_a_missing_object_*`, `Head_reports_a_missing_*`, `Delete_reports_*`) |
| Content type and ETag | `Head` returns the content type `Write` received, and an ETag that changes when the bytes change. Two surfaces (rulings Q15 and the owner's refinement): a store's listing (`IListOperations`, `ListedBlob`) states key, length, last change and entity tag only; the application's listing (`IStorageService.ListObjects`, `StorageObjectInfo`) keeps the content type, composed by the layer in one place from a store's `ITypedListing`, else the Entity catalogue (ST9), else `Head` per item asked lazily with bounded parallelism; `StorageListing.Fast` skips the composition and leaves it null. | Local (drops it, `L:43, :115`; keeps it in a sidecar file, its own spelling of object metadata); Replicated (drops it on the durable copy, `R:396, :541`) | `ContentTypeRoundTrip` (new) |
| List prefix | Cased as the store's keys are (lower case by default, owner decision), then matched ordinally. | Local (ignore-case, `L:198`) | `ListPrefix` (from S3's `ListObjects_returns_exactly_the_prefix_*`) |
| Range meaning | Inclusive; `to` clamps to the last byte; a range past the end fails with `RangeNotSatisfiable` (storage kind over core 5.8); any range of an empty object is empty. The layer checks arguments and applies the meaning; the adapter returns bytes and length. | Local (throws on an empty file, `L:80-81`); S3's extra HEAD on 416 moves to the layer (`S3:153-154`) | `RangeMeaning` (from S3's three `OpenReadRange_*` specs) |
| Atomic overwrite | A reader sees the old object or the new one, never part of either. | none (Local temp-rename, S3 single `PutObject`) | `AtomicOverwrite` (new) |
| Identity | An object is `(container, key)` everywhere, including Replicated's manifest. | Replicated (manifest keyed by key, `R:25`; eviction uses the constructor container, `R:455`) | `ContainerIndependence` (new) |

## 4. Capabilities

`StorageCaps` goes (core 4). `SequentialRead` is the mandatory `OpenRead` and becomes nothing; `Seek` becomes
`IRangedRead`.

| Interface | Kind | Limit members | Fallback | Has it |
|---|---|---|---|---|
| `IRangedRead` (new; from `OpenReadRange`) | mechanism | — | the layer opens the stream, skips `from`, and limits the length (tool T1) | Local, S3; Replicated when its cache tier has it |
| `IServerSideCopy` (exists) | mechanism | — | stream copy through `Put` (exists, `SS:209-214`) | Local, S3 |
| `IListOperations` (exists) | native operation (core 4) | — | none can stand in; the call fails with a correction naming the profile | Local, S3, Replicated |
| `IPresignOperations` (exists) | native operation (core 4) | `MinExpiry`, `MaxExpiry` (S3: 1 s, 7 d, `S3StorageConstants.cs:35-36`) | none; `TryPresignRead` returns null | S3 |
| `IStatOperations` | — | — | becomes the mandatory `Head` | all three |

The layer asks `CapabilityBinding` (core 4); the flag-and-cast checks go (`SS:100, 149, 182, 220, 226, 243, 250`).

## 5. Tools

| Tool | Replaces | Adapter still supplies |
|---|---|---|
| T1 `BlobStreams` (new; from `SS:23-95`) — bounded buffering for a non-seekable input (memory up to a bound, then a `LocalRoute` temp file), a callback-to-stream bridge, a range slice over a plain stream | S3 pipe producer (`S3:178-327`, 150); Local range slice (`L:73-91`, 18); Replicated pull-through buffering whole object (`R:530-567`, 38); `Put` buffering to memory (`SS:74-95`) | the native stream or callback |
| T2 `ObjectKey` builder (new; from `L:144-164`) | Local sanitising (20); S3 has none | forbidden characters as profile data |
| T3 Container names (over core 5.7) | S3 `prefix-container` from `AppHost` at request time (`S3:580-599`, 20); Local raw container (`L:131`) | bucket grammar as profile data (S3: 3–63, lowercase, digits, hyphen) |
| T4 Content hash on write: `HashedContent` (ruling L1), the content `IBlobStore.Write` takes; the store's one read is the layer's SHA-256 and length, so the layer's seekable pass and its buffering of a non-seekable input go | the layer's separate hashing pass (`SS:28-52`) and `Put` buffering | — |
| T5 Range meaning (new, `RangeMeaning` above) | Local `:73-91` checks, S3 `:109-176` status switch less its HTTP spelling | bytes and length |
| T6 `Exists` from `Head`; `Head` fallback (exists, `SS:146-172`) | three `Exists` members (`L:101`, `S3:354`, `R:216-277`) | — |
| T7 Transfer (exists, `SS:174-215`) | — | `IServerSideCopy.Copy` |

## 6. Contribution points

| Point | Receives | Answered by |
|---|---|---|
| Key scope particles (exists: `StorageIdentityPlan`, `StorageKeyParticleFormatter.cs:21`) | entity type, scope values | tenancy and partition modules |
| Container name particle | host identity | the layer, when the profile declares a namespace shared between hosts (S3); not Local |

## 7. Initialization steps

| Tier | Local | S3 | Replicated |
|---|---|---|---|
| Compose | `LocalRoute` (core 5.4), default `.koan/storage` | route via `ServiceDiscoveryAdapterBase` and `Shared/Aws` adoption; credential (core 5.6) | dependencies: cache node and durable node (core 5.2); manifest and journal paths on `LocalRoute` |
| Reach | none: Local reaches no network and has no probe (ruling Q13) | `ListBuckets` limit 1 | both dependencies ready |
| Validate | base directory writable, a step on the node (ruling Q13) | — | — |
| Provision | the sweep (ruling L5), a step when the node comes up and on every recheck its `AdapterWorker` asks for each `SweepInterval`; an object found without its bytes is removed and shows the node Degraded until a sweep finds none. A container is a directory under the application's own route, created with its first object; it does not pass the gate (ruling Q3) | P1, per container on first write, in the layer through `IContainerProvisioning`: `CreateContainer` through core's provisioning gate, verdict held in core's memo; a failed verdict is not kept; Production consent `Koan:Storage:Providers:S3:AllowProductionProvisioning` (replaces `AutoCreateBuckets` and the bucket memo, `S3:416-471`) | load manifest and journal before the node is ready (replaces fire-and-forget `Initialize`, `R:60`) |
| Verify | — | — | — |

Replicated's sync loop runs on core's `AdapterWorker` and `RetrySchedule` (core 5.9): drain the journal, retry a
failed entry with backoff and an attempt limit, report "behind by n" as degraded on its node. This replaces the
5 s loop with no limit (`R:337-378`), the 3 s blocking dispose (`R:615`) and the journal truncation race
(`R:372, :377`).

## 8. Catalog slot

On the provider node: the container verdict memo (P1). On the profile route (exists, `StorageRoute`): the bound
capabilities. Nothing on entities beyond `StorageEntity` (exists).

## 9. Specs

- **Kit:** `StorageProviderConformance` (new), lifted from `S3ProviderConformanceSpecs`
  (`tests/Suites/Storage/Koan.Storage.Connector.S3.Tests/Conformance/S3ProviderConformanceSpecs.cs`, 20 specs) into a
  storage test kit. Today only S3 runs it; Local and Replicated run none (SCM "Spec adoption").
- **Mandate specs, every provider:** `KeyGrammar`, `NotFoundMeaning`, `ContentTypeRoundTrip`, `ListPrefix`,
  `RangeMeaning`, `AtomicOverwrite`, `ContainerIndependence`; plus core's `ProbeContract`, `SecretRedaction` (S3),
  `NameLimits`.
- **Capability specs:** `IPresignOperations` (S3's three presign specs: usable, tamper-evident, expiry honoured);
  `IListOperations` (pages, directory markers skipped).
- **Fallback specs:** `IRangedRead` and `IServerSideCopy` hidden on Local and S3: same bytes, same meaning.
- **Replicated:** the whole kit over Local + Local, and `ReplicaConvergence` (new): after the worker drains, the
  durable tier holds every write and no delete.

## 10. Removed

`StorageCaps`; `IStorageProvider.Exists`; `IStatOperations` as a separate interface; `S3DiagnosticHandler`; S3's
`PrefixedReadStream` and pipe producer; S3 options `AutoCreateBuckets`, `BucketPrefix` write-back and the unread
`ReplicaSet` (`S3StorageOptions.cs:49`); Local `SanitizeKey`, `GetPath` containment, `GetContainerPath`; Replicated
`IsNotFound`, its own sync loop and requeue, `ConflictResolutionPolicy` and `StorageEvent` (unreferenced,
`ConflictResolution.cs:6`, `StorageEvent.cs:6`).

## 11. Order of work

1. Core steps 1–4 (`BoundedMemo`, failure kinds, `AdapterHttp`, `LocalRoute`).
2. Lift the S3 conformance specs into the storage kit; run them on Local to record today's gaps.
3. `ObjectKey`, `ContainerName`, the mandates and T1/T5; `CapabilityBinding` replaces `StorageCaps`.
4. **Local** and **S3** prove the layer: one path store, one HTTP store, and every capability between them.
5. Replicated on core's worker and retry schedule, as a node over two nodes.

## 12. Open questions

None. Local's layout (section 2, owner decision) and the native-operation kind for listing and presigning are decided
(sections 3 and 4).

## 13. Entity catalogue of instances (owner decision, 2026-12-03; card ST9)

A store's own records are the truth and need no data module. When `Koan.Data` is active with an adapter, the storage
layer contributes an Entity catalogue of instances, a rebuildable view kept in step on every write and delete, rebuilt
in the background from the store's listing when it is missing, empty or another adapter's (queries answered from the
store until it completes), forward-only for a store without `IListOperations`. Hashes come from the layer's
`HashedContent` on write, or from a store that declares them by an interface; deduplication stays a store's
mechanics. The state shows on the storage node; nothing stops the host. The card's answers (ST9, accepted
2026-12-03) settle the Entity, the scope, the listing view, hashes, activation through the graph and node state.
