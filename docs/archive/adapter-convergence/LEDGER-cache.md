---
type: GUIDE
domain: cache
title: "Adapter convergence: cache lane ledger"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: reviewed
  scope: progress record of the phase 4 cache lane on branch adapter/cache; folded into LEDGER.md at each merge
---

# Cache lane ledger

The lane's record on branch `adapter/cache`. The consultant folds it into [LEDGER.md](LEDGER.md) at each merge
point. Cards: [phase 4, cache](tasks/phase-4-cache.md).

## RESUME HERE

> **Next task:** none; K7 is with the consultant, then the lane closes (worktree and branch removed)
> **State:** K1–K7 committed; merge point 2 merged as `15595f09c`
> **Branch base:** `15595f09c`

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| core | `AdapterNode.Recheck` rechecks what the node stands on first (ruling 2) | Done | `a58809471` (consultant) | Core 518 on combined core |
| K1 | The store contract, the record and the expiry plan in the layer (re-cut) | Done | K1 | see entry |
| K2 | Names, and one configuration root | Done | K2 | see entry |
| K3 | Redis on the kit (merge point 1) | Done | K3 | see entry |
| K4 | Nodes, and a store failure never fails a call | Done | K4 | see entry |
| K5 | Expiry sweep | Done | K5 | see entry |
| K6 | Coherence as a node dependency (merge point 2) | Done | K6 | see entry |
| K7 | One Redis failure map (RC8), and RC9 handed to phase 3 | Done | K7 | see entry |

## Base

On `2f3a1b451`, docker-free: `Koan.Tests.Cache.Topology` 149/149, `Koan.Tests.Cache.CrossEngine` 14/14,
`Koan.Cache.Adapter.Sqlite.Tests` 5/5, `Koan.Tests.Cache.Web` 22/22.

