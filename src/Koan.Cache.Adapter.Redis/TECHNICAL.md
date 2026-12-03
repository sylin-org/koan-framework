# Sylin.Koan.Cache.Adapter.Redis technical notes

`RedisCacheStore` is pure Remote Cache storage. The package references `Sylin.Koan.Communication.Connector.Redis`,
which carries `FrameworkBroadcasts` (the cache's peer invalidations among them) over Redis pub/sub whenever the Redis
backend has a route. Cache owns invalidation meaning and decides whether it publishes and listens (coherence on, with
a distributed tier); Communication owns carriage, election, lifecycle, ingress, health, and facts.

The package consumes the standard `IConnectionMultiplexer` registered by `Sylin.Koan.Redis`. Endpoint discovery,
connection pooling, orchestration, and disposal therefore have one backend owner. Cache-only applications do not
activate Data Redis; applications that reference both adapters reuse the same default connection.

The store declares priority 100 for Remote Cache storage. Its node stands on the shared `redis` node, and its own
failure map gives the Redis client's errors and the server's error replies one meaning each.
