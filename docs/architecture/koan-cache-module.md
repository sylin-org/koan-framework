---
type: ARCHITECTURE
domain: cache
audience: [architects, maintainers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: cache boundary, L1/L2 topology, write-stamp eligibility, and peer invalidation
---

# Koan Cache architecture

## Boundary

Cache is a semantic pillar, not a storage adapter and not a messaging system.

| Owner | Responsibility |
|---|---|
| Entity/Data | Business-shaped persistence verbs and decorator invocation |
| Cache | policy, key/scope projection, store topology, L1/L2 behavior, singleflight, peer-invalidation meaning |
| Communication | provider election, bounded signal carriage, wire envelope, lifecycle, ingress, health, facts |
| Cache adapters | cache store implementation and, when real, a layered Communication capability |

The data layer never decides how an invalidation travels. A Communication adapter never decides what Cache
does with it.

## Entity entry and control planes

`EntityCachePlan` is the one host-owned decision for whether and how an Entity cache entry exists. It
selects the active Entity policy, rejects unsafe transformed/non-equality-scoped types (while keeping
entities with built-in in-place `HygieneWriteStamp` and `TtlWriteStamp` eligible because they are
non-reversible write stamps rather than read-mutating field transforms), parses the key template,
supplies partition/source tokens, and folds managed equality axes. Both the repository decorator and
explicit `entity.Cache.Evict()` consume that resolved plan; neither reconstructs cache identity
independently.

Scalar, finite-set, and async-stream eviction normalize through Data.Core's cardinality helper and run
sequentially in constant memory. The coordinator captures Data routing context and registered Core
carriers once, restores them around deferred enumeration/removal, and returns aggregate counters only.
Typed failures and cancellation retain the confirmed prefix. Selected-tier removal and peer carriage
are not atomic, so no collection or per-item transaction is claimed.

Static `EntityType.Cache.Explain/Flush/Count/Any` remains policy/tag control plane. It is deliberately
separate from pointwise entry eviction and from the governed MCP operational surface.

## Runtime shape

```text
Entity operation / Cache client
          |
          v
   Cache policy + key
          |
          v
   LayeredCache (L1, L2)
          |
          +---- successful write/remove ----+
                                             v
                                  CoherenceCoordinator
                                  (Cache meaning/policy)
                                             |
                                             v
                          Communication FrameworkBroadcasts
                          (election/wire/lifecycle/ingress)
                                             |
                    +------------------------+------------------------+
                    |                         |                        |
              in-process floor        Redis layered adapter      RabbitMQ connector
                    |                         |                        |
                    +------------------------+------------------------+
                                             v
                                  every reachable active node
                                             |
                                             v
                               origin filter -> peer L1 evict
```

`LayeredCache` is composition, not an `ICacheStore`. It reads L1 then L2, backfills L1 after an L2 hit,
writes the selected tiers, and exposes a narrow `EvictLocal` receiver operation. Remote invalidation never
touches L2 and never republishes.

## Store election

The built-in memory store is the local floor. Adapter packages append typed `ICacheStore` candidates through
standard .NET DI. One singleton `CacheTopology` compiles the candidate catalog and resolves local and remote tiers
independently:

1. explicit `LocalProvider` / `RemoteProvider` pin;
2. highest `[ProviderPriority]` for that placement;
3. stable provider-name tie-break; or
4. no tier.

An invalid explicit pin fails boot with the registered choices. It does not fall back.

The compiled topology retains each candidate's capability binding (`ITagIndex`) and election receipts.
`LayeredCache` owns what a record means on every store: it builds each record and its removal instant on the host
clock, judges freshness, slides, touches, and keeps a tag index in the process for a store without one. `LocalOnly`
and `RemoteOnly` are hard requirements; `Layered` gracefully uses the selected routes that exist.

## Framework broadcast topology

Cache does not reuse Jobs' competing-group route. They are different semantic contracts:

- Jobs wake: one stable group across replicas; one replica receiving is sufficient because the ledger and poll
  own correctness.
- Cache invalidation: every active node in provider reach must receive because each owns a distinct L1.

Communication therefore exposes two internal lanes. A `FrameworkBroadcasts` binding is node-scoped and gets a
unique host-lifetime identity. Providers must declare `NodeFanOut` to be eligible.

The process-local provider is always present. RabbitMQ maps node bindings to non-durable auto-delete queues while
keeping ordinary receiver groups durable and competing. Redis pub/sub naturally fans out once per subscriber.

## Layered capability activation

`Koan.Cache.Adapter.Redis` is a remote Cache store, `RedisCacheStore`. It references
`Koan.Communication.Connector.Redis`, the every-node Communication carrier, which lists `FrameworkBroadcasts` whenever
the Redis backend has a route: transport is Communication's. Whether the cache publishes and applies invalidations is
the cache's: coherence on, with a distributed tier. An active layered candidate replaces the process-local floor
without a second direct reference; if a directly intended provider also claims the lane, normal lane election applies.

## Correctness and failure

The only current wire meaning is “evict this key from peer L1.” The signal contains key, optional region, origin
node identity, and occurrence time. Cache applies it only when:

- coherence is active for a layered topology;
- the key is valid; and
- the origin differs from the receiving process.

Publication is deliberately non-blocking at the Cache caller boundary. Communication owns a bounded egress queue.
Queue pressure, provider failure, disconnect, or missed pub/sub delivery can lose a hint; the L1 TTL derived from the
L2 TTL is the staleness bound.

Coherence is a dependency of the `cache` node on the communication node that carries `FrameworkBroadcasts`:
required under `CoherenceMode.Required`, optional under `AutoDetect`, none under `Disabled`. With only the
process-local floor elected, `Required` leaves the `cache` node unavailable with the correction, and `AutoDetect`
leaves it degraded; Koan does not pretend local reach is distributed reach, and it does not fail boot for it. A move of
the distributed store's generation is broadcast as its own signal.

## What the surface excludes

There is no coherence SPI, no channel priority or multiple-channel publication, no catch-up cursor, no
timer-based coalescer, and no Messaging bridge. Cache publishes one invalidation over the elected route and
applies what it receives; that is the whole contract, and it is small because a broadcast with one honest
consumer needs nothing more.

Replay, coalescing, or an alternate topology enters through a concrete use case, a declared Communication
capability, an owned lifecycle, and executable provider proof.

## Inspection

Communication facts report the elected `FrameworkBroadcasts` carrier, election reason, priority, assurance, and
node-scoped bindings. Cache facts report L1/L2 topology, coherence mode, active state, L1-only receiver semantics,
TTL safety bound, policy count, and each resolved Entity entry plan or cache-safety exclusion. The policy lifecycle
owner initializes once before this composition snapshot, so startup never reports a pre-bootstrap empty registry.
Health reads the `cache` node and the store nodes under it from the graph (`node:cache`); a store that cannot serve
leaves it degraded, never failed.

The module boot report contains configuration-derived settings only. It does not service-locate live state or swallow
reporting errors; live decisions come from the shared composition model.

## Executable proof

- Communication unit specs prove process-local delivery and reject providers without `NodeFanOut`.
- RabbitMQ integration proves one broadcast reaches two active hosts in the same mesh.
- Redis integration proves two Cache nodes share L2, elect the Redis connector (`redis`) for broadcasts, evict only
  the peer L1, and observe the new value on the next read.
- Coherence dependency specs prove the three modes with and without a node-broadcast provider, and with one that is
  down; a peer's generation move makes every earlier remote record read as gone.
- The Cache adapter kit (`CacheAdapterConformanceSpecs`) runs on Memory, Sqlite and Redis through a real `AddKoan()`
  host on a controlled clock: expiry, sliding, touch, bounded staleness, unreadable records, tag case and flush,
  two applications on one store, and, on a store that keeps its own tag index, no indexed name outlives its record.
- Cache topology specs prove L1-only receipt, deterministic store election, a misconfigured pin, and a store outage:
  no call fails, the `cache` node is degraded and the host ready, a missed remove is replayed before the store serves
  again, and an overflow moves the store's generation.
- Entity cache eviction specs prove shared custom-template identity, captured context, no read-ahead,
  idempotent absence/default-key skips, and typed partial failures/cancellation; the real tenancy suite
  proves same-tenant removal and cross-tenant isolation through a composed SQLite host.

See [ARCH-0075](../decisions/ARCH-0075-koan-cache-pillar.md) and
[ARCH-0113](../decisions/ARCH-0113-entity-capability-communication.md).