## Consolidation register (lane)

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| RC1 | cards | Tags are normalised three ways in the layer and stores: `CacheEntryOptions.WithTags` (`CacheEntryOptions.cs:59-71`), `CacheClient.NormalizeTags` and `WithTags` (`CacheClient.cs:425-444`), and in each store (`MemoryCacheStore.cs:96-102`, `SqliteCacheStore.cs:218-224`, `RedisCacheStore.cs:335-338`) | T3, the layer's one tag rule | Done, K1 (`CacheTags.Normalize`; no store normalises) |
| RC2 | cards | `FlushTags` and `CountTags` repeat the same enumerate-and-split loop (`CacheClient.cs:256-291`, `:310-336`) | One private walk in the layer | Done, K1 (`CacheClient.Tagged` over `LayeredCache.Tagged`) |
| RC3 | cards | Defaults stated three times: `CacheOptions` (singleflight 5 s, TTL 300 s), `CacheModule.Report` re-reading them with its own literals (`CacheModule.cs:27-81`), and `CacheOptionsValidator` silently resetting a non-positive singleflight timeout to 2 s, not to the default (`CacheServices.cs:136-140`) | The options' own defaults; a non-positive value is misconfiguration with a warning, as R34 | Done, K4 (the report reads `new CacheOptions()`; the validator resets to that default and warns, naming the setting) |
| RC4 | cards | A provider pin is resolved and refused twice with the same message (`CacheTopology.cs:44-51`, `:123-130`) | One pin resolution in `CacheTopology` | Done, K4 (`CacheTopology.Pinned`; a bad pin is the node's misconfigured reason, not a throw) |
| RC5 | cards | `CacheHealthCheck` writes, reads and removes a sentinel per tier on every health call, beside the graph's projection | The graph (R22) | Done, K4 (`CacheHealthCheck` deleted; health reads `node:cache`) |

| RC6 | K1 | Cache settings live under two roots: `Cache:` for `CacheOptions` (`CacheServices.cs:46`) and `Koan:Cache:Adapters:Sqlite` for the Sqlite store (`Infrastructure/Constants.cs:10`). The CrossEngine memory cell set `Koan:Cache:LocalProvider`, which nothing reads, so it ran on Sqlite since it was written | One configuration root, `Koan:Cache`, for the whole family (ruling) | Done, K2 (`CacheConstants.Configuration`); breaking, no alias |
| RC7 | K1 | `CacheValue.RuntimeType` is now carried by no record: the reader names the type it asks for | `CacheValue` | Open; remove with the serializers' next change |
| RC8 | K4 | The Redis server's error codes were mapped three times: `RedisAdapter.Failures` (`src/Koan.Redis/RedisAdapter.cs`), the cache store's map, which added `READONLY` and `OOM`, and the Redis connector's (`RedisCommunicationAdapter.Failures`), which knew three codes | `Koan.Redis`: one map of the server's codes and the client's exceptions, which each family declares | Done, K7 for the cache store and the connector. Data Redis and Redis vector still read `RedisServerException` messages themselves; they move to the map in phase 3 (data lane) |
| RC9 | K4 | SQLite result codes are given meanings in Data Sqlite (`SqliteConnections.cs`: busy, locked and read-only by constant) and again in the cache store's map (`SqliteCacheStore.cs`) | One SQLite map, owned below both families, that Data Sqlite and the cache store each declare as their map | Open; phase 3's relational lane, which owns Data Sqlite |

## Entries

### K1 · The store contract, the record and the expiry plan in the layer

**What changed.** `ICacheStore` is four members (`Read`, `Write`, `Expire`, `Remove`) over a `CacheRecord` (bytes and
the instant they were given) and a `CacheDeadline` that only the layer builds (`At` on the host clock, and `After`,
the same instant as a duration, for a backend that expires by duration). A store never reads a clock. `ITagIndex`
is the one capability interface, read through `CapabilityBinding`; `CacheCaps` is gone. In `Koan.Cache/Records`:
`CacheExpiryPlan` (T2: freshness is `RemoveAt` less the stale window; sliding, bounded by the absolute TTL; touch),
`CacheRecordCodec` (T1: a versioned binary header with the plan, tags and content kind, then the payload) and
`CacheTags` (T3: one normalisation; `LocalTagIndex` for a store without an index). `LayeredCache` judges every read,
slides through `Expire`, answers `Exists` and `Touch`, backfills only a fresh L2 hit, walks tags lazily (a key whose
record is gone or lost the tag leaves the index on the way) and removes an unreadable record with a warning.
`CacheClient.FlushTags` and `CountTags` share one walk. Memory keeps bytes in `IMemoryCache`; Sqlite keeps
`cache_records` and `cache_record_tags` (its `ITagIndex`); Redis keeps one string per record (eight bytes of instant,
then the record) with a Redis expiry, and sets of keys as its `ITagIndex`.

**Public surface.** `ICacheStore` (four members), `ITagIndex`, `CacheRecord`, `CacheDeadline` in
`Koan.Cache.Abstractions.Stores`. Removed: `CacheCaps`, `TaggedCacheKey`, the store members `Fetch`, `Set`,
`Exists`, `Touch`, `EnumerateByTag`, `Describe`, and `RedisCacheAdapterOptions.TagIndexCapacity`.

**Proof.**

| Check | Result |
|---|---|
| Build: the cache projects, their tests, `Koan.Tests.EntityLanguage`, `Koan.Tests.Integration.Bootstrap.Infrastructure` | succeeded |
| `Koan.Tests.Cache.Topology` | 152/152 (base 149: CapabilitiesSpec's 2 go, 5 new) |
| `Koan.Tests.Cache.CrossEngine` (kit on Memory and Sqlite) | 24/24 (base 14; the memory cell now really runs on memory) |
| `Koan.Cache.Adapter.Sqlite.Tests` | 5/5, three runs (sliding now on a controlled clock) |
| `Koan.Cache.Adapter.Redis.Tests` (Docker, measured) | 6/6 |
| `Koan.Tests.Cache.Web` | 22/22 |
| `Koan.Tests.EntityLanguage`, cache specs | 9/9 |
| `Koan.Tests.Integration.Bootstrap.Infrastructure`, cache specs (Docker) | 3/3 (`CachePillarBootstrapSpec`, run through the exe with `-explicit on`) |
| `forge-verify -DockerFree` | GREEN, 5/5 adapters |
| `Koan.Core.Tests` (rebased on `68244f91d`) | 520/520 |
| `docs-lint` | 0 errors |

**Deviations from the spec.**

- The deadline is `CacheDeadline` (instant and duration), not a bare `DateTimeOffset`: Memory and Redis expire by
  duration, and a store must not read a clock to make one.
- T1 is a binary header, not JSON over `JsonDefaults`, and carries no runtime type. specs/cache.md T1 is corrected
  in this slice (ruling 6).
- Sliding is bounded by the absolute TTL (the .NET `MemoryCache` rule). Sqlite and Redis did not bound it before.
- A stale read is bounded by both the writer's window (`AllowStaleFor` on write) and the reader's.
- Tag cleanup is lazy: the tag walk drops a key whose record is gone or no longer carries the tag.
- The layer reads the clock before a store opens: on a cold Sqlite file the first write's window includes the
  open (about 0.6 s here). The Sqlite sliding spec now runs on a controlled clock.
- Also fixed, test-only: the CrossEngine memory cell's pin key (RC6); the kit now proves the pinned store is the
  elected one.

**App-visible changes.**

- Entries written before this change are unreadable: the first read of each is a cold-cache miss, and the record is
  removed. Nothing is migrated. An old Sqlite database keeps its old tables, unused.
- A sliding entry now expires at its absolute TTL even if it is read often (Sqlite and Redis used to extend it past
  that).
- Redis keys still carry their prefixes; K2 removes them and adds the host name, so apps sharing a Sqlite file or a
  Redis will stop sharing keys then.
- K2 also moves every cache setting under one root, `Koan:Cache` (today `Cache:` for the pillar, `Koan:Cache:Adapters:Sqlite`
  for Sqlite). Breaking, with no alias: a host setting `Cache:...` must rename it.

### K2 · Names, and one configuration root

**What changed.** A store keeps the names the layer issues. `CacheKeyName` (new, `Koan.Cache.Abstractions.Stores`) is
what every `ICacheStore` and `ITagIndex` member takes. The layer's `CacheNames` composes them over core's
`IdentifierComposer`: `{code}/k/{key}` for a record, `{code}/t/{tag}` for a tag index, where `{code}` is the host
particle and the key or tag is what the client bound (scope particles keep their case; tags are already normalised
by T3). `LayeredCache.Tagged` maps a walked name back to its key and unindexes a name this host did not issue as a
key. Redis keeps names as they are: `KeyPrefix`, `TagPrefix` and the `InstanceName` path are gone, and
`RedisCacheAdapterOptions` keeps only `Database`. Every setting moves under `Koan:Cache` (RC6): the pillar's at
`Koan:Cache:*`, each store's at `Koan:Cache:Adapters:{Memory,Redis,Sqlite}`. Coherence files and broadcast options
are untouched (messaging lane until K6); they read the new Redis section through the same constant.

**Proof.**

| Suite | Result |
|---|---|
| `Koan.Tests.Cache.Topology` | 152/152 |
| `Koan.Tests.Cache.CrossEngine` | 26/26 (Memory and Sqlite cells, with the new isolation spec) |
| `Koan.Cache.Adapter.Sqlite.Tests` | 5/5 |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 6/6 |
| `Koan.Tests.Cache.Web` | 22/22 |
| `Koan.Tests.EntityLanguage`, cache specs | 9/9 |
| `Koan.Tests.Integration.Bootstrap.Infrastructure`, cache specs (Docker) | 3/3 (`CachePillarBootstrapSpec`, through the exe with `-explicit on`) |
| `forge-verify -DockerFree` | GREEN, 5/5 adapters |
| `docs-lint` | 0 errors (2401 warnings, unchanged) |

**Deviations from the spec.**

- The host particle is `ApplicationIdentitySnapshot.Code`: `Koan:Application:Code` when set, else the `[KoanApp]`
  code, else a slug of the application name. The ruling named `IHostEnvironment.ApplicationName` as the fallback;
  core already derives the code from it, and the code is a slug, so it never holds the separator.
- The kit method is `Two_applications_on_one_store_share_no_key_and_a_flush_in_one_leaves_the_other`, not
  `NamespaceIsolation`. On the Memory cell each host has its own store, so the spec holds without exercising a
  shared one; the Sqlite cell shares one file and is the real proof. Redis gets it with the kit in K3.
- The kit reads the store by the name the layer issues (`{code}/k/{key}`), so it pins the T4 wire form.

**App-visible changes.**

- Every cache name starts with the application code. Applications sharing a Sqlite file or a Redis no longer share
  entries or tags; nodes of one application still share both. Entries written before this change are a cold-cache
  miss under the new names. Nothing is migrated; old Redis keys expire on their own TTL.
- Redis `KeyPrefix`, `TagPrefix` and `InstanceName` are gone; set `Koan:Application:Code` to separate applications.
- Every cache setting moves from `Cache:` to `Koan:Cache:` (for example `Cache:LocalProvider` →
  `Koan:Cache:LocalProvider`, `Cache:Redis:ChannelName` → `Koan:Cache:Adapters:Redis:ChannelName`,
  `Cache:Memory:TagIndexCapacity` → `Koan:Cache:Adapters:Memory:TagIndexCapacity`). Breaking, with no alias: a
  `Cache:` setting is no longer read.
- Also fixed, test-only: the CrossEngine pin uses the constant, so it cannot drift from the key the pillar reads.

### K3 · Redis on the kit · merge point 1

**What changed.** `Koan.Cache.Adapter.Redis.Tests` derives the kit once (`RedisConformanceSpec`): Redis as the Remote
tier under Memory, through the reference-driven `AddKoan()` host, on the kit's clock, each host under the application
code the kit chooses and on its own coherence channel. The kit gains two methods: bounded staleness on the host clock
(a reader that allows it is served inside the writer's window, a strict reader is not, nobody after it), and, on a
store that keeps its own tag index, no indexed name outlives its record or survives an overwrite without the tag
(skipped on Memory, which keeps none). The two Redis specs that waited on real time for expiry and staleness go; the
kit proves both without waiting. Also: `CacheNames.KeyOf` no longer warns on its null branch.

**Proof.**

| Suite | Result |
|---|---|
| `Koan.Tests.Cache.Topology` | 152/152 |
| `Koan.Tests.Cache.CrossEngine` | 29/30, one skipped (the tag-index method on Memory) |
| `Koan.Cache.Adapter.Sqlite.Tests` | 5/5 |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 19/19 (15 kit methods, 4 Redis own) |
| `Koan.Tests.Cache.Web` | 22/22 |
| `Koan.Tests.EntityLanguage`, cache specs | 9/9 |
| `Koan.Tests.Integration.Bootstrap.Infrastructure`, cache specs (Docker) | 3/3 |
| `forge-verify -DockerFree` | GREEN, 5/5 adapters |
| `docs-lint` | 0 errors (2401 warnings, unchanged) |

**Deviations from the spec.**

- No lane prefix on containers or keys. The Redis fixture starts one Testcontainers container per test assembly,
  with a generated name and port, so lanes cannot share one; every key starts with a per-test application code.
- The `ITagIndex` method is one kit method that covers both clauses (removal and overwrite) and the walk's cleanup,
  rather than two capability specs. Cleanup is lazy (K1), so the index is checked after a walk, not right after the
  removal.

**App-visible changes.** None.

### K4 · Nodes, and a store failure never fails a call

**What changed.** The pillar has one node, `cache`, required, so host readiness counts it. Its Validate step attaches
the layer: each elected store whose `ICacheStore.Declare(id)` gives a declaration gets a node under it
(`cache/{store}`), and the layer appends its recovery step to that node. A store maps its own failures
(`ICacheStore.Failures`, a `FailureMap`). A failure the map knows never reaches the caller: a read is a miss, a write,
touch or remove is dropped, and the store's node is rechecked (at most once per node timeout on the host clock) while
the `cache` node shows it degraded with its reason. A tier whose node is not serving is skipped. A key or tag the
store missed is remembered (bounded at `StoreTier.LossCapacity`, 1024) and replayed by the recovery step before the
node serves again; past the bound the step moves the store's generation instead.

The generation is a store record (`{code}/g`, 8 bytes): the codec (v2) writes it into every record header, a record
below the tier's generation reads as gone and is dropped, and a tier adopts a higher generation it reads. Sqlite gets
a node with a Validate step (the tables it finds match the shape it writes) and a Provision step (create, WAL); the
open no longer creates anything. Redis gets a node that stands on `Koan.Redis`'s node. A provider pin that elects
nothing no longer throws at boot: the `cache` node is unavailable as misconfigured until the configuration changes,
and the first cache call throws the correction (RC4). `CacheHealthCheck` is deleted (RC5); defaults are stated once
(RC3). The kit derives `AdapterConformance` with `cache` as its node, so every cell proves the probe contract,
redaction and the host clock as well. A tag flush whose walk fails remembers the tag.

**Proof.**

| Suite | Result |
|---|---|
| `Koan.Tests.Cache.Topology` | 150/150 (the health-check spec goes; the outage spec's two methods come) |
| `Koan.Tests.Cache.CrossEngine` | 35/36, one skipped (the tag-index method on Memory); the kit now carries `AdapterConformance` |
| `Koan.Cache.Adapter.Sqlite.Tests` | 15/15 (result-code meanings, an unusable file degrades and fails no call) |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 23/23 (with `AdapterConformance` and the failure map) |
| `Koan.Tests.Cache.Web` | 22/22 |
| `Koan.Tests.EntityLanguage`, cache specs | 9/9 |
| `Koan.Tests.Integration.Bootstrap.Infrastructure`, cache specs (Docker) | 3/3 |
| `forge-verify -DockerFree` | GREEN, 5/5 adapters |
| `docs-lint` | 0 errors (2401 warnings, unchanged) |

Core was not touched.

**Deviations from the spec.**

- Store nodes are children of `cache`, not top-level nodes. A top-level optional dependency's recovery does not re-run
  the node that stands on it, and the cache must replay before a store serves; a child's state reflects into its
  parent. Children get no background retry, so the layer rechecks a store's node on use, rate-limited by the node's
  timeout.
- The layer does not await a store's node in the attach step: a child's run waits for its parent's run, so awaiting
  it there deadlocks. The first use of a pending store awaits its node instead.
- The kit's conformance node is `cache`, not the store's node: Memory has none, and the probe contract is the pillar's.
- Sqlite's Provision step runs with consent (`ProvisioningGate.Allows(consent: true)`): the file is the cache's own
  scratch, which it creates by default.
- A dropped write or touch is remembered as a remove: the store may hold an older value, and only a remove makes it
  safe.
- A tier adopts a higher generation it reads; another instance learns of a move only when it reads the record, until
  coherence broadcasts it (K6).
- The coherence posture (provider, assurance, node identity) left health with `CacheHealthCheck`; it stays in facts
  and returns as a node dependency in K6.
- The Redis cell's conformance boots run with coherence disabled: the Redis transport still starts as a Communication
  provider and fails the host on an unreachable server. K6 removes the switch.
- The report stated `BroadcastInvalidationByDefault = true` while the option defaults to false; it now reads the
  option.

**App-visible changes.**

- A store outage never fails a cache call; the call misses or drops, and `node:cache` is degraded with the store's
  reason while the host stays ready.
- A provider pin that elects nothing no longer fails the host at boot: the host is not ready (`cache` is required and
  unavailable) and the first cache call throws the correction.
- The `koan-cache` health check is gone; health reads `node:cache`.
- Records written before K4 (codec v1) read as a cold miss once.
- A non-positive `Koan:Cache:DefaultSingleflightTimeout` resets to the option's default (5 s, was 2 s) with a warning.

### K5 · Expiry sweep

**What changed.** A store that keeps a record past its instant declares `IExpirySweep.RemoveExpired(now, ct)`, which
removes every record at or past `now` and returns the count; Sqlite implements it (its tags cascade). When the layer
attaches such a store's node, it starts an `ExpirySweep` (an `AdapterWorker` over that node): every minute on the host
clock, while the node serves, it sweeps with the clock's instant. A failure the store's map knows counts against the
store like any call, and the next sweep follows a `RetrySchedule` (5 s doubling to the minute); one it does not know
ends the sweep and leaves the store's node unavailable. A hosted service stops the sweeps with the host, each within
a 5 s drain on the host clock. The classification every store call shares moves from the layer into
`StoreTier.Absorbs`, which the worker uses too.

Also, from K4: the Sqlite README and TECHNICAL still described initialization on open; two K4 doc paragraphs were
rewrapped.

**Proof.**

| Suite | Result |
|---|---|
| `Koan.Tests.Cache.Topology` | 152/152 (`ExpirySweepSpec`: swept on the host clock with its instant and at no other time; a stop waits no longer than the drain) |
| `Koan.Tests.Cache.CrossEngine` | 36/38, two skipped on Memory (tag index, sweep); the sweep method runs on Sqlite |
| `Koan.Cache.Adapter.Sqlite.Tests` | 15/15 |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 23/24, the sweep method skipped (Redis removes natively) |
| `Koan.Tests.Cache.Web` | 22/22 |
| `Koan.Tests.EntityLanguage`, cache specs | 9/9 |
| `Koan.Tests.Integration.Bootstrap.Infrastructure`, cache specs (Docker) | 3/3 |
| `forge-verify -DockerFree` | GREEN, 5/5 adapters |
| `docs-lint` | 0 errors (2401 warnings, unchanged) |

Core was not touched.

**Deviations from the spec.**

- `RemoveExpired` takes a cancellation token beside `now`.
- The interval (1 min), the retry schedule and the drain (5 s) are constants of the worker, not settings: the spec
  names none, and nothing reads them but the sweep.

**App-visible changes.** A Sqlite cache file no longer keeps records past their instant until they are read: they
are removed within a minute.

### K6 · Coherence as a node dependency · merge point 2

**What changed.** The coherence startup throw is gone. With coherence on (a distributed tier, and `CoherenceMode`
not `Disabled`), the `cache` node stands on the communication node that carries `FrameworkBroadcasts`
(`communication:{provider}`): a required dependency under `Required`, an optional one under `AutoDetect`. With only
the in-process floor elected, a `cache.coherence` step gives the spec's verdicts: under `Required` the node is
unavailable, reason missing dependency, with the throw's correction (the host starts, is not ready, and the first
cache call throws it); under `AutoDetect` it is degraded, each L1 bounded by its TTL. `CoherenceCoordinator`
declares the `cache` node, since the carrier is known only once Communication has elected its routes.

A recovery that moves the distributed store's generation raises `LayeredCache.RemoteGenerationMoved`; the coordinator
broadcasts it (`koan.cache.generation@1`) and a peer's remote tier adopts it, so the peer drops records written below
it without first reading the generation record (K4's pending deviation, closed).

`Koan.Cache.Adapter.Redis` loses its broadcast transport: `RedisCacheCommunicationAdapter`,
`RedisCacheBroadcastOptions`, the constants `BroadcastProviderId`, `BroadcastIngressCapacity` and
`DefaultChannelName`, the module's `FrameworkBroadcasts` and `ChannelName` report lines, and
`CacheConstants.Configuration.Redis.ChannelName` and `.Channel`. It references
`Koan.Communication.Connector.Redis` instead. The specs that pinned `redis-cache` read `redis`; the channel names in
the Redis and bootstrap specs go (the application code is the mesh). The K4 switch that disabled coherence for the
Redis conformance boots goes.

Also, from the rebase: `ProvisioningGate.Allows` now takes the graph (`966764baf`), so the Sqlite store takes
`AdapterGraph` by injection, as Data's relational gate does.

**Proof.**

| Suite | Result |
|---|---|
| `Koan.Tests.Cache.Topology` | 162/162 (`CoherenceDependencySpec`: 8 mode and carrier cases, `Required` with no carrier starts the host and the first call throws, a peer's generation move; the outage spec sees the move raised) |
| `Koan.Tests.Cache.CrossEngine` | 36/38, two skipped on Memory |
| `Koan.Cache.Adapter.Sqlite.Tests` | 15/15 |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 23/24, the sweep method skipped; two nodes evict each other's L1 over the Redis connector (`redis`) |
| `Koan.Tests.Cache.Web` | 22/22 |
| `Koan.Tests.EntityLanguage`, cache specs | 9/9 |
| `Koan.Tests.Integration.Bootstrap.Infrastructure`, cache specs (Docker) | 3/3 |
| `forge-verify -DockerFree` | GREEN, 5/5 adapters |
| `docs-lint` | 0 errors (2401 warnings, unchanged) |

Core was not touched.

**Deviations from the spec.**

- The `cache` node is declared by `CoherenceCoordinator`, not registered as a `NodeDeclaration`: the graph is
  composed before Communication elects its routes (the router depends on the graph), and the dependency names the
  elected carrier. A declaration after startup runs at once, so the order does not matter.
- `Constants.ProviderPriority` stays: the store's `[ProviderPriority]` still reads it.
- The coherence posture is the `cache` node's dependency state and the composition facts; there is no separate
  coherence node (spec 8 names one). The dependency's state is on the `cache` node.
- A `cache` node degraded by coherence (`AutoDetect`, floor only) shows its own reason, which hides a store node's
  outage under it in the node's message (core's `Shown` returns a node's own non-ready state before its children's).
  The store warning still fires. `CacheStoreOutageSpec` runs with coherence disabled for that reason.

**App-visible changes.**

- `CoherenceMode.Required` with no node-broadcast provider no longer fails boot: the host starts, is not ready, and
  the first cache call throws the correction.
- A layered cache under `AutoDetect` with only the in-process broadcaster now shows `node:cache` as degraded.
- `Koan:Cache:Adapters:Redis:ChannelName` is no longer read: the Redis connector carries broadcasts on the
  application's mesh, and its own settings live under `Koan:Communication:Redis`.
- The broadcast provider id for Redis is `redis`, not `redis-cache`.
- Referencing the Redis cache adapter brings the Redis connector, which carries every framework broadcast of the
  host over Redis whenever the backend has a route, not only the cache's.

**Seen, not done.**

- `RedisCommunicationAdapter`'s priority comment still says it sits "above the cache package's own broadcast
  provider", which K6 deletes (messaging's file).
- `arch/greenfield-v2` at `1adf6609c` does not build `Koan.Communication.Connector.RabbitMq`:
  `RabbitMqCommunicationAdapter.cs:138` calls the old `ProvisioningGate.Allows(consent:)` (sent to the consultant).

### K7 · One Redis failure map

**What changed.** `Koan.Redis` owns what Redis's failures mean (RC8): `RedisAdapter.Failures` is one map of the
server's error codes (now with `READONLY` and `OOM`) that answers both a code the probe reads and a
`RedisServerException` the client throws, plus the client's connection and timeout failures. The cache store and the
Redis communication connector declare it as their map, and their copies go. The connector's priority comment no
longer names the cache provider K6 deleted. RC9 stays open for phase 3's relational lane, which owns Data Sqlite.

**Proof.**

| Suite | Result |
|---|---|
| `Koan.Redis`, `Koan.Cache.Adapter.Redis`, `Koan.Communication.Connector.Redis` | build |
| `Koan.Tests.Cache.Topology` | 162/162 |
| `Koan.Tests.Cache.CrossEngine` | 36/38, two skipped on Memory |
| `Koan.Cache.Adapter.Sqlite.Tests` | 15/15 |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 23/24, the sweep method skipped; the store's map is `RedisAdapter.Failures`, and `READONLY` reads the same from the client and the probe |
| `Koan.Tests.Cache.Web` | 22/22 |
| `Koan.Communication.Connector.Redis.Tests` (Docker) | 7 passed, 46 skipped (messaging's M7 baseline), twice; a first run beside other lanes failed all 53 in 83 ms at the container fixture, before any test body |
| `forge-verify -DockerFree` | GREEN, 5/5 adapters |
| `docs-lint` | 0 errors (2401 warnings, unchanged) |

**Deviations from the spec.** None.

**App-visible changes.** A Redis `READONLY` or `OOM` reply now means forbidden and overloaded on every family that
declares the map: the connector and the probe learn them; a probe that meets either reports a reason from that
meaning instead of unreachable.
