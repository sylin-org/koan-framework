---
type: REFERENCE
domain: cache
audience: [developers, architects]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-08-06
  status: reviewed
  scope: front matter added; links to ARCH-0075 resolve
---

# Koan Cache reference

Koan Cache keeps application code business-shaped: annotate an Entity, then keep using normal Entity verbs.
Storage topology, policy materialization, peer invalidation, health, and startup facts are framework concerns.

```csharp
[Cacheable(300)]
public class Todo : Entity
{
    public string Title { get; set; } = "";
}

var todo = await Todo.Get(id);       // miss fills the elected cache topology
var again = await Todo.Get(id);      // may be served from L1/L2
todo.Title = "done";
await todo.Save();                   // normal business verb; cache policy follows

var policy = Todo.Cache.Explain();   // read-only materialized policy facts
```

`Todo.Cache` is contributed by the Cache module. Remove the module reference and the facet disappears
at compile time.

## Shortest path

Reference `Sylin.Koan.Cache`, call the normal application-level `AddKoan()`, and add `[Cacheable]` to an
Entity. That reference is the whole registration.

| Reference | Result |
|---|---|
| `Sylin.Koan.Cache` | Built-in process-memory L1; local-only topology; no peer invalidation is needed. |
| `Sylin.Koan.Cache.Adapter.Sqlite` | Eligible local persistent store; normal store election selects or pins it. |
| `Sylin.Koan.Cache.Adapter.Redis` | Redis remote tier. It references `Sylin.Koan.Communication.Connector.Redis`, which carries peer invalidations to every node over the same Redis. |
| `Sylin.Koan.Communication.Connector.RabbitMq` | A directly intended Communication mesh may carry peer invalidation instead; Cache code does not change. |

Communication always supplies a process-local broadcast floor. External providers replace it only through
direct provider intent or an active layered capability. A named provider pin that does not exist fails boot;
Koan does not silently select a different store or weaken network reach.

## Policy

`[Cacheable]` is the normal entry point:

```csharp
using Koan.Cache.Abstractions.Policies;   // Cacheable
using Koan.Data.Core.Model;               // Entity

[Cacheable(300)]
public class Todo : Entity;

[Cacheable(600, L1TtlSeconds = 60)]
public class Product : Entity;

[Cacheable(60, AllowStaleForSeconds = 10)]
public class HotKey : Entity;
```

The default policy is layered, read-through, partition-aware, tagged by Entity type, and configured to
publish peer invalidations after writes. When no L2 exists, the effective topology is local-only.
Built-in `[Trim]`, `[Lowercase]`, and `[Uppercase]` field hygiene attributes execute as an `IWriteStamp`
(`HygieneWriteStamp`) rather than a `BeforeUpsert` lifecycle handler, so entities carrying hygiene
attributes keep L2 caching enabled (`DATA-0173`).

L1 expiry never exceeds L2 expiry. With no explicit L1 TTL, Koan derives a shorter L1 lifetime; this is
the bounded-staleness fallback when a best-effort invalidation is lost. Invalid `L1 > L2` policies fail boot.

Fresh-or-null is the default. Bounded stale serving exists only when a policy or call explicitly sets
`AllowStaleFor`; this does not schedule or promise background revalidation:

```csharp
var report = await Cache.WithJson<UsageReport>("report:" + tenantId)
    .WithAbsoluteTtl(TimeSpan.FromHours(1))
    .AllowStaleFor(TimeSpan.FromMinutes(10))
    .GetOrAdd(ct => BuildReport(tenantId, ct), ct);
```

Use `[CachePolicy]` when a custom key template, tier, strategy, or tags are genuinely needed. Provider selection is
host infrastructure, not Entity policy: optional `Koan:Cache:LocalProvider` and `Koan:Cache:RemoteProvider` pins
match `ICacheStore.Name` case-insensitively. A pin that names no registered store, or a store of the other
placement, elects nothing: the `cache` node is unavailable as misconfigured, and the first cache call throws the
correction. Within each Local/Remote tier, provider priority and then stable provider identity make automatic
selection deterministic; DI registration order does not decide. Startup facts report the selected `cache:local` and
`cache:remote` receipts as well as the resulting topology.

Every cache setting lives under `Koan:Cache`, and each store's under `Koan:Cache:Adapters:{Memory,Redis,Sqlite}`. The
layer names every record `{code}/k/{key}` and every tag index `{code}/t/{tag}`, where `{code}` is the application code
(`Koan:Application:Code`, else derived from the application name). Two applications on one Sqlite file or one Redis
share no entry and no tag; nodes of one application share both.

Direct entry operations can express semantic tier intent:

```csharp
var local = await Cache.WithJson<UsageReport>("usage:" + tenantId)
    .WithTier(CacheTier.LocalOnly)
    .Get(ct);
```

`LocalOnly` and `RemoteOnly` fail clearly if the requested route is unavailable. `Layered` uses both selected
routes when present and degrades to whichever route exists.

## Request-scoped behavior

```csharp
using (EntityContext.NoCache())
{
    var fresh = await Todo.Get(id);
}

using (EntityContext.RefreshCache())
{
    var rebuilt = await Todo.Get(id);
}

using (EntityContext.WithCacheBehavior(CacheBehavior.ReadOnly))
{
    var cached = await Todo.Get(id);
}
```

With `Koan.Web` referenced, a request's own headers reach these same scopes: `Cache-Control: no-cache`
becomes a refresh, `no-store` a bypass, and `X-Koan-Cache: refresh|bypass|readonly` overrides both.
The middleware is composed for you, before routing, so the scope is in place by the time an Entity
call runs.

