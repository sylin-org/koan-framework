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

> **Next task:** K4, nodes, and a store failure never fails a call
> **State:** K1–K3 committed, merge point 1 sent to the consultant; the core recheck commit is on `arch/greenfield-v2` as `a58809471`
> **Branch base:** `2f3a1b451`

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| core | `AdapterNode.Recheck` rechecks what the node stands on first (ruling 2) | Done | `a58809471` (consultant) | Core 518 on combined core |
| K1 | The store contract, the record and the expiry plan in the layer (re-cut) | Done | K1 | see entry |
| K2 | Names, and one configuration root | Done | K2 | see entry |
| K3 | Redis on the kit (merge point 1) | Done | K3 | see entry |
| K4 | Nodes, and a store failure never fails a call | Not started | | |
| K5 | Expiry sweep | Not started | | |
| K6 | Coherence as a node dependency (merge point 2) | Not started | | |

## Base

On `2f3a1b451`, docker-free: `Koan.Tests.Cache.Topology` 149/149, `Koan.Tests.Cache.CrossEngine` 14/14,
`Koan.Cache.Adapter.Sqlite.Tests` 5/5, `Koan.Tests.Cache.Web` 22/22.

## Consolidation register (lane)

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| RC1 | cards | Tags are normalised three ways in the layer and stores: `CacheEntryOptions.WithTags` (`CacheEntryOptions.cs:59-71`), `CacheClient.NormalizeTags` and `WithTags` (`CacheClient.cs:425-444`), and in each store (`MemoryCacheStore.cs:96-102`, `SqliteCacheStore.cs:218-224`, `RedisCacheStore.cs:335-338`) | T3, the layer's one tag rule | Done, K1 (`CacheTags.Normalize`; no store normalises) |
| RC2 | cards | `FlushTags` and `CountTags` repeat the same enumerate-and-split loop (`CacheClient.cs:256-291`, `:310-336`) | One private walk in the layer | Done, K1 (`CacheClient.Tagged` over `LayeredCache.Tagged`) |
| RC3 | cards | Defaults stated three times: `CacheOptions` (singleflight 5 s, TTL 300 s), `CacheModule.Report` re-reading them with its own literals (`CacheModule.cs:27-81`), and `CacheOptionsValidator` silently resetting a non-positive singleflight timeout to 2 s, not to the default (`CacheServices.cs:136-140`) | The options' own defaults; a non-positive value is misconfiguration with a warning, as R34 | K4 (with the node's misconfigured reason) |
| RC4 | cards | A provider pin is resolved and refused twice with the same message (`CacheTopology.cs:44-51`, `:123-130`) | One pin resolution in `CacheTopology` | K4 |
| RC5 | cards | `CacheHealthCheck` writes, reads and removes a sentinel per tier on every health call, beside the graph's projection | The graph (R22) | K4 |

| RC6 | K1 | Cache settings live under two roots: `Cache:` for `CacheOptions` (`CacheServices.cs:46`) and `Koan:Cache:Adapters:Sqlite` for the Sqlite store (`Infrastructure/Constants.cs:10`). The CrossEngine memory cell set `Koan:Cache:LocalProvider`, which nothing reads, so it ran on Sqlite since it was written | One configuration root, `Koan:Cache`, for the whole family (ruling) | Done, K2 (`CacheConstants.Configuration`); breaking, no alias |
| RC7 | K1 | `CacheValue.RuntimeType` is now carried by no record: the reader names the type it asks for | `CacheValue` | Open; remove with the serializers' next change |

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
