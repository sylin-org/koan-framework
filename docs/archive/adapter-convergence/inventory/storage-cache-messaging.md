---
type: ASSESSMENT
domain: architecture
title: "Adapter inventory: storage, cache and messaging families"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: read-only inventory of eight storage, cache and messaging adapters for ARCH-0151; facts with path:line, candidates only, no decisions
---

# Adapter inventory: storage, cache and messaging

Method: [README](README.md). Raw reports: `raw/storage-<adapter>.md`, `raw/cache-<adapter>.md`,
`raw/messaging-<adapter>.md`. Every cell traces to a raw row. Rows a worker left `UNSURE` that the shared layer
answers are resolved by the manager and marked †, with the evidence under the table. Paths are repo-relative.

Out of scope: `src/Connectors/Messaging/*`, `src/Koan.Messaging.Core` and `src/Koan.Cache.Coherence.*` hold no
tracked C# source (`git ls-files` returns no `.cs`); they are not inventoried.

| Family | Adapter | Directory | `.cs` lines | Main type | Placement |
|---|---|---|---|---|---|
| Storage | Local | `src/Connectors/Storage/Local` | 316 | `LocalStorageProvider` | Local |
| Storage | S3 | `src/Connectors/Storage/S3` (+ linked `src/Connectors/Shared/Aws`, 250) | 1,214 | `S3StorageProvider` | Remote |
| Storage | Replicated (built-in) | `src/Koan.Storage/Replication` | 1,082 | `ReplicatedStorageProvider` | decorator over two providers |
| Cache | Redis | `src/Koan.Cache.Adapter.Redis` | 945 | `RedisCacheStore` + `RedisCacheCommunicationAdapter` | Remote |
| Cache | Sqlite | `src/Koan.Cache.Adapter.Sqlite` | 508 | `SqliteCacheStore` | Local |
| Cache | Memory (built-in) | `src/Koan.Cache/Adapters/Memory` + `src/Koan.Cache/Coherence` | 369 | `MemoryCacheStore` + `CoherenceCoordinator` | Local |
| Messaging | RabbitMq | `src/Connectors/Communication/RabbitMq` | 905 | `RabbitMqCommunicationAdapter` | broker |
| Messaging | In-process (built-in) | `src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs` | 363 | `InProcessCommunicationRuntime` | process |

**Headline facts.**

1. All three layers already own the operation and call the adapter for primitives (ARCH-0151 §4 shape). The
   adapter contracts are small: storage 5 members + 4 optional interfaces, cache 6 members, messaging 3 verbs.
   What remains in the adapters is mostly policy each one re-decides: key validation, expiry arithmetic, tag
   normalisation, not-found mapping, lifecycle state machines.
2. Every family declares capabilities **twice**: storage and cache by a `Capability` value in
   `Describe(ICapabilities)` beside an interface or a behaviour; messaging by a `[Flags]` enum on a descriptor
   record. Storage checks both the flag and the interface on every call (`src/Koan.Storage/StorageService.cs:100,
   149, 182, 226`).
3. Cache coherence is a messaging concern: the Redis cache package ships an `ICommunicationAdapter`
   (`src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:23`) on the `FrameworkBroadcasts`
   lane, and the built-in `CoherenceCoordinator` publishes through Communication. Three `ICommunicationAdapter`
   implementations exist, not two.
4. A missing capability is a **refusal** in cache (`LayeredCache.cs:235-247` `Require(...)`) and storage
   (`StorageService.cs:220, 243, 250` `Require(...)`), including mechanisms (sliding expiry, listing) that
   ARCH-0151 §5 says the framework honours itself.

## Layer today

### Storage (`src/Koan.Storage`, 3,691 lines; 2,609 outside `Replication/`)

