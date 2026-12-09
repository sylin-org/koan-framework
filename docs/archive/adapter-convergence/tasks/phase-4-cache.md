---
type: GUIDE
domain: cache
title: "Adapter convergence: phase 4 cards (cache)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: reviewed
  scope: task cards for the cache family, cut from specs/cache.md; paths and counts are as of authoring (branch
    adapter/cache at 2f3a1b451) and must be verified
---

# Phase 4: cache

Read [BOOTSTRAP.md](../BOOTSTRAP.md), [specs/core.md](../specs/core.md), then [specs/cache.md](../specs/cache.md).
The lane works on branch `adapter/cache` in its own worktree. Each card is one slice and one commit, with the
lane's record in [LEDGER-cache.md](../LEDGER-cache.md) (not `LEDGER.md`). Merge points are marked; the consultant
reviews the branch at each one.

The projects are `Koan.Cache.Abstractions`, `Koan.Cache`, `Koan.Cache.Adapter.Sqlite`, `Koan.Cache.Adapter.Redis`
and their tests under `tests/Suites/Cache`. The lane does not edit `Koan.Core`, `Koan.Testing`, `Koan.Data.*`,
`Koan.Redis` or `Koan.Communication*`; a change there goes to the consultant first.

**Base, before any slice** (docker-free): Topology 149, CrossEngine 14, Sqlite 5, Web 22, all passing. Redis
(Docker) is measured at K3.

**Every card's proof** also includes: build of the projects touched, the four docker-free cache suites,
`pwsh scripts/forge-verify.ps1 -DockerFree`, `pwsh scripts/docs-lint.ps1`. A card that changes the store contract
also builds every project that references `Koan.Cache` (`CachePillarBootstrapSpec` in the integration bootstrap
suite).

## K1 · The store contract, the record and the expiry plan in the layer

**Re-cut (2026-12-03).** The planned K1 (clock, plan, codec on Memory) and K2 (contract, tags) were one slice in
practice: the plan cannot leave the stores until the contract does, and the tree only builds with all three stores
moved. Names (T4) moved to K2; Redis on the kit stayed K3. K1 is about 35 files, over the 25 guide, for that reason.

**Spec.** cache 2, 3 (Expiry, Sliding, `Touch(null)`, Record, Tags), 4, 5 (T1, T2, T3), 10, 11 steps 2-3; core 5.10.
**Deliver.** `ICacheStore` with `Read`, `Write`, `Expire`, `Remove` over `CacheRecord` and `CacheDeadline` (the
instant and the same instant as a duration, built by the layer only). `ITagIndex` as the one capability interface,
read through `CapabilityBinding`. `CacheExpiryPlan` and `CacheRecordCodec` (a binary header: plan, tags, content
kind; no runtime type) in the layer on the host `TimeProvider`; the layer judges every read, slides through `Expire`,
answers `Exists` and `Touch` from `Read` and `Write`, normalises tags once and keeps the in-process tag index for a
store without one. An unreadable record is logged, removed and served as a miss. Memory, Sqlite (`cache_records`,
`cache_record_tags` as `ITagIndex`) and Redis (one string per record, sets as `ITagIndex`) move to the contract.
**Delete.** `CacheCaps`; `ICacheStore.Fetch`, `Set`, `Exists`, `Touch`, `EnumerateByTag`; `TaggedCacheKey`;
Memory's envelope and tag index; Sqlite's entry table code, migration and tag parsing; `RedisCacheEnvelope`,
`RedisCacheJsonConverter`, `RedisCacheSerializerContext`, Redis `TagIndexCapacity`.
**Proof.** Kit methods on a controlled clock, on Memory and Sqlite: expiry, sliding bounded by the absolute TTL,
`Touch(null)`, unreadable record, tag case; the kit proves the pinned store is the elected one. Layer specs for the
stale window (writer and reader), backfill, the tag walk on a store index and on the in-process one. Redis builds;
its suite is measured.

## K2 · Names

