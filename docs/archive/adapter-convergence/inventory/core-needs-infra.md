---
type: ASSESSMENT
domain: architecture
title: "Core adapter layer: what storage, cache and messaging need"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: classification drawn from storage-cache-messaging.md and its raw reports, plus a read of Koan.Redis for connection sharing; no recommendations beyond the classification
---

# Core adapter layer: needs of storage, cache and messaging

Source: [storage-cache-messaging.md](storage-cache-messaging.md) (cited `SCM §section`) and `raw/{storage,cache,messaging}-*.md`.
Adapters: storage Local, S3, Replicated; cache Redis, Sqlite, Memory; messaging RabbitMq, in-process, Redis coherence.
Each cell: **need** · copies today · what this family needs beyond the wording of `specs/data.md` §13.

## Data §13 items

| Item | Storage | Cache | Messaging |
|---|---|---|---|
| Bounded async single-flight memo | **yes** · 1: S3 per-bucket attempt cache, unbounded (`S3StorageProvider.cs:36`) · per-container "ensured" verdict that expires on failure (`S3:416-471`) | **differently** · 0 in stores; the layer has its own `IKeyedLeaseGate` for `GetOrAdd` (`Koan.Cache/Stores/CacheClient.cs:34, :136`) · a keyed lease with a timeout around a user factory, not a memo of values; one primitive or two | **no** · 0; routes are built once at `Start` (`InProcessCommunicationRuntime.cs:75-80`) |
| Dependency graph, node states, init pipeline | **yes** · 3: S3 bucket on first write (`S3:425`), Local container on write (`LocalStorageProvider.cs:46`), Replicated fire-and-forget `Initialize` (`ReplicatedStorageProvider.cs:60`) · a decorator node (Replicated) that depends on two provider nodes | **yes** · 2: Sqlite first-use schema under a lock (`SqliteCacheStore.cs:301-331`); coherence fails startup when only the built-in broadcaster exists (`CoherenceCoordinator.cs:49-55`) · a node that depends on another family's node (cache → Communication) | **differently** · 3 start/stop state machines (`InProcess:65-140`, `RabbitMqCommunicationAdapter.cs:81-150, 222-285`, `RedisCacheCommunicationAdapter.cs:67`) · states past "ready": started once, stopping with a bounded drain, stopped, failed for good (Redis pump `:214`) |
| Capability binding by interface | **yes** · 3 declare both `StorageCaps` values and the interfaces; the layer checks both (`Koan.Storage/StorageService.cs:100, 149, 182, 226`) · `Seek`, `SequentialRead` have no interface yet | **yes** · 3 `Describe(CacheCaps)` with no interface (SCM §Matrix A4) · limits as members (tag index capacity: Memory reads it, Redis declares and never reads, `RedisCacheAdapterOptions.cs:22`) | **differently** · 3 `[Flags]` descriptors read by `CommunicationRouter.cs:487, 503` · ordered levels and lists, not on/off: lanes, `Assurance`, `IngressTrust`, `SettlementObservable`, `MaxPayloadBytes` (already a member the layer enforces, `TransportCoordinator.cs:70`) |
| Connection resolution, discovery, one `auto`, bounded client cache | **yes** · 1: S3 lazy client under a lock + raw `HttpClient` + presign client (`S3:504-560`), emulator adoption via `Shared/Aws` · one provider may hold several clients per route; a path-based provider (Local) has no connection but resolves a base directory | **yes** · Redis via `Koan.Redis` (bounded at 128 endpoints, `Koan.Redis/Connections/RedisConnectionProvider.cs:11-14`); Sqlite resolves a file path (`src/Koan.Cache.Adapter.Sqlite/Infrastructure/Constants.cs:12`) · same as storage: a path is a connection | **yes** · 1: RabbitMq own discovery, `auto` → null (`Discovery/RabbitMqDiscoveryAdapter.cs:59-60`) · a long-lived connection with broker-side auto-recovery (`RabbitMq:91-93`); evicting it must not close live consumers |
| One probe contract | **yes** · 0 probes in all three (SCM §Matrix E4) | **yes** · 0 store probes; layer `CacheHealthCheck` only | **yes** · 1: RabbitMq health from flags, no ping; its discovery probe opens a full connection per validation (`Discovery:25-27`) · readiness means "consumers bound", distinct from "broker reachable" |
| HTTP client: retry scope, timeout, bounded capture with redaction | **yes** · 1: S3 diagnostic handler 139 lines logging ≤4 KB body (`S3:751-889`) · signed URLs must never be captured (S3 uses a second client without the handler, `S3:557-559`); range responses stream, not buffered | **no** · 0 | **no** · 0 |
| Credential resolution | **yes** · 1: S3 keys from options or emulator adoption (`Discovery/S3EmulatorAdoption.cs:16-52`) | **no** in adapters · Redis credentials live in `Koan.Redis` | **yes** · 1: RabbitMq defaults `koan/koan` from raw configuration (`Discovery:49-50`), `RABBITMQ_URL` (`:36`) · a credential reused as a signing key (HMAC key from broker password, `RabbitMq:464-472`) |
| Name composition with declared limits | **yes** · 3: Local shard path (`Local:129`), S3 `prefix-container` (`S3:580-599`); layer already composes keys with `IdentifierComposer` (`Identity/StorageIdentityPlan.cs:13`) · bucket grammar (length, lowercase) and path segments as composition targets | **yes** · 1: Redis key and tag prefixes (`RedisCacheStore.cs:403-405`); layer `CacheIdentityPlan` · none beyond data | **yes** · 2: RabbitMq slug + hashes + `.v4` (`RabbitMq:532-584`), Redis coherence SHA-256 channel (`:233`) · hashing an unbounded part to a fixed width, and a version particle |
| Failure classification from native codes | **yes** · 3: S3 type/status (`S3:133`), Replicated message text (`Replicated:595-611`), Local native passthrough (`Local:69`) · not-found as a class every verb maps | **yes** · 0 mapped; Sqlite and Redis throw raw (SCM §Matrix F4) · a class the layer can treat as a miss | **differently** · 3 map to `CommunicationAdapterException` `NoRoute`/`Unavailable` (`RabbitMq:195-217`) · already a shared two-kind exception; ingress authentication failure has no kind (`RabbitMq:418`) |

