---
type: GUIDE
domain: storage
title: "Adapter convergence: storage lane ledger"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: draft
  scope: the storage lane's record on branch adapter/storage; the consultant folds it into LEDGER.md at each merge point
---

# Storage lane ledger

Cards: [phase-4-storage.md](tasks/phase-4-storage.md). Branch `adapter/storage`, cut from `2f3a1b451`.

## RESUME HERE

> **Next task:** none; the lane is closed (ST9 was its last card)
> **State:** ST1 to ST9 merged (`b6de176e6`); open rows RS5 (Koan.Testing image tag), RS7 (KV3a) and RS8 (D5) belong
> to other owners

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| ST1 | The storage kit, lifted from S3; Local's gaps recorded | Done | see entry | build, S3 oracle 118/118 (count unchanged), AWS emulator on Docker, Local scratch run (5 gaps recorded), forge docker-free, docs-lint |
| ST2 | The contract: `IBlobStore`, `IRangedRead`, capabilities bound | Done | see entry | build, Storage core, Local, S3 oracle, AWS emulator, AI unit, Tenancy, Media web, forge docker-free, docs-lint |
| ST3 | Layer values and meanings: `ObjectKey`, `ContainerName`, not found, range | Done | see entry | rebase, build, Storage core, Local, S3 oracle, AWS emulator, AI unit, Tenancy, Media web, Local scratch kit (31/33), forge docker-free, docs-lint |
| ST4 | `BlobStreams` (T1) | Done | see entry | build, Storage core, Local, S3 oracle (fallback on a ranges-hidden store), AWS emulator, AI unit, Tenancy, Media web, forge docker-free, docs-lint |
| ST5 | Providers as nodes; provisioning step P1 | Done | see entry | build, Storage core, Local (with core conformance), S3 oracle (with core conformance and P1), AWS emulator, AI unit, Tenancy, Media web, forge docker-free, docs-lint |
| ST6 | Local rebuilt | Done | see entry | build, Storage core, Local (kit, 78), S3 oracle (146), AWS emulator, AI unit, Tenancy, Media web, Core, forge docker-free, docs-lint |
| ST6a | Keys are lower case on every store | Done | see entry | build, Storage core (53), Local (79), S3 oracle (149), AWS emulator (61), AI unit, Tenancy, Media web, forge docker-free, docs-lint |
| ST6b1 | `HashedContent`: one read is the write and the hash (L1) | Done | see entry | build, Storage core (74), Local (79), S3 oracle (150), AI unit, Tenancy, Media web, Media core, forge docker-free, docs-lint; AWS emulator 61/61 on the ST6b2 tree (after its image rebuilt) |
| ST6b2 | Local content-addressed | Done | see entry | build, Storage core (74), Local (97), S3 oracle (150), AWS emulator (61), AI unit, Tenancy, Media web, Media core, forge docker-free, docs-lint |
| ST7a | `AwsPrivateTrust` is a call into core's `RootTrust` | Done | see entry | S3 oracle (150), DynamoDb hermetic (46), DynamoDb on Docker (32, 4 skipped) |
| ST7 | S3 rebuilt | Done | see entry | rebase, build, Storage core (76), Local (97), S3 oracle (149), AWS emulator (60), AI unit, Tenancy, Media web, Media core, forge docker-free, docs-lint |
| ST8 | Replicated as a node over two nodes, on the worker | Done | see entry | build, Storage core (77), Local (148, with the kit over Local + Local and ReplicaConvergence), S3 oracle, AWS emulator, AI unit, Tenancy, Media web, Media core, forge docker-free, docs-lint |
| ST9 | The Entity catalogue of instances | Done | see entry | rebase onto D4d, build, Storage core, Local, Catalogue (56), S3 oracle, AWS emulator, AI unit, Tenancy, Media web, Media core, forge docker-free, docs-lint |

## Consolidation rows

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| RS1 | ST1 | `tests/Directory.Build.props:17` places every test project's `bin` and `obj` under `%TEMP%\Koan-framework\tests\<project>`, whatever the checkout, so two worktrees building the same test project share one output folder | The output root derives from the checkout (for example `$(MSBuildThisFileDirectory)` hashed into the folder name) | resolved by `b1742a308` (the output folder hashes the checkout path) |
| RS2 | ST3 | `StorageNameRules` (`src/Koan.Storage/Abstractions/Contracts/StorageNames.cs`) states a name grammar (`MinBytes`, `MaxBytes`, `Casing`, `Forbidden`, `Only`) that core's `NameGrammar` (D3a, `AdapterProfile.Names`) will also state | core `NameGrammar` | storage grammar folds into core NameGrammar when D3a lands (ruling Q4) |
| RS3 | ST5 | `ProvisioningGate.Allows(consent)` (`src/Koan.Core/Nodes/ProvisioningGate.cs`) reads the process-wide environment snapshot, so a host in a process with another host can be judged by the other's environment; storage asks `KoanEnv.Gate.Allows(ProvisioningGate.Magic(consent), environment)` instead, and relational (`RelationalDdlGate.cs:24`, `RelationalSchemaOrchestrator.cs:570`) still reads the static form | core `ProvisioningGate.Allows` takes the host's `IHostEnvironment` | resolved by consultant ruling: core-only commit (`ProvisioningGate.Allows(graph, consent)` reads the asking host's environment and `Koan:AllowMagicInProduction`), relational call sites in a separate commit, storage asks it through its graph |
| RS4 | ST6 | Four commits of a file written beside its target use `File.Move(overwrite)`, which Windows refuses while a reader holds the target: Local storage, `JsonRepository.cs:355`, `JsonIndividualFilesRepository.cs:322` (data lane, phase 3 key-value/document), `LocalFileClassificationKeyProvider.cs:158` (whoever rebuilds classification) | core `LocalRoute.Replace` (ruling Q14) | core commit sent (`1b2e70be6`); Local uses it in ST6; the other three are register rows sent to the consultant |
| RS5 | ST6b1 | A shared test image (`koan-testing/aws-emulator:lts`, built by `Koan.Testing.Containers.AwsEmulatorFixture`) carries one tag for every checkout, so a Testcontainers reaper from another lane's run can remove it from under this lane; the suite then rebuilds it from the network or fails every test in its fixture | `Koan.Testing`: build the image with a label the reaper does not collect, or tag it per checkout | open; raised to the consultant (2026-12-03) |
| RS6 | ST6b2 | A worker spec that advances a fake clock after `StartAsync` meets .NET 10's `BackgroundService` starting `ExecuteAsync` on its own thread; `LocalContentAddressedSpec` uses a bounded advance-until loop for it | `Koan.Testing`: lift the bounded advance-until loop when a second spec needs it, and check core's `AdapterWorkerSpec` drain test then | resolved by `572855e9f` (`TestClock.AdvanceUntil`, the one fake-clock helper; its users ST6b2, ST8 and ST9) |
| RS7 | ST7 | `AwsPrivateTrust` (`src/Connectors/Shared/Aws/AwsPrivateTrust.cs`) builds a socket handler for an AWS SDK client; after S3 moves to `HttpProfile.TrustedRoots` only DynamoDb (`DynamoDbHttpClientFactory.cs`) uses it, as a one-line call into core's `RootTrust` | DynamoDb takes `HttpProfile.TrustedRoots` through its profile (key-value card KV3a) | open; `AwsPrivateTrust` is deleted when KV3a lands (consultant, 2026-12-03) |
| RS8 | ST9 | The catalogue reads a container's rows whole (`StoredInstance.Query` in `StorageCatalogue.Rows` and the rebuild's stale sweep), because `QueryStream` and keyset pages refuse adapters without provider-bounded paging (InMemory, Json) | D5: InMemory and Json gain a `Scan`, then the catalogue reads through a bounded stream | resolved by D5f RS8 (see entry below) |

## Open product questions

- Local's layout: decided by the owner (2026-12-03), content-addressed per container (card ST6b); no migration from the shard layout.
- Key casing on network stores: decided by the owner (2026-12-03), lower case by default with S3 `KeyCasing = AsGiven` (card ST6a).

## Entries

### ST1 · The storage kit, lifted from S3; Local's gaps recorded — Done

**Explore.** Business intent: one statement of what every store owes, run on every store through what an
application calls. Layers: `Koan.Storage` (service, routing, scope chokepoint) over Local, S3, Replicated. Closest
pattern: `S3ProviderConformanceSpecs` (20 methods, 34 cases) held against the wire oracle and the AWS emulator.
Owner: a storage test kit (`tests/Suites/Storage/Koan.Storage.TestKit`), by ruling Q8. Failure boundary: tests only;
no production code changes. Proof: the S3 oracle count is unchanged and green; the emulator runs both classes.

