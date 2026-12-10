# Koan Communication Redis technical notes

## Provider boundary

`RedisCommunicationAdapter` is a thin adapter over the messaging layer. It owns the pub/sub mechanics only: subscribe,
publish, unsubscribe. The layer owns names (`CommunicationNames`), settlement policy, signing, and the bounded inbox
(`BoundedInbox`) that holds each bound queue's arrivals; the shared Redis backend owns the connection, the route and
the probe.

## Election

The profile is `Layered`, listing `FrameworkBroadcasts` only while the backend's route is not `auto`, so an unrouted
backend leaves the floor in place. A direct package or project reference is application intent. Its
`[ProviderPriority(200)]` sits above the cache package's own Redis broadcast provider (100), so election stays
deterministic while both exist.

## Channels

A publication travels on `names.Root + "." + names.Route(lane, channel, contract)`, a literal channel. Each bound queue
subscribes on its own and has its own inbox, so one slow handler holds only its own backlog.

## Node

The node's route and credential are the backend's (`RedisAdapter.Declare`), and its reach probe is the backend's
`PING`. A node that cannot reach Redis is degraded with the reason; the host keeps running.

## Trust

Redis gives no ingress trust (`Unverified`). With a mesh key, Koan's signature earns `Authenticated`, and its send
time and nonce refuse a stale or replayed broadcast. In Production, a connection without `ssl=true` logs one warning
naming the Redis host; the connector still connects. With no mesh key a Production host refuses to start while this
connector carries broadcasts, unless `Koan:Communication:AllowUnsignedMesh=true`.
