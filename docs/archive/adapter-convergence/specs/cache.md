---
type: GUIDE
domain: cache
title: "Layer spec: cache"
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

# Layer spec: cache

Method: [README](README.md). Parent: [core](core.md). Evidence:
[SCM](../inventory/storage-cache-messaging.md), [S](../inventory/core-needs-infra.md), `raw/cache-*.md`.
`M` = `src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs`; `Q` = `src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs`;
`R` = `src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs`; `LC` = `src/Koan.Cache/Topology/LayeredCache.cs`.

## 1. Scope and chain

core → cache → Memory (built-in), Sqlite, Redis. The layer is `Koan.Cache.Abstractions` and `Koan.Cache`. It already
owns reads, writes, layering, serialization to `CacheValue`, single flight (`IKeyedLeaseGate`, kept as it is), key
scoping (`CacheIdentityPlan`) and tag invalidation (SCM "Layer today"). What each store still owns, and the layer
takes here: expiry arithmetic, the stored envelope, tag normalisation, and its key namespace.

Redis's coherence transport (`RedisCacheCommunicationAdapter`) is a messaging adapter and is specified in
[messaging](messaging.md).

## 2. What an adapter is, after

```csharp
sealed class RedisCacheStore : ICacheStore,      // four members; values only the layer builds
    ITagIndex                                    // capability
{
    // from core: Profile (placement, durable, key grammar), Probe, FailureMap; route from Koan.Redis (core 5.4)
    ValueTask<CacheRecord?> Read(CacheKeyName key, CancellationToken ct);            // bytes + RemoveAt
    ValueTask Write(CacheKeyName key, ReadOnlyMemory<byte> record, CacheDeadline? removeAt, CancellationToken ct);
    ValueTask Expire(CacheKeyName key, CacheDeadline? removeAt, CancellationToken ct);
    ValueTask<bool> Remove(CacheKeyName key, CancellationToken ct);
}
```

The record is opaque bytes built by the layer's codec (T1). `RemoveAt` is the one instant a store honours: the end
of the stale window if there is one, otherwise the end of freshness. The layer builds it as a `CacheDeadline`: the
instant on the host clock and the same instant as a duration, for a backend that expires by duration; a store never
reads a clock. `Exists`, `Touch` and `EnumerateByTag` leave
the contract (`Koan.Cache.Abstractions/Stores/ICacheStore.cs:21`): the layer answers `Exists` from `Read`, `Touch`
from `Read` + `Write`, and tags through `ITagIndex` or its own index.

| Adapter | Keeps (SCM "Irreducible") | Lines today → kept |
|---|---|---|
| **Memory** | `IMemoryCache` get, set, remove; `AbsoluteExpiration` from `RemoveAt` (`M:110-119`) | 243 → ~60 |
| **Sqlite** | one table `(key, record BLOB, remove_at)` with `ON CONFLICT` upsert (`Q:178-194`); tag table with FK cascade and `INSERT OR IGNORE` (`Q:39-47, :219`); WAL and FK pragmas (`Q:313, :325`); connection builder and `ClearPool` (`Q:397-404, :298`); `RemoveExpired` | 508 → ~220 |
| **Redis** | `StringGet`, `StringSet` with expiry, `StringGetDelete` (`R:125, :294`); `EXPIRE`/`PERSIST`; tag-index Lua with `SADD`/`PEXPIRE` (`R:321-353`); `SetScan` (`R:209`) | 702 store package → ~260 |

Removed from Redis: envelope models and converter (`RedisCacheEnvelope.cs` 121, `RedisCacheJsonConverter.cs` 29,
unused `RedisCacheSerializerContext`), expiry and sliding code (~58, `R:92, :298, :386`), prefixes (25, `R:403-412`),
tag normalisation. From Sqlite: content-kind, runtime-type, sliding and stale columns and their arithmetic (~80,
`Q:115-169`), legacy tag migration (`Q:333-371`, 39 lines; old rows are unreadable, see the Record mandate), tag parsing fallback (`Q:430-443`). From
Memory: its envelope, expiry arithmetic (~45, `M:55-133`) and tag index (~50, moved to T3).

## 3. Mandates