**What changed.**
- `Koan.Storage.TestKit` (new, added to `Koan.sln` under the storage tests folder): `StorageProviderConformance`,
  14 spec methods (22 cases) lifted from S3: round trip, unknown-length 20 MiB stream, odd keys, head, missing head,
  the three range theories, missing reads, listing by prefix across pages, empty prefix, delete, exists, and a
  transfer within one store (the copy spec, now through `TransferToProfile`, so source and target keep one key).
  It boots a real `AddKoan()` host per spec, elects the store with one profile (`kit`), and drives
  `IStorageService`; every call runs as `StorageScope.HostScoped()`, so a tenant-segmented host (the S3 project
  references `Koan.Tenancy`) still reaches the store under the logical key. Wire hooks take a container, not a
  bucket. `NonSeekableStream` moved into the kit.
- `S3ProviderConformanceSpecs` keeps only what is S3's own: directory markers skipped by listing (split out of the
  listing spec), bucket auto-creation on and off, `BucketPrefix`, the five presign specs, refused credentials.
- `S3OracleStorageConformance` and `S3EmulatorStorageConformance` (new) derive the kit; the oracle's wire hooks moved
  there, plus `ThenETagDescribes` (an S3 entity tag is the MD5 of a single-part object).

**Public surface.** None in `src`. Test-only: `StorageProviderConformance` (`Store`, `Configure(builder)`, `Prefix`,
`Profile`, five `Then*` hooks, operation helpers).

**Local's gaps (scratch derivation, not committed; Local derives the kit in ST6).** 48 of 53 Local cases passed,
5 kit cases failed:

| Kit case | Today on Local | Mandate (card) |
|---|---|---|
| `ReadRange_of_a_zero_length_object_is_empty(null)`, `(0)` | `ArgumentOutOfRangeException` (`LocalStorageProvider.cs:75-76`) | Range meaning (ST3) |
| `Head_reports_length_content_type_etag_and_last_modified` | content type null | Content type (ST6) |
| `Transfer_within_a_store_copies_bytes_and_content_type_*` | content type null on the copy | Content type (ST6) |
| `Reads_of_a_missing_object_or_container_throw_FileNotFound` | `DirectoryNotFoundException` for a missing container or shard | Not found (ST3) |

Not yet caught by any spec, and owed by ST3: Local's prefix match ignores case (`LocalStorageProvider.cs:184`).

**Proof.**

| Check | Result |
|---|---|
| Build, S3 test project (lane `TEMP`) | 0 errors; 1 warning from the base (`EntityDescriptor.cs:106`, CS1587) |
| `Koan.Storage.Connector.S3.Tests` | 118/118 (118 at base: 34 conformance cases now 22 kit + 12 S3-only) |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 36/36 (22 kit, 12 S3-only, 2 witness) |
| Local scratch derivation | 48 passed, 5 gaps above |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0; no warning in the lane's files |

**Deviations.**
1. The copy spec now runs through `TransferToProfile`, which keeps the key, so "copy to another key in the same bucket"
   left the kit; S3's server-side copy is still proved by the oracle's journal hook.
2. The kit's specs still assert today's exception types (`FileNotFoundException`, `ArgumentOutOfRangeException`); ST3
   changes them with the mandates.
3. Lane builds set `TEMP` to a lane folder (RS1).

**Consolidation seen.** RS1.

**Seen, not done.** `S3HostFixture` says one boot is deliberate because "the framework caches per-process state
against the booted provider"; the kit boots per spec (22 boots on the oracle, 6 s total) without trouble, so that
note may be stale.

### ST2 · The contract: `IBlobStore`, `IRangedRead`, capabilities bound — Done

**Explore.** Business intent: a store claims what it can do by implementing it, and the layer reads that claim once.
Layers: contract (`Koan.Storage.Abstractions`), catalog and routing plan (compile once per host), `StorageService`
(executor), three stores. Existing contracts: `CapabilityBinding` (core, C6); `ProviderCatalog<T>`. Closest pattern:
the C6 binding as nodes use it. Owner: the catalog binds each store once; the route carries the binding; the service
asks it. Failure boundary: compile time (a store missing a member does not build) and the service's correction for a
missing native operation. Proof: the storage suites, the outside suites that hold fakes, the emulator.

**What changed.**
- `IStorageProvider` becomes `IBlobStore`: `Name`, `Placement`, `Write`, `OpenRead`, `Head` (now mandatory), `Delete`.
  `IRangedRead` carries `OpenReadRange`. `IPresignOperations` gains `MinExpiry` and `MaxExpiry`; the service refuses
  an expiry outside them (`ArgumentOutOfRangeException`) before calling the store.
- The catalog binds each store with `CapabilityBinding.Of`; `StorageRoute` carries `Binding` in place of a
  `CapabilitySet`. The service asks `Binding.Get<T>()`: ranged read, copy, list, presign. A missing list or presign
  fails with `NotSupportedException` whose message names the profiles whose store has it; `TryPresignRead` returns
  null without calling. `Exists` is `Head(...) is not null`.
- Facts list each store's capability interfaces by name (`IListOperations`, `IPresignOperations`, `IRangedRead`,
  `IServerSideCopy`) in place of the `storage.*` tokens.
- Local, S3 and Replicated implement the interfaces; Replicated binds its tiers once and reads ranges through them.
- Outside fakes (ruling Q6), mechanically: `UniversalProvidersSwitchboardSpec` (AI unit) and
  `StorageTenantIsolationSpec` (Tenancy). `SegmentationCoverageSpec` implements `IStorageService`, which keeps
  `Exists`, and needed no change.
- `specs/storage.md` section 2: presign bounds are interface members, not profile data (ruling Q5).

**Public surface.** `IBlobStore` (new name), `IRangedRead` (new), `IPresignOperations.MinExpiry` / `MaxExpiry` (new).

**Deleted.** `IStorageProvider`, `IStatOperations`, `StorageCaps`, the three `Exists` implementations, the three
`Describe` methods, the catalog's capability-alignment check (`RequireAlignment`) and its spec
(`Capability_claims_and_optional_interfaces_must_agree`): a claim is now the interface, so there is nothing to
disagree with.

**App-visible behaviour changes.**
- A store elected by a profile without `IListOperations` or `IPresignOperations` now fails those calls with
  `NotSupportedException` (was `CapabilityNotSupportedException`), naming the profiles that offer it.
- Composition facts name capability interfaces instead of `storage.*` tokens.
- A custom store is written against `IBlobStore`; there is no `Describe`, no `Exists`, and `Head` is required.

**Renames.** `IStorageProvider` → `IBlobStore`; `StorageRoute.Capabilities` → `Binding`;
`StorageProviderCandidate.Capabilities` → `Binding`.

**Proof.**

| Check | Result |
|---|---|
| Build: S3, Local, the six test projects below | 0 errors; base warning CS1587 only |
| `Koan.Storage.Core.Tests` | 29/29 (30 at base: the alignment spec is deleted) |
| `Koan.Storage.Connector.Local.Tests` | 31/31 |
| `Koan.Storage.Connector.S3.Tests` | 118/118 |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 36/36 |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 107/107 |
| `Koan.Media.Web.Tests` | 15/15 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Deviations.**
1. `CreateContainer` is not on `IBlobStore` yet: its only caller is the provision step, so it arrives with ST5.
2. `Name` and `Placement` stay on `IBlobStore` beside the four operations: the name is the identity a profile elects
   (core 2), the placement drives automatic composition.
3. Until ST4 delivers the slice, a ranged read on a store without `IRangedRead` fails with `NotSupportedException`
   (no store Koan ships lacks it).
4. 32 files, against an estimate of about 22: four documentation pages named the old types, and the outside fakes.

**Consolidation seen.** None new.

**Seen, not done.** `docs/initiatives/koan-v1/work-items/r11/R11-05-package-family-graduation.md` names
`IStorageProvider`; it is a dated work item and stays.

### ST3 · Layer values and meanings: `ObjectKey`, `ContainerName`, not found, range — Done