Whether it *honours* those headers is an environment decision, because they hand callers a lever on
server-side caching -- anyone can send `no-store` and force an expensive query to miss. Development,
Staging, Test, and CI honour them. Production waits for consent:

```json
{
  "Koan": {
    "Web": {
      "CacheControl": { "HonorClientHeaders": true }
    }
  }
}
```

Without it, production logs which capability it skipped and what would turn it on, and serves normally
([ARCH-0133](../../decisions/ARCH-0133-client-steered-cache-is-a-gate-not-a-pipeline-call.md)).

## Explicit inspection and eviction

```csharp
var one = await todo.Cache.Evict();
var many = await todos.Cache.Evict();
var stream = await Todo.QueryStream(x => x.Done).Cache.Evict();

await Todo.Cache.Flush();
var explanation = Todo.Cache.Explain();
```

Ordinary `Save` and `Delete` already maintain cache state. Use pointwise `Evict()` after an out-of-band
write that bypassed the Entity repository. Scalar, finite, and stream forms preserve the same meaning:
one key removal and peer invalidation request per non-default Entity, in source order, with sequential
backpressure and no batch-atomicity claim.

The fixed-size `EntityCacheEviction` distinguishes entries actually `Removed`, idempotently `Absent`,
and `Skipped` because an unset id could never have been cached. Source/removal failures and cancellation
carry the confirmed prefix through typed exceptions. Store removal and peer carriage are not atomic;
the failing current item may already be partly removed.

`Todo.Cache` remains the type/control plane. `Explain()` does not read or mutate entries; `Flush`,
`Count`, and `Any` operate on policy-derived tags. Pointwise eviction and broad maintenance are not
aliases.

Repository caching and `Evict()` consume one host-owned Entity cache plan. Policy selection, custom
key template, partition/source values, and managed equality-axis scope therefore agree by construction.
Call eviction under the logical context that owns the entry; Koan captures that context once before a
finite or deferred source begins.

Tag flush enumerates matching keys through the elected store and removes each key. Each removal emits the
same peer-key invalidation contract; there is no separate, partially implemented “flush everything” wire command.

## Peer invalidation contract

The correctness boundary is deliberately small:

1. The writer updates the shared L2 and its own L1 through the normal Cache path.
2. Cache emits one internal key invalidation through Communication's `FrameworkBroadcasts` route.
3. Every active node within the elected provider's reach receives a copy.
4. The writer filters its own echo using a per-process origin identity.
5. Peers evict that key from L1 only; they never mutate L2 and never re-broadcast.
6. If a best-effort signal is lost, L1 TTL bounds stale residence.

This is not a public message bus. Cache owns the message meaning; Communication owns provider election,
bounded egress, wire validation, lifecycle, ingress, health, and facts.

`CoherenceMode` controls posture:

| Mode | Behavior |
|---|---|
| `AutoDetect` | Default. A layered topology uses the elected broadcast route; the `cache` node stands on its node optionally, and is degraded (each L1 bounded by its TTL) when only the process-local floor is elected. Non-layered topologies need no peer invalidation. |
| `Required` | A layered topology needs a node-broadcast provider: the `cache` node stands on its node, and without one is unavailable with the correction. The host starts; it is not ready, and the first cache call throws. |
| `Disabled` | Cache sends and applies no peer invalidations. |

There is no catch-up/replay claim, multi-channel duplicate publication, generic coherence SPI, or automatic
retry. A provider that needs one materializes a real use case and its semantics first; the surface grows to
meet a proven need rather than in anticipation of one.

## Startup, health, and agent inspection

Startup logs and Koan composition facts report:

- every available store's placement, priority, and capability interfaces (`ITagIndex`);
- L1/L2 store election and topology;
- coherence mode and active/inactive posture;
- the elected `FrameworkBroadcasts` provider and assurance;
- L1-only receive behavior and the L1-TTL safety bound; and
- materialized policy count plus every resolved Entity entry plan, including its selected strategy/key
  template or its cache-safety exclusion reason.

The same facts appear through `/.well-known/Koan/facts` and `koan://facts` when those host surfaces are present. The
`cache` node in the host's graph carries health and readiness: it is required, and each elected store with something
to reach has a node under it. A store that cannot serve leaves the `cache` node degraded with its reason while the
host stays ready. No cache call fails because a store did: a read is a miss, a write or remove is dropped, and a
remove the store missed is replayed before it serves again. Past the bound of what it remembers, the store's
generation moves instead and every earlier record reads as gone once. Until it returns, another instance can serve a
replaced value until that record expires. A store that keeps a record past its instant (Sqlite) is swept on the host
clock every minute while its node serves; a stop waits for the sweep in hand at most five seconds.

## Deliberate limits

- Redis pub/sub and process-local delivery are best effort; they do not replay missed invalidations.
- RabbitMQ node subscriptions are ephemeral; confirmed publication is not remote handler settlement.
- Peer invalidation is key-scoped and L1-only.
- L1 TTL is part of the correctness posture, not optional decoration for layered caches.
- Store and Communication provider behavior remains provider-specific and visible in facts.
- Pointwise set/stream eviction is sequential and non-atomic; use type/tag flush for broad maintenance.
- Explicit entry eviction is not automatically exposed as an MCP mutation. Governed operational flush
  remains a separate audited control plane.

See the [architecture guide](../../architecture/koan-cache-module.md) for the internal boundary.
The maintainer-facing [cache identity convergence](../../architecture/cache-scope-key-convergence.md)
explains why repository access and explicit eviction share one rendered key plan.