| Type | Path | What it offers |
|---|---|---|
| `IStorageProvider : IDescribesCapabilities` | `Abstractions/Contracts/IStorageProvider.cs:5` | `Name`, `Placement`, `Write`, `OpenRead`, `OpenReadRange`, `Delete`, `Exists` |
| `IStatOperations` / `IListOperations` / `IServerSideCopy` / `IPresignOperations` | `Abstractions/Contracts/*.cs:3` | `Head`; `ListObjects(prefix)`; `Copy`; `PresignRead`/`PresignWrite` |
| `StorageCaps` | `Abstractions/Capabilities/StorageCaps.cs:9` | 7 capability values (SequentialRead, Seek, PresignedRead/Write, ServerSideCopy, Stat, List) + `Describe` |
| `ObjectStat`, `StorageObjectInfo`, `StorageObject` | `Abstractions/Contracts/ObjectStat.cs:3`, `IListOperations.cs:18`, `Abstractions/Model/StorageObject.cs:5` | Result records |
| `StorageService` (internal) | `StorageService.cs:10` | Owns `Put`: SHA-256 hash while streaming, buffers non-seekable input (`:23-120`); `Head` fallback by opening the stream (`:146-172`); `TransferToProfile` server-side copy else stream copy (`:174-215`); presign/list dispatch |
| `ScopedStorageService` + `StorageIdentityPlan` (internal) | `ScopedStorageService.cs:17`, `Identity/StorageIdentityPlan.cs:10` | Binds a logical key to a physical key through scope particles (`IdentifierComposer`, separator `/`) |
| `StorageKeyParticleFormatter` | `Keys/StorageKeyParticleFormatter.cs:13` | Rejects `.`-leading, `/`, `\`, `..` in **scope particles** only (`:21`); the caller's key is not validated |
| `StorageScope` | `Keys/StorageScope.cs:12` | Ambient entity type / host-scope marker read by the identity plan |
| `StorageRoutingPlan`, `StorageProviderCatalog` (internal) | `Routing/StorageRoutingPlan.cs:13`, `Routing/StorageProviderCatalog.cs:10` | Profile → provider election, capability set per route, composes `ReplicatedStorageProvider` (`:361`) |
| `StorageModule`, `StorageBlobGcContributor`, `BlobRef`, `StorageEntity` | `Initialization/*`, `Model/*` | Module, blob GC lifecycle contributor, entity-facing model |
| `ReplicatedStorageProvider` + manifest/journal | `Replication/*` | Built-in cache-tier-over-durable-tier provider (inventoried as an adapter) |

**Who owns the flow:** the layer. `StorageService` owns put-with-hash, head fallback and transfer; providers
supply byte primitives. Gaps the layer leaves to providers: key normalisation and containment, not-found
meaning, content type and ETag persistence, container provisioning.

### Cache (`src/Koan.Cache.Abstractions` 1,116 + `src/Koan.Cache` 4,737)

| Type | Path | What it offers |
|---|---|---|
| `ICacheStore : IDescribesCapabilities` | `Koan.Cache.Abstractions/Stores/ICacheStore.cs:21` | `Name`, `Placement`, `Fetch`, `Set`, `Remove`, `Exists`, `Touch(newAbsoluteTtl)`, `EnumerateByTag` |
| `CacheCaps` | `Koan.Cache.Abstractions/Capabilities/CacheCaps.cs:6` | 5 values: Tags, SlidingExpiration, BoundedStaleServing, BinaryPayload, Persistent |
| `CacheKey`, `CacheValue`, `CacheReadOptions`, `CacheWriteOptions`, `CacheEntryOptions`, `CacheFetchResult`, `TaggedCacheKey` | `Koan.Cache.Abstractions/Primitives/*` | Wire records; `CacheValue` carries bytes or text plus `ContentKind` |
| `ICacheSerializer` + Json/Binary/String serializers | `Koan.Cache.Abstractions/Serialization/ICacheSerializer.cs:8`, `Koan.Cache/Serialization/*` | Object ↔ `CacheValue`, chosen per type and kind by `CacheClient.ResolveSerializer` (`Stores/CacheClient.cs:375`) |
| `CacheClient` (internal) | `Koan.Cache/Stores/CacheClient.cs:28` | `GetOrAdd` with `IKeyedLeaseGate` single flight (`:34, :136`), serialization, tag invalidation through `EnumerateByTag` + remove (`:264, :318`) |
| `LayeredCache` (internal) | `Koan.Cache/Topology/LayeredCache.cs:32` | L1/L2 read with backfill, dual write, capability `Require` per option (`:235-247`), L1 TTL policy |
| `CacheTopology` (internal) | `Koan.Cache/Topology/CacheTopology.cs:13` | Elects local and remote store by placement and priority; reads `CacheCaps.Describe` (`:35`) |
| `CacheIdentityPlan` (internal) | `Koan.Cache/Identity/CacheIdentityPlan.cs:10` | Scope particles → physical key and tags (`:27-48`) |
| `CoherenceCoordinator` (internal) | `Koan.Cache/Coherence/CoherenceCoordinator.cs:16` | L1 invalidation over Communication `FrameworkBroadcasts` (inventoried with Memory) |
| `CachedRepository`, `CacheRepositoryDecorator`, `EntityCachePlan`, `CacheKeyTemplate`, policies | `Koan.Cache/Decorators/*`, `Entity/*`, `Policies/*` | Entity-level caching; above the adapter line |
| `CacheHealthCheck`, `CacheInstrumentation` | `Koan.Cache/Diagnostics/*` | Layer health and metrics; no per-store probe contract |

**Who owns the flow:** the layer, for reads, writes, layering, serialization, single flight, key scoping and tag
invalidation. Each store still owns expiry arithmetic (absolute, sliding, stale ceiling), tag normalisation and
the tag index.

### Messaging (`src/Koan.Communication`, 4,466 lines)

| Type | Path | What it offers |
|---|---|---|
| `ICommunicationAdapter : IAsyncDisposable` | `Adapters/CommunicationAdapterContracts.cs:158` | `Descriptor`, `IsReady`, `Start(host)`, `Publish(publication)`, `Stop` |
| `CommunicationAdapterDescriptor` | `Adapters/CommunicationAdapterContracts.cs:62` | Lanes, `Assurance`, `[Flags] CommunicationAdapterCapabilities` (9 values), `SettlementObservable`, `IngressTrust`, `MaxPayloadBytes`, `IsBuiltIn`, `IsLayered` |
| `CommunicationAdapterHost` | `:131` | Mesh id, bindings, `Dispatch(bindingId, payload)` → `Delivered/Filtered/Failed` |
| `CommunicationAdapterPublication`, `CommunicationAdapterAcceptance`, `CommunicationAdapterException(NoRoute, Unavailable)` | `:85, :112, :170` | Opaque payload bytes plus routing identity; acceptance; two failure kinds |
| `CommunicationWireCodec` (internal) | `Runtime/CommunicationWireCodec.cs:40` | Envelope ↔ UTF-8 JSON (`:46-53`); the adapter never serializes |
| `CommunicationRouter` (internal) | `Runtime/CommunicationRouter.cs:15` | Route election; checks required flags against the descriptor (`:487, :503`) |
| `EventCoordinator`, `TransportCoordinator`, `FrameworkSignalRuntime` | `Runtime/*`, `Signals/*` | Per-lane publish; enforce `MaxPayloadBytes` (`TransportCoordinator.cs:70, :131`; `EventCoordinator.cs:106, :173`; `FrameworkSignalRuntime.cs:81`) |
| `CommunicationOperation`, settlement types, outbox handlers | `Runtime/CommunicationOperation.cs:5`, `Outbox/*` | Settlement counting, overflow → failed, outbox retry |
| `CommunicationContextPlan`, `CommunicationIngress` | `Semantics/*`, `Runtime/CommunicationIngress.cs:8` | Context carriage and restore by declared `IngressTrust` |
| `CommunicationCompositionFacts` | `Composition/CommunicationCompositionContributor.cs:12` | Startup facts from descriptor values (`:50-58, :257, :274`) |

**Who owns the flow:** the layer, almost entirely. The adapter moves opaque bytes, owns topology and acknowledgement
spelling, and runs its own start/stop/dispose state machine. Payload limit is already a member value enforced by the
layer (the ARCH-0151 §3 "partial limit is a member" shape).

## Matrix

Legend: `S` = SHARED, `O(n)` = OWN with lines, `M` = MIX, `—` = ABSENT, `n/a` = N/A, `?` = UNSURE.

### Storage

| Q | Local | S3 | Replicated |
|---|---|---|---|
| A1 largest type | O(246) provider | O(889) provider; O(139) `S3DiagnosticHandler` | O(648) provider; O(131) manifest; O(110) journal |
| A2 base / overrides | none; module `KoanModule` | none; module `KoanModule` | none; built by `StorageRoutingPlan.ComposeReplicated` |
| A3 interfaces | S base + Stat, Copy, List | S base + Stat, Copy, List, Presign | S base + Stat, List (unconditional) |
| A4 caps by value | S 5 `StorageCaps` | M 7 `StorageCaps` | O(8) 3, + Seek if cache tier has it |
| D1 container name | O(12) base/container/SHA1-shard/key | O(20) `prefix-container`, prefix from `AppHost` | O(2) container raw into state file name |
| D2 secondary names | O(1) `.tmp-<guid7>` | n/a | n/a |
| D3–D4 quoting, values | n/a | n/a | n/a |
| D5 nested key | O(3) `/` segments → directories | n/a key passed as is | n/a |
| D6 string surgery | n/a | O(9) endpoint parsing only | — |
| E1 provisioning | O(2) base dir at ctor; container on write | O(47) bucket on first write if `AutoCreateBuckets` | — |
| E2 indexes | n/a | n/a | n/a |
| E3 validate existing | — | — | — |
| E4 health | — | — | — |
| E5 caches | — | O(45) per-bucket attempt, unbounded | O(131) manifest unbounded entries, byte-bounded by eviction |
| E6 client lifetime, retry | n/a FileStream per call | O(60) lazy MinIO client + raw `HttpClient`; no retry | O(33) dispose; O(4) journal retry every 5 s, no limit |
| F1 scoping read | — | M reads `AppHost.Identity` at request time | — |
| F2 managed fields | — | — | — |
| F3 serialization | n/a | O(27) Moss JSON | O(20) manifest/journal JSON, options hard-coded |
| F4 failure mapping | O(12) `InvalidOperationException` for bad keys | O(70) type/status → BCL exceptions | O(17) **message-text match** `not found`, `404`, `NoSuchKey` |
| F5 options, `auto` | S `AddKoanOptions`; no `auto` | M `AwsEmulatorDiscovery` + O(37) adoption | S profile options |
| F6 logs | M base path fact | O(70) logs URI and ≤4 KB upstream body | O(20) keys, counts |
| F7 env reads | — | S `KoanEnv.Gate.Allows` | — |
| S1 put | O(15) temp + rename | O(22) one `PutObject` | O write-through + journal |
| S1 get / ranged get | O(4) / O(18) slice buffered | O(75) pipe producer / O(68) presign + HTTP Range | O(37) cache then durable / pull-through buffered |
| S1 exists / head | O(1) / O(8) | O(6) / O(25) | O(35) chain each |
| S1 delete | O(5) false if absent | O(24) head then remove | O always `true` |
| S1 list | O(45) shard walk | O(30) native recursive | O manifest scan |
| S1 copy / presign | O(8) / n/a | O(28) / O(60) SigV4 or Moss | — / — |
| S2 key validation | O(20) sanitise + O(12) containment | — | — |
| S3 content type, ETag | — dropped; ETag ticks+length | O(12) stored; native ETag | — dropped on durable copy |
| S4 large objects | O(10) 64 KB streaming | O(8) SDK multipart, unexamined | O pull-through buffers whole object |
| S5 overwrite, conditional | O(3) overwrite; — conditional | — conditional; overwrite | — |
| S6 not-found | O(6) false/null; native throw on read | O(55) null/false/`FileNotFoundException` | see F4 |
| S7 container provisioning | O(3) implicit | O(47) opt-in | — |

### Cache

| Q | Redis | Sqlite | Memory |
|---|---|---|---|
| A1 largest type | O(417) store; O(243) coherence adapter | O(423) store | O(233) store; O(112) coordinator |
| A2 base | none; module `KoanModule` | none; module `KoanModule` | none; registered in `CacheServices.cs:74` |
| A3 interfaces | S `ICacheStore`; S `ICommunicationAdapter` | S `ICacheStore` | S `ICacheStore`; coordinator `IHandleFrameworkBroadcast` |
| A4 caps by value | S 4 `CacheCaps`; O priority 100; O comm lanes, 5 flags | O(6) 5 `CacheCaps` incl. Persistent | S 4 `CacheCaps` |
| D1 key | O(8) `KeyPrefix + instancePrefix + key` | O(1) table `cache_entries`, key verbatim | — key verbatim |
| D2 secondary names | O(4) tag set key | O(4) two indexes, literal | O(~50) in-process tag index |
| D3–D6 | n/a | n/a; values always parameters | n/a |
| E1 provisioning | n/a | O(~70) first use: dir, pragmas, schema, migration | n/a |
| E3 validate existing | n/a | O(19) one column check | n/a |
| E4 health | — | — | — |
| E5 memos | O(15) subscriptions | O(3) init flag | O(~50) tag index, capped 2,048 tags |
| E6 connection | S injected multiplexer (Koan.Redis) | O(5) connection per op, no retry | n/a |
| F1 scoping | O(10) instance prefix on keys and tags | — | — |
| F3 serialization | M `JsonDefaults` over own envelope | M `CacheValue.ToBytes` + own columns, type as AQN | — by reference |
| F4 failure mapping | M coherence → `CommunicationAdapterException`; store raw | — raw `SqliteException` | — |
| F5 options | M `AddKoanOptions` + own defaults | M default `.Koan/cache/cache.db` | S `AddKoanOptions` |
| F6 logs | O(8) key values | M path | O(~15) keys, tags |
| F7 env | — | — | — |
| K1 single / bulk | O(200) / — | O(~220) / — | O(~113) / — (contract has no bulk) |
| K2 expiry | O(70) native TTL from stale-until; sliding rewrite | O(~45) columns; **lazy delete, no sweeper** | O(~30) native `IMemoryCache` |
| K3 tags | O(120) sets via Lua, TTL aligned | O(~25) table, NOCASE | O(~50) index; `?` replace-callback order |
| K3 coherence | M own pub/sub transport, best effort | none (shared file) | M broadcast via Communication, L1-only evict |
| K4 serialization | M | M | — |
| K5 stampede | — (layer owns) | — | — |
| K6 key building | O(25) prefixes; channel SHA-256 | — | — |
| K7 store failure | O(25) errors throw; corrupt → delete + miss | — throws | — |

### Messaging

| Q | RabbitMq | In-process | Redis coherence (cache pkg) |
|---|---|---|---|
| A1 largest type | O(585) adapter | O(343) runtime | O(243) adapter |
| A2–A3 | none; S `ICommunicationAdapter`, own discovery + health contributor | none; S `ICommunicationAdapter` | none; S `ICommunicationAdapter` |
| A4 descriptor | M Transport, Signals, Broadcasts; DurablyAcknowledged; 8 flags; Authenticated; `MaxPayloadBytes` | O(22) all 4 lanes; ProcessMemory; 9 flags; HostTrusted | O(5) Broadcasts only; BestEffort; 5 flags; trust default Unverified |
| D1 names | O(~20) `koan.communication.<slug>.v4`, hashed queue names | S channel + contract verbatim | O SHA-256 channel name, 24 hex |
| D2 secondary | O(~15) DLX/DLQ, route keys | n/a | n/a |
| E1 provisioning | O(~70) exchanges + queues at Start | O(16) in-memory routes | O subscribe at Start |
| E3 validate existing | — broker error only | n/a | n/a |
| E4 health | M own `IHealthContributor`, no ping | O(2) `IsReady` | O `IsReady` |
| E5 memos | O(~10); confirm queue `int.MaxValue` | O(~20) routes; byte budget | O(15) |
| E6 connection | M one connection, auto-recovery, discovery | n/a | S multiplexer |
| F1 scoping | M mesh id into names | — | M mesh id |
| F3 serialization | M bytes pre-serialised; own content type | †S `CommunicationWireCodec.Encode` | M |
| F4 failure mapping | M return → NoRoute, timeout → Unavailable; redacted | O(~20) NoRoute / Unavailable | M → Unavailable |
| F5 options, `auto` | M `auto` → null; default creds `koan/koan` | S backlog bytes | M |
| F7 env reads | M **`RABBITMQ_URL` read directly** | — | — |
| M1 publish | O(~70) confirms, mandatory, window 128 | O(~20) one offer per target | O(~34) timeout |
| M2 consume | M manual ack, prefetch 32, 1 per channel | O(~50) one sequential reader per binding | O(~29) pump |
| M3 topology | O(~90) | M | O |
| M4 envelope, limit | O(~25) properties + signature; limit †S layer | — | — |
| M5 retry, DLQ | O(~20) quorum delivery limit 5 → DLQ | — failed settles | — |
| M6 dedupe | — MessageId set, never read | — | — |
| M7 recovery | M client auto-recovery | n/a | — pump failure permanent |
| M8 signing | O(~30) HMAC-SHA256, fixed-time compare | O(1) HostTrusted | — |

† In-process F3: the layer serialises before the adapter sees bytes (`src/Koan.Communication/Runtime/CommunicationWireCodec.cs:46-47`);
`SnapshotCopy` follows from the byte payload. RabbitMq M4 limit: the adapter only declares `MaxPayloadBytes`
(`RabbitMqCommunicationAdapter.cs:68`); the layer enforces it (`TransportCoordinator.cs:70`).

## Same question, different meaning

**Storage**

- **Key validation.** Local trims, normalises `\`, rejects empty, `.`, `..`, reserved and control characters and
  checks containment (`src/Connectors/Storage/Local/LocalStorageProvider.cs:144-164, :129-142`). S3 sends the key
  unchanged (`src/Connectors/Storage/S3/S3StorageProvider.cs:85`). The layer validates only scope particles
  (`src/Koan.Storage/Keys/StorageKeyParticleFormatter.cs:21`). The same key is legal on S3 and refused on Local.
- **Container name.** Local uses the container raw as a path segment, containment-checked, not sanitised
  (`Local:131, :222`). S3 prepends the app code read from `AppHost.Identity` at request time and writes it back
  into the options singleton (`S3:580-599`). The physical name is decided by the adapter on both.
- **Delete of an absent object.** Local `false` (`Local:96`); S3 `false` after a HEAD (`S3:329`); Replicated
  always `true` (`src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:211`).
- **Not found.** Local lets `FileNotFoundException` escape from `OpenRead` (`Local:69`); S3 maps SDK types and
  HTTP status (`S3:133`); Replicated matches exception message text (`Replicated:595-611`).
- **Content type.** Local discards it (`Local:43`; `Head` returns null at `:115`); S3 stores and returns it
  (`S3:88, :361`); Replicated drops it on the durable copy (`Replicated:396, :541`).
- **List prefix.** Local `StartsWith` ordinal **ignore-case** (`Local:198`); S3 native prefix, case-sensitive
  (`S3:484-485`); Replicated `StartsWith` ordinal (`Replicated:296`).
- **Range past end.** Local throws `ArgumentOutOfRangeException` even for an empty file (`Local:80-81`); S3 maps
  416 but returns empty for an empty object after an extra HEAD (`S3:153-154`).
- **Container provisioning.** Local always creates on write (`Local:46`); S3 only when `AutoCreateBuckets`
  (`S3:425`); a write to a missing bucket succeeds on one and fails on the other.

**Cache**

- **Tag case.** Memory indexes tags `OrdinalIgnoreCase` (`src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:30`);
  Sqlite stores them `COLLATE NOCASE` (`src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:39, :283`);
  Redis dedupes case-insensitively per write but keys the tag set verbatim
  (`src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:335, :405`), so `Users` and `users` are two sets.
- **Touch with a null TTL.** Sqlite clears the expiry: the entry never expires (`Sqlite:241`). Memory and Redis
  re-run `Set` with `AbsoluteTtl = null` and keep sliding and stale options (`Memory:146-155`, `Redis:161`).
- **Expired entries.** Memory and Redis evict natively; Sqlite deletes only when the key is read
  (`Sqlite:115-125, :264-268`), with no sweeper, so unread entries stay in the file.
- **Key namespace.** Redis prefixes keys and tags with a configured and an instance prefix (`Redis:403-405`);
  Memory and Sqlite use the scoped `CacheKey` verbatim (`Memory:52`, `Sqlite:96`). Two apps sharing a Sqlite file
  share keys; two sharing a Redis do not.
- **Corrupt entry.** Redis logs, deletes and returns a miss (`Redis:76-81`); Sqlite returns a value with a null
  runtime type when `Type.GetType` fails, without logging (`Sqlite:105`).
- **Stored runtime type.** Sqlite persists `AssemblyQualifiedName` (`Sqlite:198`); Redis persists its envelope
  model; Memory keeps the object.

**Messaging**

- **Lanes.** In-process carries all four (`src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:25-30`);
  RabbitMq omits `Events` (`src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:33-38`); Redis
  coherence carries `FrameworkBroadcasts` only (`RedisCacheCommunicationAdapter.cs:49`).
- **No receiver.** In-process throws `NoRoute` for a non-Events lane with no binding (`InProcess:99-102`);
  RabbitMq learns it from a mandatory return (`RabbitMq:195`).
- **Settlement.** In-process reports `SettlementObservable: true` (`InProcess:106`); RabbitMq `false`
  (`RabbitMq:219`).
- **Failed delivery.** In-process settles failed once (`InProcess:213-227`); RabbitMq group queues redeliver up
  to 5 times then dead-letter, node queues drop (`RabbitMq:428, :552`).
- **Overload.** In-process fails new offers past a byte budget (`InProcess:276-304`); Redis coherence drops the
  newest message when its ingress channel is full (`RedisCacheCommunicationAdapter.cs:86-96`); RabbitMq's
  confirm queue is unbounded (`Publishing/PublisherConfirmWindow.cs:19`).
- **Ingress trust.** In-process `HostTrusted`; RabbitMq `Authenticated` with HMAC verify (`RabbitMq:67, :480-489`);
  Redis coherence sets none, so `Unverified` by default, with no signing.
- **Message identity.** Both RabbitMq and in-process declare `MessageIdentity`; neither reads `MessageId` on
  receive (`RabbitMq:173`, `InProcess` G3).

## Offered and not used

| Shared type | Used by | Implemented alone by |
|---|---|---|
| Capability interfaces (`IStatOperations`, `IListOperations`, ...) | all three storage providers | — but each also declares the matching `StorageCaps` value, and `StorageService` requires both (`:149, :182, :226`) |
| `MaxPayloadBytes` descriptor limit | RabbitMq | in-process and Redis coherence leave it unset |
| `Koan.Core.Redaction.DeIdentify` | RabbitMq (`RabbitMq:143-145`) | S3 logs up to 4 KB of upstream body (`S3:772-776`) with no redaction call reported |
| Health contributor | RabbitMq own `IHealthContributor` | no storage or cache store has a probe; no family has a shared health base (data has `DataAdapterHealthContributorBase`) |
| Service discovery (`ServiceDiscoveryAdapterBase`, `AwsEmulatorDiscovery`) | RabbitMq, S3 | Redis cache takes an injected multiplexer; Local and Sqlite have path defaults |
| `IKeyedLeaseGate` single flight | `CacheClient` | Redis persists `SingleflightTimeout` in its envelope and never reads it (`RedisCacheEnvelope.cs:65`) |
| Key-scope particles (`StorageIdentityPlan`, `CacheIdentityPlan`) | the layers | S3 adds an app-code bucket prefix; Redis adds key and instance prefixes; RabbitMq adds the mesh slug |

## Irreducible per adapter

What a thin adapter would still contain (merged G1).

- **Local storage:** SHA-1 two-byte shard directory (`Local:166-171`); temp file + `File.Move(overwrite)`
  (`:47, :56`); `FileOptions` and share modes (`:50, :69`); invalid file-name character set (`:17, :160`); file
  ETag formula (`:114`).
- **S3:** MinIO put/get/stat/remove/copy/bucket calls (`S3:83, 340, 368, 393, 460`); SDK presign and SigV4
  1 s–7 d limits (`:606, 620`; constants `:35-36`); raw HTTP Range request as emulator workaround (`:118-128`);
  206/404/416 vocabulary (`:135-151`); SDK not-found exception types (`:239-250`); folder-marker rule (`:492`);
  Moss presign contract (`:657, 717-723`); endpoint/TLS for the builder (`:534-553`); emulator file layout
  (`Discovery/S3EmulatorAdoption.cs:43-50`).
- **Replicated:** none store-specific; its G1 is local file mechanics for its manifest and journal
  (`StorageManifest.cs:126-129`, `SyncJournal.cs:52`). It is a layer feature, not a store.
- **Redis cache:** `StringGetDelete`, `StringSet` with expiration (`Redis:125, 294`); Lua tag-index script with
  `PTTL/SADD/PEXPIRE/PERSIST` (`:321, 353`); `SetScan` (`:209`); pub/sub subscribe/publish with literal
  channels (`RedisCacheCommunicationAdapter.cs:47, 133, 236`).
- **Sqlite cache:** `INSERT ... ON CONFLICT DO UPDATE` (`Sqlite:178-194`); `INSERT OR IGNORE` (`:219`);
  `NOCASE`, FK cascade, WAL and `table_info` pragmas (`:39, 41, 313, 325, 336-349`); connection-string builder
  and `ClearPool` (`:397-404, :298`); `"O"` timestamp text (`:415-425`).
- **Memory cache:** `IMemoryCache` get/set/remove and entry options (`Memory:52, 110-119, 130`); post-eviction
  callback (`:120-128`).
- **RabbitMq:** direct durable exchanges (`RabbitMq:114-127`); quorum-queue arguments
  (`:548-557`); confirm channel options (`:105-112`); `BasicPublish` mandatory/persistent (`:172, 185-190`);
  `PublishException.IsReturn` (`:195`); ack/nack/reject (`:418-428`); `BasicQos` (`:316`); consumer
  (`:360-362`); connection factory recovery (`:87-95`); exclusive auto-delete node queues (`:322-327`); AMQP
  userinfo and Aspire key in discovery (`Discovery/RabbitMqDiscoveryAdapter.cs:41, 51-56`).
- **In-process:** `System.Threading.Channels` single-reader queue (`InProcess:259-265`); `Task.Run` handler
  isolation (`:186`).

## Candidates

Observations for the consultant, not decisions.

**Storage**

- `mandate` — Object-key grammar (normalise separators, reject `.`/`..`/control characters, containment) owned
  by the storage layer; today Local only. Affects Local, S3, Replicated.
- `mandate` — Not-found meaning per verb (`OpenRead` throws one Koan exception; `Delete` false; `Head` null);
  replaces Local's native throw, S3's BCL mapping, Replicated's message matching. All three.
- `mandate` — Content type and ETag round-trip, or a declared absence. Local, Replicated.
- `mandate` — List prefix comparison is ordinal case-sensitive. Local.
- `contribution point` — Physical container name issued by the layer (ARCH-0151 §7); app-code prefix becomes a
  particle instead of `S3:580-599`. S3, Local.
- `capability` — Retire `StorageCaps` values in favour of the interfaces already present; `Seek` and
  `SequentialRead` have no interface yet. All three.
- `tool` — Range clamping and 416/empty-object meaning in the layer around `OpenReadRange`. Local, S3.
- `init step` — Container provisioning as a layer step with a provider primitive (`EnsureContainer`), with
  auto-create as layer policy. Local, S3.
- `tool` — Shared bounded upstream-body capture with redaction for HTTP-backed providers (S3 handler, 139 lines).
- `capability` — Conditional write (`If-None-Match`/ETag) absent everywhere; S3 could implement it natively.

**Cache**

- `mandate` — Expiry arithmetic (absolute, sliding, stale ceiling, `AllowStaleFor`) computed once in the layer
  and handed to the store as finished instants; today three copies (`Memory:55-133`, `Sqlite:115-169`,
  `Redis:92, 298, 386`).
- `mandate` — Tag normalisation and case rule in the layer (three copies, Redis differs). All three.
- `mandate` — `Touch(null)` meaning. Sqlite.
- `mandate` — A corrupt entry is a logged miss. Sqlite.
- `capability` — Sliding expiry, tags and stale serving are mechanisms; the layer could emulate instead of
  `Require` (`LayeredCache.cs:235-247`). All stores.
- `tool` — Expired-entry sweep for stores without native TTL. Sqlite.
- `contribution point` — Key and tag namespace prefix issued by the layer instead of Redis's own prefixes
  (`Redis:403-405`). Redis, Sqlite.
- `capability` — Bulk get/set/remove interfaces; the contract has none.
- `tool` — Store health probe contract. All three.

**Messaging**

- `tool` — Adapter lifecycle state machine (start once, ready, stop with bounded wait, dispose order) as a base
  or helper; three copies (~76 + ~20 in-process, ~64 + ~24 + ~25 RabbitMq, ~50 Redis coherence).
- `mandate` — Overload meaning (fail, drop, or back-pressure) per assurance level. All three.
- `mandate` — `IngressTrust` must be declared, not defaulted. Redis coherence.
- `capability` — Replace `[Flags] CommunicationAdapterCapabilities` with small interfaces; `MessageIdentity`
  is declared by two adapters and acted on by neither.
- `tool` — Signing and verification (HMAC, fixed-time compare) as a layer tool for any `Authenticated` adapter.
  RabbitMq today; Redis coherence would need it.
- `tool` — Topology name hashing/slugging from the mesh id. RabbitMq, Redis coherence.
- `mandate` — Environment-variable reads go through options (`RABBITMQ_URL` at `RabbitMqDiscoveryAdapter.cs:36`).

## Spec adoption

| Shared spec | Where | Adapters that run it |
|---|---|---|
| `CacheAdapterConformanceSpecs` (7 tests: set/get, miss, exists, overwrite, independence, idempotent remove, typed round-trip) | `tests/Suites/Cache/AdapterSurface/Koan.Cache.AdapterSurface.TestKit/CacheAdapterConformanceSpecs.cs:13` | Memory, Sqlite via `CrossEngineCacheBehaviorSpecBase` (`tests/Suites/Cache/CrossEngine/.../Specs/CrossEngineCacheBehaviorSpecBase.cs:12`). **Redis does not**: its 5 test files derive from no shared base |
| `S3ProviderConformanceSpecs` | `tests/Suites/Storage/Koan.Storage.Connector.S3.Tests/Conformance/S3ProviderConformanceSpecs.cs` | S3 only (oracle and AWS emulator). It lives in the S3 test project, not a storage kit; Local and Replicated have no conformance base |
| Communication adapter kit | — none | RabbitMq tests derive from no shared base; `tests/Suites/Cache/Coherence.Messaging` and `Coherence.InMemory` hold no `.cs` files |

## Confidence

- **Spot-checked rows (24, all correct):** Local S3/ETag, G1 shard, S6 delete; S3 D1/F1 bucket prefix, F6 body
  logging, S2 key passthrough; Replicated F4 message matching, G3 eviction container, S1 delete `true`; Redis K7
  corrupt entry, K6 prefixes, G3 `TagIndexCapacity` unread; Sqlite A4 caps, `Touch` null, F4 single catch;
  Memory K2 expiry options, K3 callback order, coherence `Required` throw; RabbitMq M8 fixed-time compare, M5
  delivery limit, F7 `RABBITMQ_URL`; in-process A4 descriptor, E4 `IsReady`, M1 `NoRoute`.
- **Adapters redone:** none.
- **Resolved by the manager (†):** in-process F3, RabbitMq M4 limit.
- **Remaining `UNSURE`:** Memory K3 — whether `IMemoryCache`'s post-eviction callback for a replaced entry runs
  before or after `IndexTags` (`MemoryCacheStore.cs:120-131`); the order is inside
  `Microsoft.Extensions.Caching.Memory`, not in this tree.
- **Not examined:** retry and multipart inside the MinIO SDK; recovery internals of the RabbitMQ client.