**Explore.** Business intent: the same name, absence and range mean the same thing whichever store a profile elects.
Layers: contract (`IBlobStore` and its capabilities), `StorageService` (the one wrapper around every store call),
three stores, the scope chokepoint above them (unchanged: it composes the physical key string the service then
names). Existing contracts: core `FailureMap`, `FailureMeaning`, `AdapterFailureException` (now carrying the family
kind, from the rebase onto `23daab7f8`); core `IdentifierComposer`. Closest pattern: `HttpProfile.Failures` and
`RedisAdapter.Failures` (a map declared once beside the adapter). Owner: the layer builds names through the elected
store's declared `StorageNames` and classifies through its declared `FailureMap`; stores throw natively. Failure
boundary: a refused name is `ArgumentException` before any store call; a classified failure leaves as
`AdapterFailureException`; an unknown one passes unchanged. Proof: kit mandate specs on the S3 oracle and emulator; the
name rules in storage core; the outside suites.

**What changed.**
- `StorageNames` (profile data on the store: `Keys`, `Containers`, `Namespace`) builds `ObjectKey` and
  `ContainerName`, both constructible only through it. The shared key grammar is written once: `/` separators, no
  leading `/`, no empty, `.` or `..` segment, no control character; `StorageNameRules` adds a store's `MinBytes`,
  `MaxBytes`, `Casing`, `Forbidden` and `Only`. A namespaced container is composed by `IdentifierComposer`
  (`<namespace>-<container>`, shortened with a hash past `MaxBytes`), then cased and checked.
- `IBlobStore` gains `Names` and `Failures` (default: the shared rules, an empty map); every member and capability takes
  `ContainerName` and `ObjectKey`; `IRangedRead.OpenReadRange` takes a resolved `from`.
- `StorageService` wraps every store call once (`Call`), classifying through the store's map. Not found:
  reads fail with `NotFound`, `Head` is null, `Delete` is false, a listing of a missing container is empty. Range
  meaning in the layer: arguments checked, the store returns bytes and length; no byte back, or the store's native
  "not satisfiable", asks `Head` once: an empty object is an empty range, any other is
  `StorageFailureKind.RangeNotSatisfiable` (new, over `InvalidRequest`).
- Local: `SanitizeKey` deleted; its forbidden characters are `StorageNames` data; its map classifies
  `FileNotFoundException` and `DirectoryNotFoundException`; a start past the end returns no bytes; prefix is ordinal.
- S3: `ResolveBucket` and its request-time write-back deleted; `Names` declares the namespace (`BucketPrefix`, else
  the application code) and the bucket grammar (3 to 63, lowercase, digits, hyphen); its map classifies the SDK's
  object- and bucket-not-found and HTTP 404 and 416; the per-store range checks, the extra `HEAD` on 416, and the
  not-found catches in read, head, delete and copy are deleted.
- Replicated: `IsNotFound` (message matching) deleted; each tier names the object through its own grammar before
  either tier is called, and a tier's absence is classified through that tier's map. Its key rules are the stricter of
  its tiers'.
- `MediaRefSource.cs:91` catches `AdapterFailureException` with `NotFound` (ruling Q6).
- Kit: `NotFoundMeaning` (replaces the `FileNotFound` spec; transfer of a missing source too), `RangeMeaning` (past the
  end, not a range, any range of an empty object), `KeyGrammar` (eight refused keys, none reaches the store),
  `ListPrefix` (ordinal, case-sensitive). `StorageNamesSpec` (new, storage core) holds the name rules.

**Public surface.** `StorageNames`, `StorageNameRules`, `StorageNameCasing`, `ObjectKey`, `ContainerName`,
`StorageFailureKind`, `StorageFailures` (new); `IBlobStore.Names`, `IBlobStore.Failures` (new); every store and
capability member's parameters (changed).

**Deleted.** Local `SanitizeKey`; S3 `ResolveBucket` and the `BucketPrefix` write-back; Replicated `IsNotFound`; the
range checks in Local and S3; the not-found catches in S3 (`Pump`, `Head`, `Delete`, `Copy`, range 404 and 416).

**App-visible behaviour changes.**
- A missing object or container fails a read with `AdapterFailureException` (`Kind` `NotFound`), on every store. It
  was `FileNotFoundException`, or `DirectoryNotFoundException` on Local for a missing container (ruling Q10).
- A range that starts past the end fails with `AdapterFailureException` (`InvalidRequest`, family kind
  `RangeNotSatisfiable`); it was `ArgumentOutOfRangeException`. A negative start or an end before the start is still
  `ArgumentOutOfRangeException`. Any range of an empty object is empty on every store (S3 did this only for the whole
  object; Local threw).
- A key outside the grammar fails with `ArgumentException` before any store call. Local used to normalise (backslash to
  `/`, trimmed, leading `/` dropped) and threw `InvalidOperationException`; S3 passed keys raw.
- Local's listing prefix is case-sensitive.
- An S3 container name is lowercased and must make a bucket of 3 to 63 letters, digits and hyphens; one that cannot
  is refused before a request (S3 itself refused uppercase before).
- A listing of a missing container is empty on every store.

**Renames.** None.

**Proof.**

| Check | Result |
|---|---|
| Rebase | onto `23daab7f8` (`arch/greenfield-v2`) before the slice; all results below are after it |
| Build: storage, S3, Local, Media web, the seven test projects below | 0 errors |
| `Koan.Storage.Core.Tests` | 42/42 (29 + 13 in `StorageNamesSpec`) |
| `Koan.Storage.Connector.Local.Tests` | 31/31 |
| `Koan.Storage.Connector.S3.Tests` | 129/129 (118 + 11 mandate cases: `KeyGrammar` 8, `RangeMeaning` +2, `ListPrefix` 1) |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 47/47 |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 107/107 |
| `Koan.Media.Web.Tests` | 15/15 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Local's gaps, after ST3 (scratch derivation, not committed).** 31 of 33 kit cases pass. Closed by ST3: both zero-length range cases, the missing-container read, and the
ignore-case prefix. Still open, both content type (ST6): `Head_reports_length_content_type_etag_and_last_modified`,
`Transfer_within_a_store_copies_bytes_and_content_type_*`.

**Deviations.**
1. `Names` and `Failures` are default interface members: a store that refuses nothing beyond the shared rules and has
   no native failure to classify declares neither.
2. S3 reads its namespace once, when the layer first names a container, not in its constructor: the application
   identity exists only once the host is built.
3. `StorageNameRules` has `MinBytes` and `Only` beside the `MaxBytes` and `Casing` names ruling Q4 took from core's
   `NameGrammar`; S3's bucket rule needs both. S3's rule does not yet say "starts and ends with a letter or digit" or
   allow `.`. RS2.
4. A listing prefix is not an `ObjectKey` (it may end in `/`), so the layer passes it unchecked.
5. A range that returns no byte costs one `Head`; nothing else does.
6. Replicated keeps its manifest keyed by key and its `Delete` that always returns true; both are ST8's. A tier
   failure its map does not know still passes native, because Replicated's own map is empty.
7. `Koan.Storage` grants internals to the two S3 test assemblies: their folder-marker spec writes `set/marker/`, a key
   no layer path builds, as an S3 console would.
8. The S3-only specs drive the provider through `S3StoreByName` (test-only), which names through the provider's
   `Names` and reads a classified absence from `Head` as null, as the layer does.

**Consolidation seen.** RS2.

**Seen, not done.** `S3StorageProvider.Write` and `Copy` still call `EnsureBucket` at request time: ST5's provision
step replaces it.

### ST4 · `BlobStreams` (T1) — Done

