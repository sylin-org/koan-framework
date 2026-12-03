# Sylin.Koan.Redis technical notes

As the shared Redis runtime owner, `RedisModule` owns endpoint configuration, autonomous discovery, connection construction,
and host-lifetime disposal.
It registers StackExchange.Redis's `IConnectionMultiplexer` for ordinary
single-endpoint consumers and implements `IRedisConnectionProvider` for source-aware modules.

The provider holds connections in the core `RouteHolder<IConnectionMultiplexer>`: one multiplexer per distinct
connection string, opened lazily and once, kept for the host's life (bounded at 128 endpoints) and disposed with the
provider. The provider supplies only how to open one. The standard DI alias resolves the default multiplexer from the
provider; StackExchange.Redis disposal is idempotent, so the container and the holder disposing it is safe. Malformed and unavailable endpoints fail at this boundary with redacted, Redis-specific
corrections.

The backend is the node `redis` in the host's graph (`RedisAdapter`, core layer 2). Its route is the default
connection string without the password (`auto` is discovered at reach), its credential is that password, optional,
and its profile bounds the probe and first use by 5 s on the host clock. Its probe, which discovery uses too, speaks
RESP on one socket: it sends `PING`, reads one reply line, and is bounded only by its token. It never presents the
password; `NOAUTH` proves the server is there, and the node is accepted when it holds a credential.
`RedisAdapter.Failures` is the one meaning of Redis's failures for every family on the backend: an error reply's code,
read by the probe or thrown by the client as a `RedisServerException`, and the client's connection and timeout
failures. The cache store and the Redis communication connector declare it as their map. The node is not required for host readiness until the key-value rebuild
makes election its source.

This package has no Data, Cache, or Communication semantics. A Data adapter decides source/database routing and Data
health; a Cache adapter decides tier placement, cache capabilities, and invalidation meaning. Consequently a
Cache-only application does not activate a Data provider merely because both can use Redis.

Configuration precedence is `ConnectionStrings:Redis`, `Koan:Redis:ConnectionString`, `REDIS_URL`, then
`REDIS_CONNECTION_STRING`; absent explicit configuration (or `auto`), Koan discovery probes its candidates (`REDIS_URLS`, the container
instance `redis:6379`, Aspire, and the well-known local `localhost:6379`) and uses the first that answers. Nothing answering
leaves the value `auto`, and the provider refuses it with a correction; no unprobed address is substituted.

The package consumes endpoints supplied by standard Aspire/Compose/container/managed topology; it does not reference
AppHost packages or create resources.