**Spec.** cache 3 (Namespace), 5 (T4).
**Deliver.** Every physical key and tag-index key is a `CacheKeyName` with the host namespace particle
(`Application:Code`, else `IHostEnvironment.ApplicationName`); the application's tag is normalised, then qualified;
scope particles keep their case.
**Delete.** Redis `KeyPrefix`, `TagPrefix`, `InstanceName`.
**Also.** Every cache setting moves under one root, `Koan:Cache`; each store's under `Koan:Cache:Adapters:{store}`
(RC6; breaking, no alias).
**Proof.** Kit method `NamespaceIsolation` on Memory and Sqlite: two hosts with different names on one store share no
key and no tag.

## K3 · Redis on the kit · merge point 1

**Spec.** cache 2 (Redis row), 9 (Redis owed), 11 step 4.
**Deliver.** The Redis test project derives the kit once; containers and keys carry the lane prefix.
**Proof.** The kit, every method, on Memory, Sqlite and Redis (Docker). `ITagIndex` specs on Sqlite and Redis (a
tag's keys outlive no record; `Unindex` on overwrite). Redis cache suite passes.
**Merge point 1.** The contract, the tools, names and all three stores on the kit.

## K4 · Nodes, and a store failure never fails a call

**Spec.** cache 7, 8, 12 (owner decision); core 5.2, 5.3, 5.8, 9; register R22.
**Start here.** `src/Koan.Cache/Topology/CacheTopology.cs`, `src/Koan.Cache/Diagnostics/CacheHealthCheck.cs` (a
sentinel round trip per tier, beside the graph), `src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:304-334`
(`EnsureInitialized`, lazy and unclassified).
**Deliver.** A `cache` node for the pillar, and a node for each elected store that has something to reach: Sqlite
(`LocalRoute`; open the file, validate the record table, provision through `ProvisioningGate`) and Redis (depends on
the `redis` node from `Koan.Redis`). The layer reads a store node's status on the hot path and wraps each store call:
a failure is classified by the store's `FailureMap`; a read is a miss, a write is dropped, a remove is dropped and
remembered; the node rechecks and degrades the `cache` node with the reason, and one warning is raised. The bounded
list of lost removes is replayed by a step that runs before the store node serves again; on overflow, recovery bumps
the generation. Facts and health read the graph.
**Delete.** `CacheHealthCheck` and its registration; Sqlite's `EnsureInitialized`.
**Proof.** `FailureClassification` on Sqlite and Redis; a store made unreachable: reads miss, writes return the
caller's value, the host stays ready, `/health/ready` and facts show the degraded node with its reason; a remove
during the outage is replayed on recovery before the next read; overflow bumps the generation. The kit class
derives `AdapterConformance` (R4), so `ProbeContract`, `SecretRedaction` and `HostClock` run on every cache store.

## K5 · Expiry sweep

**Spec.** cache 4 (`IExpirySweep`), 5 (T5); core 5.9.
**Deliver.** `IExpirySweep.RemoveExpired(now)` on Sqlite; the layer schedules it on an `AdapterWorker` over the
Sqlite node, with a `RetrySchedule`, on the host clock.
**Proof.** `IExpirySweep` capability spec: the count returned, nothing fresh removed; the sweep runs on the
controlled clock and stops within its drain.

## K6 · Coherence as a node dependency · merge point 2

**Spec.** cache 7 (Coherence), messaging 4.
**Waits for.** The messaging lane moving the Redis transport out of `Koan.Cache.Adapter.Redis` into
`Koan.Communication.Connector.Redis` (messaging step 4), merged into `arch/greenfield-v2`. This lane does not
touch `src/Koan.Cache.Adapter.Redis/Coherence/` or `RedisCacheBroadcastOptions` before then.
**Deliver.** `CoherenceCoordinator`'s requirement becomes a dependency of the `cache` node on the node that
carries `FrameworkBroadcasts` to every node: required, optional or none by `CoherenceMode`.
**Delete.** The coherence startup throw (`CoherenceCoordinator.cs:49-55`).
**Proof.** `CoherenceDependency`: the three modes with and without a node-broadcast provider; `Required` without
one leaves the `cache` node unavailable with the correction the throw gives today, and the host still starts.
**Merge point 2.** The family is complete against specs/cache.md.