**Explore.** Business intent: an upload of unknown length, an SDK that hands its bytes to a callback, and a range over
a plain stream are handled once, the same way for every store. Layers: `StorageService` (`Put`, `ReadRange`), Local's
range read, S3's full read, Replicated's pull-through. Existing contracts: core `LocalRoute` (the spill directory);
`System.IO.Pipelines` (already S3's). Closest pattern: S3's pipe producer, which this replaces. Owner: the layer
(`Koan.Storage.Streams.BlobStreams`), public so a store outside the layer project calls it. Failure boundary: a
failure before the first byte of a callback read is thrown from the open, natively, so the layer's `Call` classifies
it; a later one is thrown by the read. Proof: `BlobStreamsSpec` in storage core; kit fallback specs on the S3 oracle
through a store that hides `IRangedRead`; the outside suites.

**What changed.**
- `BlobStreams.Buffer`: reads an input once, hashing with `IncrementalHash`, into a seekable copy; memory up to 4 MiB,
  then a `.part` file under `.koan/storage-temp` opened `DeleteOnClose`. Returns `BufferedBlob(Content, Sha256,
  Length)`.
- `BlobStreams.FromCallback`: a pipe bridge for an SDK callback; it waits for the first callback or the end of the
  call, so a missing object fails from the open; disposing the stream cancels the call.
- `BlobStreams.Slice`: positions a seekable source or reads past the start of any other, then limits the count;
  nothing is buffered.
- `Put`: a non-seekable input goes through `Buffer` (the whole-object `MemoryStream` is gone); the size it reports is
  still `0`.
- `ReadRange` on a store without `IRangedRead`: the layer reads `Head` (absent is `NotFound`), gives the range its
  meaning (an empty object is an empty range, a start past the end is `RangeNotSatisfiable`, the end clamps) and
  slices `OpenRead`.
- Local `OpenReadRange` returns `Slice` over the file. S3 `OpenRead` is `FromCallback` over `GetObjectAsync`.
  Replicated pull-through buffers through `Buffer` and disposes the copy once the cache is re-opened.
- Kit: profile `kit-noranges` over a store registered by the kit host that delegates to the store under test and hides
  `IRangedRead`; `RangeMeaning_without_a_native_ranged_read_the_layer_slices_the_same_bytes` (5 ranges) and
  `RangeMeaning_without_a_native_ranged_read_means_the_same`.

**Public surface.** `BlobStreams`, `BufferedBlob` (new, `Koan.Storage.Streams`).

**Deleted.** S3 `OpenPipeStream`, `Pump`, `S3PipeReadStream`; Local `CopyRange`; the whole-object `MemoryStream` in
`Put` and in Replicated's pull-through.

**App-visible behaviour changes.**
- An upload of unknown length past 4 MiB is held in a temporary file under `.koan/storage-temp`, not in memory; S3
  therefore receives a seekable stream and no longer uploads it in 16 MiB in-memory multipart parts.
- `ReadRange` works on a profile whose store has no native ranged read (it failed with `NotSupportedException`).
- A Local range read streams the selected bytes; it used to copy them into memory.

**Renames.** None.

**Proof.**

| Check | Result |
|---|---|
| Build: storage, S3, Local, the test projects below | 0 errors |
| `Koan.Storage.Core.Tests` | 51/51 (42 + 9 in `BlobStreamsSpec`) |
| `Koan.Storage.Connector.Local.Tests` | 31/31 |
| `Koan.Storage.Connector.S3.Tests` | 135/135 (129 + 6 fallback cases) |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 53/53 (47 + 6 fallback cases) |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 107/107 |
| `Koan.Media.Web.Tests` | 15/15 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Deviations.**
1. `BlobStreams` is public: Local and S3 live in their own assemblies and call it; it holds no store knowledge.
2. The kit's fallback store delegates to the store under test by name and resolves it lazily, so the same kit class
   proves the fallback on every store that derives it.
3. The spill directory is the application's local route, not the system temp directory, per the card.

**Consolidation seen.** None.

### ST5 · Providers as nodes; provisioning step P1 — Done

**Explore.** Business intent: a store a profile elects is reported, probed and made ready like every other adapter,
and a missing bucket is created by one decision that Production can refuse. Layers: the contract (`IBlobStore`), the
routing plan (where election happens), the service (where a write starts), S3 (bucket memo, `AutoCreateBuckets`).
Existing contracts: core `NodeDeclaration`, `AdapterGraph.Declare`, `AdapterNode.Slot`, `BoundedMemo`,
`ProvisioningGate`, `KoanEnv.Gate`, `AdapterConformance`. Closest pattern: `RedisAdapter.Declare` (owner declares,
probe answers without the credential) and data's `DataSourceNodes`. Owner: each store declares its node; the routing
plan elects; the layer runs P1. Failure boundary: a node that cannot reach its store degrades it and never stops the
host; a refused provisioning is `AdapterFailureKind.NotFound` naming the consent. Proof: core's conformance on the S3
oracle (through the kit) and on Local; P1 through the layer on the oracle; election in storage core.

**What changed.**
- `IBlobStore.Node`: the store's `NodeDeclaration` (`storage:<name>`, family `storage`, the store as owner). Default
  for a store with nothing to reach.
- `IContainerProvisioning` (new capability): `ContainerExists`, `CreateContainer`, `Consent`, `ConsentSetting`.
- `StorageNodes` (layer, internal): the routing plan declares the node of every store a profile elects, required;
  a replicated profile elects both tiers. P1 runs before every write and before a server-side copy's target: one
  verdict per container in a `BoundedMemo` on the node's slot, a failure not kept; a missing container is created only
  when `KoanEnv.Gate` allows `ProvisioningGate.Magic(consent)`, asked with the host's environment.
- `StorageRoute.Node`; Replicated takes a provisioning delegate and runs P1 on its durable tier before a sync write.
- S3: `IContainerProvisioning` over `HeadBucket` and `CreateBucket` (a race lost to another host counts as created);
  `IAdapterProbe`: an unsigned `GET /`, any answer is a store, bounded only by its token; `Node` with the endpoint as
  route and `SecretKey` as the optional credential. Option `AllowProductionProvisioning` replaces `AutoCreateBuckets`.
- Kit: `StorageProviderConformance` derives `AdapterConformance` (`Node` is `storage:<Store>`; a store adds `Point`).
  Local, which derives the kit in ST6, runs core's specs through `LocalConformance` until then.
- `S3BucketCreationSpec` now proves P1 through the layer (one creation for eight writers, a known bucket not asked
  again, a failure asked again, Production refused, consented, and served when the bucket exists). The S3-only
  specs make their bucket through `S3StoreByName` as the layer does; `The_store_never_creates_a_bucket_itself_*`
  replaces the two `AutoCreateBuckets` specs.
- Spec section 7: Local's provisioning row (a directory under the application's route does not pass the gate) and
  S3's consent option (ruling Q3).

**Public surface.** `IContainerProvisioning` (new); `IBlobStore.Node` (new default member);
`S3StorageOptions.AllowProductionProvisioning` (new); S3 implements `IContainerProvisioning` and `IAdapterProbe`.

**Deleted.** `S3StorageOptions.AutoCreateBuckets` and its constant; S3 `_ensuredBuckets`, `_lifetime`, `EnsureBucket`,
`NewBucketAttempt`, `CreateBucketOrForget`, `CreateBucketIfMissing`; the emulator adoption's `AutoCreateBuckets=true`.

**App-visible behaviour changes.**
- Outside Production a missing bucket is created on its first write; it was an error unless `AutoCreateBuckets` was
  on. In Production it is refused with `AdapterFailureException` (`NotFound`) naming
  `Koan:Storage:Providers:S3:AllowProductionProvisioning`, unless that or `Koan:AllowMagicInProduction` is set. A bucket
  that exists is served in Production without consent.
- `AutoCreateBuckets` no longer exists; a configuration that sets it is ignored.
- An elected store is a node: `storage:s3` and `storage:local` appear in facts, health (`node:storage:s3`) and host
  readiness. An unreachable S3 endpoint degrades its node instead of failing only at first use.

**Renames.** `AutoCreateBuckets` → `AllowProductionProvisioning` (with a changed meaning: consent for Production only).

**Proof.**

