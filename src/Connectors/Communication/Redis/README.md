# Sylin.Koan.Communication.Connector.Redis

`Sylin.Koan.Communication.Connector.Redis` carries Koan's framework broadcasts (cache coherence, configuration
refresh and other every-node notices) to every node of a mesh over Redis pub/sub, on the shared Redis backend the
host already uses:

```powershell
dotnet add package Sylin.Koan.Communication.Connector.Redis
```

## Meaningful result

```csharp
using Koan.Communication.Signals;

services.AddFrameworkBroadcast<PriceListChanged, ClearPriceCache>();

signals.TryBroadcast(new PriceListChanged());   // every node of the mesh handles it
```

A reference is the routing decision. `AddKoan()` discovers the connector and elects Redis for
`FrameworkBroadcasts/default`; Transport, Events and FrameworkSignals keep their own providers.

## Connection

The connector has no connection of its own. It uses the shared Redis backend (`Sylin.Koan.Redis`): its route is
`ConnectionStrings:Redis`, or discovery when that is `auto`. When the backend has no route the connector offers
nothing, warns at boot, and the built-in process-local floor carries broadcasts.

## What acceptance means

Best effort. Redis pub/sub keeps nothing: a node that is not subscribed when a broadcast is published never sees it,
and the publisher learns no settlement. Broadcasts are notices whose loss a later broadcast or a TTL repairs.

## Options

| Setting | Default | Meaning |
| --- | --- | --- |
| `Koan:Communication:Redis:BacklogBytes` | 16 MiB | Bytes of broadcasts one bound queue holds while its handler catches up; past it, arrivals are dropped and counted. |

## Deliberate limits

- FrameworkBroadcasts only. Transport and Events need acknowledgement, which pub/sub cannot give.
- No dead letter and no redelivery: a broadcast whose handler fails is dropped, as on every provider.
