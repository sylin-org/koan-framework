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

> **Next task:** the first merge point (rebase, re-prove, message the consultant), then ST5
> **State:** ST1 to ST4 committed, rebased onto `23daab7f8`; Q11 ruled (b): Local keeps its shard layout, sidecars at `<base>/.koan-meta/<container>/<shard>/<key>`

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| ST1 | The storage kit, lifted from S3; Local's gaps recorded | Done | see entry | build, S3 oracle 118/118 (count unchanged), AWS emulator on Docker, Local scratch run (5 gaps recorded), forge docker-free, docs-lint |
| ST2 | The contract: `IBlobStore`, `IRangedRead`, capabilities bound | Done | see entry | build, Storage core, Local, S3 oracle, AWS emulator, AI unit, Tenancy, Media web, forge docker-free, docs-lint |
| ST3 | Layer values and meanings: `ObjectKey`, `ContainerName`, not found, range | Done | see entry | rebase, build, Storage core, Local, S3 oracle, AWS emulator, AI unit, Tenancy, Media web, Local scratch kit (31/33), forge docker-free, docs-lint |
| ST4 | `BlobStreams` (T1) | Done | see entry | build, Storage core, Local, S3 oracle (fallback on a ranges-hidden store), AWS emulator, AI unit, Tenancy, Media web, forge docker-free, docs-lint |
| ST5 | Providers as nodes; provisioning step P1 | Not started | | |
| ST6 | Local rebuilt | Not started | | |
| ST7 | S3 rebuilt | Not started | | |
| ST8 | Replicated as a node over two nodes, on the worker | Not started | | |

## Consolidation rows

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| RS1 | ST1 | `tests/Directory.Build.props:17` places every test project's `bin` and `obj` under `%TEMP%\Koan-framework\tests\<project>`, whatever the checkout, so two worktrees building the same test project share one output folder | The output root derives from the checkout (for example `$(MSBuildThisFileDirectory)` hashed into the folder name) | resolved by `b1742a308` (the output folder hashes the checkout path) |
| RS2 | ST3 | `StorageNameRules` (`src/Koan.Storage/Abstractions/Contracts/StorageNames.cs`) states a name grammar (`MinBytes`, `MaxBytes`, `Casing`, `Forbidden`, `Only`) that core's `NameGrammar` (D3a, `AdapterProfile.Names`) will also state | core `NameGrammar` | storage grammar folds into core NameGrammar when D3a lands (ruling Q4) |

## Open product questions

- Natural-path layout for Local: not done, would orphan existing objects (ruling Q11 (b)).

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