| Check | Result |
|---|---|
| Build: storage, S3, Local, the test projects below | 0 errors |
| `Koan.Storage.Core.Tests` | 53/53 (51 + 2 election specs) |
| `Koan.Storage.Connector.Local.Tests` | 34/34 (31 + core's 3 on `storage:local`) |
| `Koan.Storage.Connector.S3.Tests` | 140/140 (135 − 5 old bucket specs + 6 P1 + 1 store-never-creates + core's 3 on `storage:s3`) |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 55/55 (53 − 1 net from the bucket specs + core's 3 on storage:s3) |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 107/107 |
| `Koan.Media.Web.Tests` | 15/15 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Deviations.**
1. Local has no probe. The spec's Reach row says "base directory writable", but core's `ProbeContract` requires a
   probe to answer `Unreachable` for a closed loopback port, which a directory cannot be pointed at. Local's base
   directory is created at construction as before; a writability check, if wanted, is a Validate step in ST6.
   Spec row left unchanged; raised to the consultant.
2. S3's probe is ListBuckets without a signature, not "limit 1": it proves the store is there without presenting the
   key, as Redis's probe does. Through a plain `HttpClient` built with the store's trust handler; ST7 moves it to
   `AdapterNode.Http`.
3. The gate is asked as `KoanEnv.Gate.Allows(ProvisioningGate.Magic(consent), environment)`, not
   `ProvisioningGate.Allows(consent)`: the latter reads the process-wide snapshot, which another host in the same
   process can change. RS3.
4. P1 runs in the layer before the store call, not as a node step: containers are named per call, and the card holds
   the verdict per container on the node's slot.
5. `LocalConformance` (Local tests) carries core's specs until Local derives the kit in ST6.

**Consolidation seen.** RS3.

**ST5 addendum (consultant note after merge point 1).** `IBlobStore.Head` and `Delete` may report absence by returning
null or false or by failing with `NotFound`; `StorageService.OrAbsent` is the one place the two become one answer.
The kit adds profile `kit-absence-thrown` over a store that turns every returned absence into a `NotFound` failure,
and `NotFoundMeaning_absence_is_one_answer_whether_the_store_returns_it_or_fails_with_it` runs on both profiles:
`Head` null and `Delete` false for a missing object and a missing container, `Exists` false. S3 oracle 142/142
(140 + 2), AWS emulator 57/57 (55 + 2), Storage core 53/53, Local 34/34.

**ST5 addendum 2 (rulings Q13 and RS3).** Q13: Local has no probe; "base directory writable" is a Validate step on
its node in ST6, which amends spec row 7 and closes ST5 deviation 1. RS3: core's `ProvisioningGate.Allows(graph,
consent)` reads the environment and `Koan:AllowMagicInProduction` of the host whose graph asks (core-only commit, spec
with two hosts in one process); relational's call sites follow in their own commit; `StorageNodes` drops its own
`KoanEnv.Gate` call and the host environment it carried, and asks the gate through its graph. ST5 deviation 3 closed.
Found on the way: storage 4 left `CopyToAsync` and `FlushAsync` on the Async-suffix external-contract list with no
override in `src` (the scan failed on `arch/greenfield-v2` after merge point 1); fixed in its own core-test commit.

### ST6 · Local rebuilt — Done

**Explore.** Business intent: Local is the store a laptop and a single node use, and it must mean what every store
means. Layers: Local (`L`), the kit, the layer's listing (`StorageService.ListObjects`), core `LocalRoute`. Existing
contracts: `IBlobStore`, `IListOperations`, `NodeDeclaration.Steps`, `IInitializationStep`, `StepVerdict`, `LocalRoute`.
Closest pattern: `DataSourceNodes`' steps; S3's derivation of the kit. Owner: Local for its files, the layer for what an
application's listing states, core for the atomic commit. Failure boundary: a base directory that cannot be written
leaves Local's node unable to start with a correction naming `BasePath`; the host keeps running. Proof: the kit on
Local; the new mandate specs on every store.

**What changed.**
- Local: the content type a write carries is a sidecar at `<base>/.koan-meta/<container>/<shard>/<key>` (ruling Q11
  (b), replaced next by ST6b), committed after the bytes and removed with them, copied with them; one function builds
  every physical path and one inverts it, so nothing else knows the shard. Nothing is created at construction: the
  node's Validate step `storage:local:base-writable` creates the base directory and writes and removes a file in it
  (ruling Q13). Readers open with read and delete sharing; commits go through core's `LocalRoute.Replace` (ruling
  Q14), so an overwrite never fails while a reader holds the file and the reader sees one version whole. A temporary
  file is recognised by its exact mark (`.koan-tmp-` and 32 hex digits), no longer by any key containing `.tmp-`.
- Listing has two surfaces (ruling Q15 and the owner's refinement). A store lists `ListedBlob` (key, length, last
  change, entity tag); the application's `StorageObjectInfo` keeps `ContentType`, composed in `StorageService` from a
  store's `ITypedListing` (new; Local) or else `Head` per item, eight ahead, cancelled when the caller stops.
  `StorageListing.Fast` skips it.
- Kit: `ContentTypeRoundTrip`, `AtomicOverwrite`, `ContainerIndependence` (new, every store); the listing's content
  type filled by default and null under `Fast`. Local derives the kit (`LocalStorageConformance`); `LocalConformance`
  is deleted. The S3 oracle proves a listing read partly asks `Head` only for what it read ahead.
- Spec: section 3's content-type row states both surfaces; section 7 gains a Validate row and Local's Reach row says
  "none" (Q13, closing ST5 deviation 1 as amended by consultant ruling); section 13 records the catalogue (ST9).
  Cards ST6a, ST6b and ST9 cut.

**Public surface.** `ListedBlob` (new; `IListOperations.ListObjects` returns it); `ITypedListing` (new);
`StorageListing` (new) and `IStorageService.ListObjects(..., StorageListing listing, ...)` (new parameter before
`ct`); `LocalStorageProvider` implements `ITypedListing` and declares a node with a step.

**Deleted.** `LocalConformance`; Local's directory creation at construction; the `.tmp-` substring test.

**App-visible behaviour changes.**
- Local keeps the content type: `Head` and listings return it (it was null).
- A Local overwrite no longer fails while another reader has the object open (Windows).
- A Local base directory that cannot be written shows on the node `storage:local` with its correction instead of
  failing at construction.
- `IStorageService.ListObjects` takes `StorageListing` before the token: a caller passing a token positionally passes it
  by name now. On a store without a typed listing (S3), a listing costs a `Head` per item read unless `Fast`.
- A key containing `.tmp-` is listed on Local (it was hidden).

**Lines.** `L`: 175 → 257 (the Validate step, the sidecar, the layout pair, the typed listing).

**Proof.**

| Check | Result |
|---|---|
| Build: storage, Local, S3, the test projects below | 0 errors |
| `Koan.Storage.Core.Tests` | 53/53 |
| `Koan.Storage.Connector.Local.Tests` | 78/78 (34 + the kit; three runs) |
| `Koan.Storage.Connector.S3.Tests` | 146/146 |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 60/60 |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 107/107 |
| `Koan.Media.Web.Tests` | 15/15 |
| `Koan.Core.Tests` | 527/527 (this branch; 537 on arch/greenfield-v2 with LocalRoute.Replace's specs) |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Deviations.**
1. The layout work stops at what the kit needs (consultant): ST6b replaces the shard and sidecar layout.
2. The catalogue source for listing content type is named, not built (ST9).

**Consolidation seen.** RS4.

### ST6a · Keys are lower case on every store — Done

**Explore.** Business intent: a key means one object whatever its case, on every store, so an application moving from
Local to S3 sees the same objects (owner decision, 2026-12-03). Layers: `StorageNames` (where a key is built), the
layer's listing (where a prefix enters), each store's declaration, the kit. Existing contracts: `StorageNameRules.Casing`
(already used for S3 buckets). Owner: the names declaration; the layer applies it; a store has no case logic. Failure
boundary: none new. Proof: the kit's case pair on every store; S3's `AsGiven` keeping keys distinct.

**What changed.**
- `StorageNames.Keys` defaults to `Casing = Lower`; `Key` applies the casing (invariant culture) before the grammar and
  keeps the key as given on `ObjectKey.Given`; `Prefix` cases a listing prefix the same way, and the layer builds
  every listing prefix through it. A store that adds key rules starts from `StorageNames.Default.Keys with { ... }`.
- Local: keys and containers lower case. S3: `KeyCasing` option (`Lower` default, `AsGiven`), read once into its names;
  every `PutObject` carries `x-amz-meta-koan-name` (the key as given, URI-escaped). The oracle records it.
- Kit: `KeyCasing_two_keys_differing_only_in_case_address_one_object_listed_in_lower_case` (new); the prefix spec
  becomes "matched ordinally against keys as the store's names build them, and built the same way"; the odd-keys round
  trip asserts against the built key (`Built`). S3: `S3KeyCasingSpec` (default lower with metadata; `AsGiven` distinct).
- Spec: section 3's key-grammar row amended as "owner decision".

**Public surface.** `ObjectKey.Given`, `StorageNames.Prefix` (new); `S3StorageOptions.KeyCasing` (new); the default
of `StorageNames.Keys.Casing` (now `Lower`).

**App-visible behaviour changes.** Keys are case-insensitive by default on every store: `Acme.pdf` and `acme.pdf` are
one object, listings and `Head` report the lower-case key, and a listing prefix matches regardless of case. An existing
S3 bucket with mixed-case objects Koan did not write needs `Koan:Storage:Providers:S3:KeyCasing = AsGiven`. Local
container names are lower case.

**Proof.**

| Check | Result |
|---|---|
| `Koan.Storage.Core.Tests` | 68/68 |
| `Koan.Storage.Connector.Local.Tests` | 79/79 |
| `Koan.Storage.Connector.S3.Tests` | 150/150 |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 61/61 |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 108/108 |
| `Koan.Media.Web.Tests` | 15/15 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Deviations.**
1. Raised, then ruled (2026-12-03): a tenant particle kept its case while its key was lower-cased, so tenants
   differing only in case would share a prefix and `ProjectKey` would refuse a mixed-case tenant's listing. Ruling:
   neither refuse nor lower-case; `StorageKeyParticleFormatter` emits an injective lower-case form (unchanged scalar as
   is, upper case as `!` + lower case, `!` as `!!`), keeps its refusals, and is never decoded; `ProjectKey` stays
   ordinal against the particle as built. Done in this slice, with one addition the ruling's "injective" needs: a
   scalar whose lower case another scalar shares (Kelvin sign and `K` both lower to `k`; `İ` and `I`) is `!~` + six
   hex digits; and it walks Unicode scalars (`Rune`), not UTF-16 chars, because the store lowers with
   `string.ToLowerInvariant`, which lowers a supplementary upper-case letter a per-char walk would pass unchanged.
   Specs: `StorageKeyParticleFormatterSpec` (table, injectivity over mixed case, `!` and the colliding scalars, every
   particle its own lower case, refusals); `Tenants_differing_only_in_case_are_isolated` (Tenancy, Local) and
   `Tenants_differing_only_in_case_land_on_two_lower_case_prefixes_and_each_lists_its_own` (S3, the oracle's
   physical keys `!acme/...` and `acme/...`). App-visible: the physical prefix of a tenant whose value has upper case
   or `!` changes (greenfield, no migration). Tenancy pillar unchanged. The reference's stale "listing prefixes are
   case-sensitive" line now says prefixes are cased as keys are.
   Both additions confirmed by the consultant: the formatter and the store's lowering use the same function over the
   same unit (stated in the doc comment; the spec asserts every particle equals its own `ToLowerInvariant`).
2. A server-side copy on S3 keeps the source's `koan-name` metadata (S3's default copy directive); the catalogue card
   decides whether a copy's given name is the target's.

### ST6b1 · `HashedContent`: one read is the write and the hash (ruling L1) — Done

ST6b split at its contract change (the card's "split if it passes about 25 files"): ST6b1 changes the store contract
and every store and fake mechanically; ST6b2 is Local's layout.

**What changed.**
- `HashedContent` (`Koan.Storage.Streams`, new): a read-only forward stream over the caller's bytes that hashes as it
  is read. `Sha256` and `Length` exist once it is read to its end (a read returning nothing, or the last of the
  `Expected` bytes) and throw earlier; `Expected` is a length the caller's stream stated ahead; empty content with a
  stated length is ended before any read; disposing it leaves the caller's stream open.
- `IBlobStore.Write` takes `HashedContent`. `StorageService.Put` wraps the input once and reads hash and length from
  the store's own read; a store that returns from `Write` before the end fails the call. The seekable hashing pass and
  the buffering of a non-seekable input go (−59 lines in `StorageService`).
- S3: `Expected` is one `PutObject` with that length, none a multipart upload (was: the layer buffered so S3 always saw
  a seekable stream). Replicated: the manifest size is the content's length (its cache `Head` fallback goes); the sync
  and pull-through writes wrap their streams. Local: the parameter only (ST6b2 rebuilds it).
- Fakes (AI unit, Storage core, Tenancy, kit decorators) take the parameter; fakes that dropped the bytes now read
  them to the end, as the contract says. Direct provider calls in the Local and S3 suites wrap their streams.

**App-visible.** `Put` of a stream that cannot seek now reports its real `Size` (was 0) and its `ContentHash` from
the one read; nothing is buffered in memory or under `.koan/storage-temp` on the way to the store.

**Proof.** `HashedContentSpec` (new, 6): hash and length after the end (seekable and not), throwing before it, a
stated length ending at its last byte, empty content, the caller's stream left open. Kit: the unknown-length round
trip also asserts `Size` and `ContentHash`.

| Check | Result |
|---|---|
| `Koan.Storage.Core.Tests` | 74/74 |
| `Koan.Storage.Connector.Local.Tests` | 79/79 |
| `Koan.Storage.Connector.S3.Tests` | 150/150 |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 61/61, run on the ST6b2 tree that contains this slice: at commit time the fixture's image build could not reach `downloads.aws.com` (a transient proxy DNS timeout) and the cached image was gone (RS5); the retry rebuilt it |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 108/108 |
| `Koan.Media.Web.Tests` | 15/15 |
| `Koan.Media.Core.Tests` | 625/625 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Lines.** `src`: +122 / −95 (`HashedContent` 88 new; `StorageService` −59, Replicated −9, S3 −4).

### ST6b2 · Local content-addressed (owner decision, 2026-12-03; rulings L1 to L8) — Done

**What changed.**
- Layout, inside Local only: `<container>/blobs/<h0h1>/<h2h3>/<sha256>[.ext]` and `<sha256>.koan.json` beside it
  (length, first writer's content type and extension, instance count); `<container>/names/<key>.koan.json` per key
  (key, key as given, hash, length, extension, content type, last change); every file written under `<container>/tmp/`
  and committed with `LocalRoute.Replace`. Records are `LocalInstance` and `LocalBlob`, serialized by a source-generated
  `LocalJson` context (reflection-free).
- Write: drain into `tmp/` (the `HashedContent` read is the hash); under the (container, hash) lock an existing blob
  gains an instance and the copy is discarded, else it is renamed into place and recorded; under the (container, key)
  lock the instance is committed and the blob it named gives one up; the last instance takes the blob and its record.
  Locks are in-process, striped 64 ways; a key's lock may be held while a blob's is taken, never the reverse.
- Read: the instance, then the blob; a read that finds its blob released by an overwrite reads the key again, once per
  change (the kit's `AtomicOverwrite` holds). Head and listings read instances only; ETag `"<sha256>"`, LastModified
  the instance's commit time on the host's clock. Copy within a container is a new instance; across, the bytes (L6).
  Listing walks `names/`, narrowing to the directory a prefix's whole segments name.
- Sweep (L5): a Provision step (`storage:local:sweep`) on the node; `LocalSweeper`, an `AdapterWorker`, rechecks the
  node every `SweepInterval` (1 h) on the host's `TimeProvider`. It removes an instance whose blob is gone (logged once,
  node Degraded with reason `MissingDependency` until a sweep finds none), sets counts from `names/`, and removes a
  blob no instance names, a blob file without a record, and temporary files, each only once unchanged for
  `SweepGrace` (10 min); then it prunes the settled empty directories under `names/` and `blobs/` (consultant, after
  review), and a write whose directory was pruned in between makes it again, once.
- Names (L2): `StorageNameRules.ForbiddenEndings` (new, smallest addition): Local refuses a key segment ending in
  `.koan.json`. The `.koan-meta` sidecars, the SHA-1 shard and its inverse are gone.
- Options `SweepInterval`, `SweepGrace`; the module registers the provider once for `IBlobStore` and the worker.
  `InternalsVisibleTo` the Local tests (the sweep's report).

**Deviations.**
1. The instance also records the blob's length and extension (the card lists key, hash, content type, last change),
   so a read, a stat and a listing item each read one record instead of two.
2. Resolved after review: the worker spec no longer waits a fixed time for `ExecuteAsync` to start (in .NET 10
   `BackgroundService` starts it on its own thread). It advances the fake clock a minute at a time in a bounded loop
   until the sweep has run, then asserts at least one interval passed on the host's clock; 20/20 runs green. Other
   `AdapterWorker` specs on a fake clock meet the same start; the consultant decides whether that becomes one
   `Koan.Testing` helper.
3. Resolved after review: the sweep prunes settled empty directories (spec below).

**App-visible.** Local's on-disk layout changes, with no migration from the shard layout (greenfield): an existing
`.koan/storage` from before reads as empty. ETags are content hashes, so an overwrite with the same bytes keeps its
ETag. A key segment ending in `.koan.json` is refused on Local. Several processes on one base directory stay
unsupported.

**Proof.** `LocalContentAddressedSpec` (new, 18): dedup within a container; no sharing across containers; overwrite
releases the old blob; last-instance removal; copy within a container; Head from the instance alone; the given name
kept; the `.koan.json` refusal; 24 concurrent writes of the same bytes counted exactly; the sweep removing an orphan
blob, removing an instance whose blob is gone with the node Degraded then Ready, correcting a count, removing temporary
files and a blob without a record, pruning empty directories while keeping those in use, and leaving what changed
within the grace; the worker on a fake clock. The kit
unchanged and green on Local.

| Check | Result |
|---|---|
| `Koan.Storage.Core.Tests` | 74/74 |
| `Koan.Storage.Connector.Local.Tests` | 97/97 |
| `Koan.Storage.Connector.S3.Tests` | 150/150 |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 61/61 |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 108/108 |
| `Koan.Media.Web.Tests` | 15/15 |
| `Koan.Media.Core.Tests` | 625/625 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Lines.** Local provider 258 → 659 (436 store, 195 sweep and worker, 28 records); `StorageNames` +12.

### ST7 · S3 rebuilt — Done

**Core first.** Two core gaps, each cleared by the consultant and landed on `arch/greenfield-v2`:
`HttpProfile.TrustedRoots` and `RootTrust` (this lane, `92bdbeeb9`, landed as `16137b789`), and a credential the
protocol carries rather than a header (auth lane, `5a0f62385`). The branch is rebased on `5a0f62385`; the merge-point
drops are done (`843b23f37`, `cce92ea8e`, `4d0f4d80d` with `0cb5dc7d1`, `4ff8c15f0`, and the cherry-picked core
commits). ST7a, its own commit: `AwsPrivateTrust` is one call into `RootTrust`; it goes with KV3a (RS7).

**Delivered.**
- The node declares `AdapterProfile.Http`: timeout 100 s, the signed-URL query keys (`X-Amz-Signature`,
  `X-Amz-Credential`, `X-Amz-Security-Token`) and the session token header secret, 404 → `NotFound` and 416 →
  `RangeNotSatisfiable`, and `CaCertificatePath` as `TrustedRoots`. No `CredentialHeader`: the secret key reaches the
  node through `CredentialResolver` as a `Secret` and signs; it is never sent.
- Every call awaits the node and takes `node.Http`. The MinIO client is built on `node.Http.Handler()`, held as one
  (`AdapterHttp`, `IMinioClient`) pair and rebuilt when `node.Http` is another instance (consultant: no `RouteHolder`,
  S3 has one route and a credential change keeps it); the replaced client stays open until the next rebinding.
- The ranged read and the Moss presign POST are sent on `node.Http`, never captured; the Moss call
  `RetryScope.Never`. The probe is an unsigned `GET /` on a client of the same profile without credential or retry.
- `FailureMap` keeps the SDK's two not-found types; HTTP statuses moved to the profile. Presign bounds are the
  declared `MinExpiry`/`MaxExpiry`, enforced by the layer.
- Deleted: `S3DiagnosticHandler`, `PrefixedReadStream`, the presign, data and probe `HttpClient`s, `GetClient`,
  `DataClient`, `BuildClient`, `ResolveEndpoint` (the route is formed once in `Node`), `PresignSeconds`, the
  `ReplicaSet` option and key, `MossPresignTimeoutSeconds`.

**Deviations.**
1. Presign waits for the node to serve like every call, so a store whose endpoint nothing answers at refuses a URL as
   `NodeNotReadyException`; before, a URL was signed with no network at all. The kit still proves presign sends
   nothing. The wire spec `Presigning_needs_no_network_*` is replaced by one stating the new rule.
2. The provider-level expiry spec moved to the layer: the kit asserts the declared bounds (1 s, 7 d), and
   `BlobRefAndTryPresignSpec` proves the layer refuses an expiry outside them before the store is asked.
3. The oracle gains `Calls`, its journal without the node's reach probe (an unsigned ListBuckets); specs about what
   the store's operations sent read it. This also removes a race in the presign request counts, which could see the
   probe arrive late.

**App-visible.** Calls are bounded at 100 s each until the response headers (the old SDK client's default), and Moss
presign takes the same 100 s instead of its own 10 s (consultant). Presign through an unreachable store fails as not
ready. Failed S3 responses are no longer logged by a diagnostic handler; failures surface classified. The unread
`ReplicaSet` option is gone. A ranged read of a missing object or past the end now fails from core's `AdapterHttp`
(same kinds, its message).

| Check | Result |
|---|---|
| `Koan.Storage.Core.Tests` | 76/76 |
| `Koan.Storage.Connector.Local.Tests` | 97/97 |
| `Koan.Storage.Connector.S3.Tests` (kit, `SecretRedaction`, `ProbeContract`, presign capability specs, module report) | 149/149 |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 60/60 |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 108/108 |
| `Koan.Media.Web.Tests` | 15/15 |
| `Koan.Media.Core.Tests` | 625/625 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Lines.** S3 provider 713 → 531; S3 sources 1,046 → 867; `AwsPrivateTrust` 72 → 17 (ST7a).

### ST8 · Replicated as a node over two nodes, on the worker — Done

**Delivered.**
- One `ReplicatedStorageProvider` per replicated profile, declared by the routing plan as a required node,
  `storage:replicated:<profile>`, over its two tiers' nodes (`NodeDependency.On`). Its provision step loads the
  manifest and journal once, before the node serves; its verify step shows Degraded (`MissingDependency`,
  "Behind by n") while the durable tier refuses changes. Every call waits for the node; a replicated store composed
  outside a graph refuses every call, naming `AddKoan()`.
- `ReplicaState.cs`: the manifest and the journal, both keyed by `(container, key)`, at
  `LocalRoute.Of(LocalCache:StatePath, "storage-replica/<profile>")`. The journal holds one change per object, the
  latest; each change is appended as it happens, and the file is rewritten whole through `LocalRoute.Replace` under the
  append's gate once changes are taken. The manifest is committed the same way, when it changed.
- `ReplicaSync`, core's `AdapterWorker`: every 5 s on the host's clock, a pass over each replicated node that serves,
  pushing what is due; a refused change is retried on a `RetrySchedule` (5 s doubling to 5 min, ten retries), and a
  node whose backlog of refused changes moved is rechecked so its step shows it. A failed pass is logged; the next runs.
  On stop, each manifest is saved within the drain.
- The durable copy keeps the content type (the push writes the cache's `Head` type; a pull-through writes the durable
  copy's). `Delete` reports whether either tier held the object. Absence is classified through each tier's own
  `FailureMap`; a tier's failure reaches the layer with the meaning that map gives it.
- The routing plan no longer owns or disposes composites (`StorageRoutingPlan` is not `IDisposable`).
- Deleted: `BackgroundSyncLoop`, `RequeueEntries`, the blocking dispose, `IsNotFound`, `ConflictResolution.cs`,
  `StorageEvent.cs`, `ManifestEntry.cs`, `StorageManifest.cs`, `SyncJournal.cs`.

**Found by the kit over Local + Local, fixed here.**
1. The replicated key rule dropped the tiers' casing, so the manifest named `Case/x` and `case/x` apart while the cache
   folded them. The replicated names take the tiers' rule (lower case when either folds).
2. The layer classifies a store's failures with the elected store's map; the replicated store had none, so a range past
   the end and a missing object on the durable tier reached the application without a meaning. Fixed by the tier
   translation above.
3. The listing's entity tag was empty for a write not yet pushed: the write records the cache's tag (one cache `Head`).
4. The layer's stream-copy transfer dropped the source's content type on every store without server-side copy. It now
   writes the source's `Head` type (`StorageService.TransferToProfile`).

**Kit.** `StorageProviderConformance.Node` is no longer sealed, and `Elected(services)` names the store the profile
elects: the wrapper profiles (ranges hidden, absence thrown) wrap it and `Built` names keys by its rules. Default: the
registered store named `Store`. `ReplicatedLocalConformance` elects `local-durable` (a second Local store standing as
a remote one) with `Mode: Replicated`, so the kit and core's `ProbeContract`, `SecretRedaction` and `HostClock` run on
`storage:replicated:kit`. `Koan.Storage` gives `Koan.Storage.Connector.Local.Tests` its internals.

**Deviations.**
1. Lines: the replicated code is 1,091 → 863 across `Replication/` (provider 657 → 483; state 237 and worker 50 new;
   `LocalCacheOptions` and `StorageMode` 87 → 93), not the spec's ~450. What it keeps over the estimate: the journal's
   retry slots and the whole-file commits, the tier failure translation, and pull-through buffering.
2. A change past its retry limit waits for a newer change of its object or the next start, which retries everything
   loaded; the node stays Degraded and says so in its correction. No other path drops or revives it.
3. `ReplicaConvergence` drives the worker with the bounded advance-until loop of `LocalContentAddressedSpec`, its second
   user (RS6).

**App-visible.** A replicated profile's state moves to `.koan/storage-replica/<profile>/` (`manifest.jsonl`,
`journal.jsonl`), or `LocalCache:StatePath`; the old per-container manifest under `.Koan/storage-manifest/` is not
read (no migration, greenfield). The durable copy keeps the content type. `Delete` on a replicated profile returns
false for an object neither tier holds. A durable tier that refuses changes no longer retries forever every 5 s: it
backs off to 5 min, stops after ten retries, and shows on the node. Host shutdown no longer blocks 3 s on a final
sync. A copy between profiles, or within a store without server-side copy, keeps the content type.

| Check | Result |
|---|---|
| `Koan.Storage.Core.Tests` | 77/77 |
| `Koan.Storage.Connector.Local.Tests` (Local kit, replicated kit, ReplicaConvergence) | 148/148 |
| `Koan.Storage.Connector.S3.Tests` | 149/149 |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 60/60 |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Tenancy.Tests` | 108/108 |
| `Koan.Media.Web.Tests` | 15/15 |
| `Koan.Media.Core.Tests` | 625/625 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Lines.** `Replication/` 1,091 → 863; `ReplicatedStorageProvider` 657 → 483; `StorageRoutingPlan` 450 → 418.