| Mandate | Rule | Changes | Proved by |
|---|---|---|---|
| Expiry | The layer computes fresh-until, stale-until, the sliding window and `RemoveAt` (T2). A store keeps a record no longer than `RemoveAt` would let a reader see it; the layer rechecks `RemoveAt` on every read and treats a passed instant as a miss. | all three lose their arithmetic | `ExpiryMeaning` (new) |
| Sliding | On a fresh hit of a sliding entry the layer calls `Expire` with the new instant. | Memory (native sliding, `M:116-117`); Sqlite (column recompute, `Q:127-137`); Redis (rewrite on read, `R:298-320`) | `SlidingMeaning` (new) |
| `Touch(null)` | Removes the absolute expiry and keeps sliding and stale settings. | Sqlite (clears all expiry, `Q:241`) | `TouchMeaning` (new) |
| Record | Stores the bytes they were given and return them unchanged with `RemoveAt`. A record the layer cannot decode is logged once per key, removed, and served as a miss. A record in the format before this layer is unreadable in the same way: a cache may be cold, so nothing is migrated. | Sqlite (unresolvable runtime type returns a value with a null type, `Q:105`; its legacy migration goes); Redis (already a miss, `R:76-81`) | `UnreadableRecord` (new) |
| Tags | The layer normalises: trim, drop blank, distinct, lower-cased invariant (T3). Stores compare ordinally. | Redis (keys tag sets verbatim, `R:335, :405`: `Users` and `users` were two sets) | `TagCase` (new) |
| Namespace | Every physical key and tag-index key is a `CacheKeyName` (new) issued by the layer: scope particles (exists) and the host namespace particle (T4). | Redis (own `KeyPrefix`, `TagPrefix`, `InstanceName`, `R:47-49`); Sqlite and Memory gain the host particle (a shared Sqlite file no longer shares keys between apps) | `NamespaceIsolation` (new) |
| Store failure | Classified by `FailureMap` (core 5.8). No cache call fails because the store did: a read is a miss, a write or remove is dropped, the node goes degraded and one warning is raised (section 12). | Sqlite and Redis throw raw today (SCM Matrix F4) | `FailureClassification` (core) |

## 4. Capabilities

`CacheCaps` goes (core 4). `SlidingExpiration`, `BoundedStaleServing` and `BinaryPayload` become nothing: the layer
does all three for every store, so the `Require` refusals in `LC:235-247` go. `Persistent` is read nowhere and goes;
"survives a restart" becomes profile data shown in facts.