## Parts not in §13

| Part | Copies today | Other family plausibly needs it | Placement |
|---|---|---|---|
| Stream transfer with bounded buffering (seekable vs not, hash while streaming, pipe producer) | 4: `StorageService.cs:23-95`, Local range slice (`Local:85`), S3 pipe (`S3:178-327`), Replicated pull-through (`Replicated:530-567`) | AI attachments | core |
| File path under a base directory (relative-to-what, containment, default `.koan/...`) | 3: Local (`Local:129-142, 220-232`), Replicated `.Koan` state (`Replicated:56`), Sqlite cache path (`SqliteCacheStore.cs:400`) | data Json and file-backed SQL stores | core |
| Object-key grammar (separators, `.`/`..`, reserved characters) | 1: Local (`Local:144-164`) | no | storage layer |
| JSON options source for adapter-owned documents | 2: Redis uses `JsonDefaults` (`RedisCacheJsonConverter.cs:50`), Replicated hard-codes (`StorageManifest.cs:15`) | data (`EntityJsonSerialization`) | core |
| Envelope shapes (cache entry, wire envelope) | cache layer `ICacheSerializer` + Redis envelope; messaging `CommunicationWireCodec.cs:40` | no; each is family meaning | family layers |
| Background worker hosting: start once, stop with bounded wait, dispose order | 4: three messaging adapters (row above) + Replicated sync loop and 3 s dispose wait (`Replicated:337-378, 615`) | data readiness retry (ARCH-0151 §6) | core |
| Retry schedule with backoff and attempt limit | 2: Replicated journal, every 5 s, no limit (`Replicated:368-372`); RabbitMq reconnect 5 s (`RabbitMq:93`) | data "could not right now" retry | core |
| Redelivery and dead-letter policy | 1: RabbitMq delivery limit 5 → DLQ (`RabbitMq:552`); in-process settles failed | no | messaging layer |
| Expiry arithmetic (absolute, sliding, stale ceiling) | 3: Memory, Sqlite, Redis (SCM §Candidates, cache) | data key-value expiry (`specs/data.md` §14 key-value 1) | core, or a tool data and cache both consume |
| Tag normalisation and index | 3: Memory, Sqlite, Redis | no | cache layer |
| Bounded in-memory queue and overload rule (fail, drop newest) | 2: in-process byte budget (`InProcess:276-304`), Redis coherence drop-newest (`:86-96`) | no | messaging layer |
| Signing and fixed-time verification | 1: RabbitMq HMAC (`RabbitMq:474-489`) | auth (signature and token comparison, W2) | core |
| Range read meaning (clamp, 416, empty object) | 2: Local (`Local:73-91`), S3 (`S3:109-176`) | no | storage layer |
| Content hash on write | 1: `StorageService.cs:28-52` | no | storage layer |

## Redis connections today

- **Redis as data store:** `IRedisConnectionProvider.GetConnection(connectionString)` (`src/Connectors/Data/Redis/RedisAdapterFactory.cs:97, 114`), so it shares the `Koan.Redis` multiplexer for the same connection string. Its candidate probe opens and disposes its own connection (`:42`).
- **Redis as cache:** the injected `IConnectionMultiplexer` singleton, which `Koan.Redis` resolves as its default connection (`src/Koan.Redis/Initialization/RedisModule.cs:44-45`). The coherence transport uses the same instance.
- **Redis as vector store:** `IRedisConnectionProvider` through `RedisVectorRoute.Resolve` (`src/Connectors/Data/Vector/RedisVector/RedisVectorVectorAdapterFactory.cs:17, 57`).
- **Net:** all three share one multiplexer per connection string, held by `Koan.Redis` (at most 128 endpoints). None builds its own, except the data adapter's throwaway probe connection.