### ST9 · The Entity catalogue of instances (§13 answers accepted 2026-12-03) — Done

**Delivered.**
- `Catalogue/StoredInstance.cs`: `StoredInstance` (one row per stored object: store node, physical container and key,
  size, content type, `ContentHash`, entity tag, last change) and `StoredContainer` (`Current`, `Rebuilding`,
  `ForwardOnly`), both `[FrameworkEntity]`, internal, `IAmbientExempt`, on data's default source. Not a
  `StorageEntity`, so `StorageBlobGcContributor` never deletes a blob for a catalogue row.
- `Catalogue/StorageCatalogue.cs`: kept by `StorageService` beneath scoping on put, delete and transfer (server-side
  copy included), after the store succeeded; a failed catalogue write is logged and rebuilds the container, never
  fails the blob operation. A listing is answered from the rows once the container is current; otherwise the store
  answers and a rebuild starts. Rows are read with `Query`, since `QueryStream` and keyset pages refuse adapters
  without provider-bounded paging (InMemory among them).
- `Catalogue/CatalogueSync.cs`, core's `AdapterWorker`: rebuilds containers one at a time, in the order their first
  listing asked: lists the store, `Head`s each object, asks `IContentHashes` where the store has it, and removes rows
  the store no longer lists except those the layer changed meanwhile.
