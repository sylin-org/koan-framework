# Sylin.Koan.Cache.Adapter.Redis

Redis Remote Cache provider. It brings the Redis broadcast connector, which carries peer L1 invalidations to every
node.

## Install

```powershell
dotnet add package Sylin.Koan.Cache.Adapter.Redis
```

Keep `builder.Services.AddKoan()`. Referencing the package contributes Redis as the Remote Cache candidate and
references `Sylin.Koan.Communication.Connector.Redis`, which carries framework broadcasts over the same Redis.

## Meaningful result

With a reachable Redis backend, two application nodes share the Remote entry and peer L1 invalidations without any
Cache-specific registration or transport code.

Connection ownership comes from the transitive `Sylin.Koan.Redis` backend. Configure `ConnectionStrings:Redis` once;
referencing this package does not activate a Redis Data provider. When Data Redis is also referenced, both adapters
share the same host-owned default `IConnectionMultiplexer`.

Cache-specific settings live under `Koan:Cache:Adapters:Redis`: the database. The connector's own settings live
under `Koan:Communication:Redis`; the application code is the broadcast mesh. The store keeps the names the cache
layer issues (`{code}/k/{key}`, `{code}/t/{tag}`) as they are, so the application code separates applications on one
Redis; there is no key or tag prefix to set.

## Guarantees and limits

- Redis is the Remote tier. Each record is one string with a Redis expiry at the instant the layer gave; tags are
  Redis sets of record names (`ITagIndex`). Expiry, sliding and staleness are the cache layer's and read the host clock.
- The store runs the Cache adapter kit, the same contract Memory and Sqlite run.
- Backend durability depends on the operator's Redis persistence and replication configuration.
- The cache publishes and applies peer invalidations when coherence is on and the topology has a distributed tier.
  The `cache` node stands on the connector's node: optionally under `AutoDetect`, required under `Required`.
- Redis pub/sub is best effort. It provides no replay, remote settlement, or missed-invalidation catch-up.
- L1 TTL bounds stale residence when a broadcast is lost.

See [TECHNICAL.md](TECHNICAL.md) for the backend and capability boundaries.