| Interface | Kind | Limit members | Fallback | Has it |
|---|---|---|---|---|
| `ITagIndex` (new) — `Index(key, tags, removeAt)`, `Keys(tag)`, `Unindex(key, tags)` | mechanism on a Local-placement store; guarantee on a Remote one (another node's keys) | — | the layer's in-process index (T3). On a Remote store: proceed, warn once that tag invalidation reaches only keys this node wrote, and record the degraded route in facts | Sqlite, Redis |
| `IExpirySweep` (new) — `RemoveExpired(DateTimeOffset now)` returns a count | mechanism | — | records past `RemoveAt` stay until read (the layer's read check still hides them) | Sqlite (`Q:115-125` today removes on read only) |

Memory implements neither: `IMemoryCache` removes natively and the in-process index is exact for it.

## 5. Tools

| Tool | Replaces | Adapter still supplies |
|---|---|---|
| T1 `CacheRecordCodec` (new) — a versioned binary header (the expiry plan: sliding window, stale window, sliding bound, Local TTL; the tags; the content kind) and the `CacheValue` payload bytes unchanged. Freshness is not stored: it is `RemoveAt` less the stale window, so moving `RemoveAt` moves it. No runtime type: the reader names the type it asks for | Redis envelope models and converter (150, `RedisCacheEnvelope.cs`, `RedisCacheJsonConverter.cs:45-50`); Sqlite kind, type and expiry columns and hit assembly (`Q:139-156, :196-199`); Memory `CacheEnvelope` (`M:226-232`) | storing bytes |
| T2 `CacheExpiryPlan` (new) — fresh-until, stale-until, `AllowStaleFor` opt-in, sliding refresh, `RemoveAt`; on core's `TimeProvider` | three copies: `M:55-81, :84-133` (~45), `Q:115-137, :164-169` (~33), `R:92, :298-320, :386-400` (~58) | honouring `RemoveAt` |
| T3 Tag rule and in-process tag index (new home of `M:177-224`, with its capacity) | three normalisations (`M:96-102`, `Q:215-223`, `R:335`); Memory's index (~50) | `ITagIndex` where it has one |
| T4 `CacheKeyName` (over core 5.7 and `CacheIdentityPlan`) with a host namespace particle | Redis prefixes (`R:403-412`, 25) | key grammar as profile data |
| T5 Sweep scheduling on core's `AdapterWorker` | — (none today) | `IExpirySweep.RemoveExpired` |
| `IKeyedLeaseGate`, `CacheClient`, `LayeredCache`, serializers, `CacheIdentityPlan` (exist) | — | — |

## 6. Contribution points

| Point | Receives | Answered by |
|---|---|---|
| Key and tag scope particles (exists, `CacheIdentityPlan.cs:27-57`) | entity type, scope values | tenancy and partition modules |
| Host namespace particle | host identity | the layer (T4) |

## 7. Initialization steps

| Tier | Memory | Sqlite | Redis |
|---|---|---|---|
| Compose | — | `LocalRoute` (core 5.4), default `.koan/cache/cache.db` (`Infrastructure/Constants.cs:12`) | route from `Koan.Redis` (core 5.4); `InstanceName`, prefixes go |
| Reach | — | open the file | `PING` |
| Validate | — | schema matches the record table (replaces the one-column check, `Q:333-352`) | — |
| Provision | — | tables, indexes, WAL, through core's gate (`Q:301-331`) | — |

**Coherence** is a node, not a startup check. `CoherenceCoordinator` (exists) depends on a communication node that
carries `FrameworkBroadcasts` to every node (core 5.2):

| `CoherenceMode` | Dependency | Result when only the in-process broadcaster exists |
|---|---|---|
| `Required` | required | the cache node is unavailable, reason "missing dependency", with the correction the startup throw gives today (`CoherenceCoordinator.cs:49-55`) |
| `AutoDetect` | optional | the cache node is degraded; facts say L1 is bounded by its TTL only |
| `Disabled` | none | — |

## 8. Catalog slot

On the cache node: the elected local and remote routes (exists, `CacheTopology`) and the bound capabilities. On the
coherence node: the dependency's state.

## 9. Specs

- **Kit:** `CacheAdapterConformanceSpecs` (exists, 7 specs,
  `tests/Suites/Cache/AdapterSurface/Koan.Cache.AdapterSurface.TestKit/CacheAdapterConformanceSpecs.cs:13`). Memory and
  Sqlite run it; **Redis does not** (SCM "Spec adoption") and becomes owed. Paid in cache K3: all three run it.
- **Mandate specs, every store:** `ExpiryMeaning`, `SlidingMeaning`, `TouchMeaning`, `UnreadableRecord`, `TagCase`,
  `NamespaceIsolation`; plus core's `ProbeContract`, `NameLimits`.
- **Capability specs:** `ITagIndex` (a tag's keys outlive no record; `Unindex` on overwrite); `IExpirySweep` (count
  returned, nothing fresh removed). Paid in cache K5: the kit method, and the sweep worker's clock and drain.
- **Fallback specs:** `ITagIndex` hidden on Sqlite: invalidation by tag still exact in one process.
- **Coherence:** `CoherenceDependency` (new): the three modes above with and without a node-broadcast provider.
  Paid in cache K6, with a carrier that is down too.

## 10. Removed

`CacheCaps`; `ICacheStore.Fetch`, `Set`, `Exists`, `Touch`, `EnumerateByTag` as store members; `CacheFetchResult` as a
store result (stays as the layer's); `LayeredCache` `Require*Capabilities`; Redis `RedisCacheEnvelope`,
`RedisCacheJsonConverter`, `RedisCacheSerializerContext`, options `KeyPrefix`, `TagPrefix`, `InstanceName`,
`TagIndexCapacity` (declared, read nowhere, `RedisCacheAdapterOptions.cs:22`); Memory `CacheEnvelope` and tag index;
Sqlite expiry columns; the coherence startup throw.

## 11. Order of work

1. Core steps 1, 2, 5 (memo, failure kinds, node graph), `LocalRoute`.
2. T1 and T2 in the layer, behind today's `ICacheStore`: prove the arithmetic on **Memory** first; nothing else changes.
3. The new four-member contract, T3 and T4; **Memory** and **Sqlite** prove it (both run the kit today).
4. Redis on the kit for the first time; `ITagIndex` on Redis and Sqlite.
5. Coherence as a node dependency, after messaging moves the Redis transport ([messaging](messaging.md) step 4).

## 12. Decisions

Decided by the owner on 2026-12-02: the application keeps working on a degraded cache. A store failure
(unreachable, timeout) never fails a cache call, on a read or on a write.

| Call | On a store failure |
|---|---|
| Read | A miss. |
| Write | Dropped; the caller's value is returned as computed. |
| Remove, tag invalidation | Dropped, and remembered (below). |
| Any | The node goes degraded with the failure's reason, and one warning is raised, at boot if the store is down then. |

**A lost invalidation is repaired, not thrown.** A remove the store never received would let the cache serve a
replaced value once it returns. The layer closes that by shape:

- While the node is degraded, the layer keeps a bounded list of the removes it could not deliver, and replays
  them when the node recovers, before it serves a read from the store.
- If the list overflows, recovery bumps the cache's generation instead, so every earlier record reads as a miss
  once.

Another instance that never lost its connection can read a stale record during the outage. That window is
bounded by the record's expiry, and the warning says so.