- Activation by the graph (answer 7): `storage:catalogue` declares `NodeDependency.OnCapability<IDataDefaultSource>
  (required: false)` on data's marker (`Koan.Data.Abstractions.Sources`, D4d `35e232849`, declared when data elects a
  default); the catalogue is kept while a node with that capability serves. A change made while it is not
  kept marks every container for a rebuild on its next listing.
- Each elected store's node gains a Verify step, `storage:catalogue`: `StepVerdict.FineWith("Catalogue rebuilding for
  <containers>; listings come from the store.")` while any is rebuilt, a forward-only message for a store without
  `IListOperations`, plain Fine otherwise (core `d572b0d8c`).
- `IContentHashes` (new optional capability); Local implements it from its record's SHA-256. `StorageObjectInfo` gains
  `ContentHash` (null when unknown).

**Proof.** `Koan.Storage.Catalogue.Tests` (new, 56): the kit over Local with InMemory data (`CataloguedLocalConformance`,
49); `StorageCatalogueSpec` (5): data elects a default whose node carries `IDataDefaultSource` and serves, so the catalogue
is kept; store until the rebuild completes then catalogue, with content type and hash; writes
and deletes keep a current container in step, and a fast listing states no type; a second host rebuilds the
catalogue with the hashes Local states; on a graph with no default source nothing is kept, no listing is answered and
the node shows nothing; `CatalogueNodeSpec` (2): the node stays
Ready and says the store answers while a container is rebuilt (a gated store holds the rebuild), then plain Ready; a
store without a listing is forward-only on its node, keeps the rows the layer writes, and still refuses a listing.
The suite runs serially: each host binds the process-wide ambient host its workers' Entity statics resolve.

**Deviations.**
1. Rows are read whole per container (`Query`), not streamed, so the catalogue works on every data adapter; recorded
   as a limit in TECHNICAL.
2. `IBlobStore.Write` returns `WrittenObject(ETag, LastModified)` (consultant, 2026-12-03): the store states what it
   wrote, so the catalogue's row needs no second read of the same truth. Without it every write cost one more `Head`
   (on S3 a HeadObject and, through Minio's stat, a HeadBucket, which `S3BucketCreationSpec` caught). Changed on Local
   (its instance's tag and change), S3 (the PUT's entity tag; S3 states no last change on a PUT, so the row takes the
   host's clock), Replicated (the cache's answer, also its manifest's tag, replacing its own `Head` after the write),
   every test fake, and the kit (`WrittenObject_a_write_states_the_etag_its_head_reports_so_the_layer_never_asks_again`).
   `S3BucketCreationSpec` is unchanged.
3. S3's read-ahead cell becomes `The_rebuild_heads_each_object_exactly_once_and_a_current_container_is_listed_without_Head`
   (consultant, 2026-12-03): on a host with data the first listing starts the rebuild, which heads each object once
   (the accepted A3 cost of a store without a typed listing); the cell proves exactly once per object, then that a
   partial listing of the current container asks no `Head`. The store-answered read-ahead bound still holds where the
   store answers (no data, or a container not yet current).

**App-visible.** `StorageObject` carries `ETag`, the entity tag the store stated on write (or on a server-side copy,
its `Head`). With a data adapter active, `ListObjects` answers a current container from the catalogue, with content
type and `ContentHash`; objects changed outside Koan are not seen until their container is rebuilt. A store's node
message shows a rebuild or forward-only state; its state stays Ready. Without data, nothing changes.

| Check | Result |
|---|---|
| `Koan.Storage.Core.Tests` | 77/77 |
| `Koan.Storage.Connector.Local.Tests` | 150/150 |
| `Koan.Storage.Catalogue.Tests` (new) | 56/56 |
| `Koan.Storage.Connector.S3.Tests` | 150/150 |
| `Koan.Storage.Connector.S3.AwsEmulator.Tests` (Docker) | 61/61 |
| `Koan.Tests.AI.Unit` | 465/465 |
| `Koan.Tenancy.Tests` | 107/107 (108 before D4b) |
| `Koan.Media.Web.Tests` | 15/15 |
| `Koan.Media.Core.Tests` | 625/625 |
| `forge-verify -DockerFree` | GREEN 5/5 |
| docs-lint | Errors: 0 |

**Lines.** `Catalogue/` 476 new; `IContentHashes` 13 and `WrittenObject` 11 new; `StorageService` +48 net.

### D5f / RS8 · Catalogue bounded stream and rebuild stamps — Done

**Delivered.** Catalogue listing and stale-sweep enumeration use `Data<StoredInstance,string>.UnorderedStream`; the sweep holds
at most 128 candidate ids at a time. `StoredInstance.RebuildStamp` replaces the rebuild's `Seen` and `Touched` sets, including
for old rows whose stamp is null. A single striped per-container mutation gate serializes catalogue writes/deletes, rebuild
reconciliation, stale-row rechecks/removal and publication. A listed row is freshly `Head`ed under the gate before it is stamped;
the sweep reloads each candidate under the gate and removes it only if its stamp is still stale. Failed live mutations invalidate
the current mark and schedule a fresh pass. A new host reuses persisted `Current` when its data route supports bounded
enumeration. A legacy route without provider-bounded paging uses StorageService's existing store listing.

**Proof.** Solution build passed. Data Core 1,024/1,024, Catalogue 58/58, InMemory 62/62, JSON 48/48,
Cache Topology 162/162, Storage Core 77/77, Local 150/150. The underlying primitive scan yields once and
disposes on an early stop. A buffered stale ID survives deletion when a live write has refreshed its stamp.
The JSON test sweeps an unstamped row, then opens a second host and reads the persisted current catalogue.

**Consolidation seen.** `LegacyPath.Scan` previously materialized `Queries.Query` despite non-primitive Entity streams using the
ordered stream coordinator; it now refuses that unreachable path. `CachedPath.Scan` delegates to the inner path to satisfy the
current `IStorePath` seam.
