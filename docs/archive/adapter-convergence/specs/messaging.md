---
type: GUIDE
domain: communication
title: "Layer spec: messaging"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: proposal under ARCH-0151 and the core spec; nothing is implemented; facts cite the storage, cache and
    messaging inventory (SCM), the infra core-needs brief (S) and source
---

# Layer spec: messaging

Method: [README](README.md). Parent: [core](core.md). Evidence:
[SCM](../inventory/storage-cache-messaging.md), [S](../inventory/core-needs-infra.md), `raw/messaging-*.md`,
`raw/cache-redis.md`. `CC` = `src/Koan.Communication/Adapters/CommunicationAdapterContracts.cs`;
`RB` = `src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs`;
`IP` = `src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs`;
`RC` = `src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs`.

## 1. Scope and chain

core → messaging → RabbitMQ, in-process (built-in), Redis pub/sub (moving to its own package, decision 1). The layer is
`Koan.Communication`. It already owns nearly the whole flow: the wire envelope and its codec
(`Runtime/CommunicationWireCodec.cs:40-53`), route election (`Runtime/CommunicationRouter.cs`), the payload limit
(`Runtime/TransportCoordinator.cs:70`), settlement counting and context ingress. An adapter moves opaque bytes.

The lanes keep their meanings. **Events**: something happened to the Entity; a publication with no receiver is
accepted. **Transport**: an isolated copy of current Entity state is distributed; a publication with no receiver
group fails with `NoRoute`. **FrameworkSignals** and **FrameworkBroadcasts** are framework traffic: one consumer
group per signal, every node for a broadcast.

## 2. What an adapter is, after

```csharp
sealed class RabbitMqTransport : ICommunicationAdapter, IAdapterProbe,
    IBrokerRedelivery, IBrokerDeadLetter                         // capabilities
{
    // from core: Profile, Probe, FailureMap; the worker (core 5.9) owns start, stop, drain and dispose order
    CommunicationProfile Profile { get; }                         // (new) lanes, Assurance, IngressTrust,
                                                                  // SettlementObservable, MaxPayloadBytes
    Task Open(CancellationToken ct);                              // connect on the route
    Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct);  // provision and consume
    ValueTask<CommunicationAdapterAcceptance> Publish(CommunicationAdapterPublication p, CancellationToken ct);
    ValueTask Settle(Delivery d, Settlement s, CancellationToken ct);      // the native ack, requeue, reject
    Task Close(CancellationToken ct);
}
```

`BoundQueue` (new) carries names only the layer builds (T2). `DeliverySink` (new) is today's
`CommunicationAdapterHost.Dispatch` (`CC:131-155`), returning a `Settlement` (new: `Ack`, `Requeue`, `DeadLetter`,
`Drop`) instead of an outcome.

| Adapter | Keeps (SCM "Irreducible") | Lines today → kept |
|---|---|---|
| **RabbitMQ** | durable direct exchanges (`RB:114-127`); quorum-queue arguments (`RB:548-557`); confirm channel (`RB:105-112`); `BasicPublish` mandatory and persistent (`RB:172, 185-190`); `PublishException.IsReturn` → `NoRoute` (`RB:195`); ack, nack, reject (`RB:418-428`); `BasicQos`; consumer; connection recovery settings (`RB:87-95`); exclusive auto-delete node queues (`RB:322-327`); AMQP userinfo and Aspire key in discovery | 905 → ~420 |
| **In-process** | a route table and one offer per bound group into the layer's inbox (T4) | 363 → ~70 |
| **Redis pub/sub** | driver subscribe and publish, literal channels (`RC:47, :133, :236`) | 243 → ~70 |

Removed from RabbitMQ: start, stop and dispose machinery (~113, `RB:81-150, 222-285, 501-524`), naming (53,
`RB:532-584`), settle decision tree (~31, `RB:413-444`), HMAC (~26, `RB:464-489`), discovery defaults and `auto`
(core 5.4, 5.6). From in-process: its lifecycle (~96), queue, byte budget and consume loop (~120). From Redis: its
lifecycle (~50), ingress channel and pump (~42), channel hashing (10).

## 3. Mandates

| Mandate | Rule | Changes | Proved by |
|---|---|---|---|
| Lane semantics | An adapter that lists a lane in its profile passes that lane's spec: Transport and Signals deliver to one consumer per group, every group; Events add "zero receivers is accepted"; Broadcasts reach every node. This replaces the `[Flags]` invariants the router checks (`Runtime/CommunicationRouter.cs:18-42, :487`). | none in behaviour; the declaration changes | `LaneTransport`, `LaneEvents`, `LaneSignals`, `LaneBroadcasts` (new; from `TransportSemanticsSpec`, `EventSemanticsSpec`, `FrameworkBroadcastSpec` in `tests/Suites/Communication/Koan.Communication.Tests`) |
| No route | Transport and Signals with no bound group: `NoRoute`. Events with none: accepted with zero targets. | none (`IP:99-102`, `RB:195` already agree) | `LaneTransport`, `LaneEvents` |
| Settlement | The layer decides from the handler outcome, the lane and the delivery count (T3); the adapter applies the native call. | RabbitMQ (own tree, `RB:413-444`); in-process (own mapping, `IP:213-227`) | `SettlementMeaning` (new) |
| Redelivery | Transport and Events: a failed delivery is redelivered up to the lane limit (default 5, today's `DeliveryLimit`), then dead-lettered. Signals and Broadcasts: not redelivered. | in-process (fails once, `IP:213-227`); RabbitMQ node queues keep drop (Broadcasts) | `RedeliveryLimit` (new) |
| Overload | A receiver's bounded inbox never blocks the sender. When full, an arrival settles failed with core `Overloaded` where settlement is observable, otherwise it is dropped and counted on the node. A publisher's confirm window is bounded the same way. | Redis (drops newest silently, `RC:86-96`); RabbitMQ (confirm queue unbounded, `Publishing/PublisherConfirmWindow.cs:19`) | `OverloadMeaning` (new) |
| Message identity | The message id travels inside the layer's envelope, not in a broker property; a receiver sees it. Delivery is at least once on `Acknowledged` and above: no de-duplication is promised. | RabbitMQ sets a property never read (`RB:173`); both declare `MessageIdentity` | `MessageIdentity` (new) |
| Ingress trust | `Authenticated` is earned by the layer's signature (T5), never declared by an adapter. A failed signature settles `DeadLetter` with the kind `IngressRejected` (new, over core 5.8). | RabbitMQ (own HMAC, rejects without a kind, `RB:418`); Redis (sets none: `Unverified`) | `IngressTrust` (new) |
| Failure | `FailureMap` to core kinds; messaging adds `NoRoute` and `IngressRejected`. `CommunicationAdapterException.Unavailable` becomes core `Unreachable`. | RabbitMQ (`RB:195-217`), Redis (`RC:156`) | `FailureClassification` (core) |

## 4. Capabilities and profile data

The `[Flags] CommunicationAdapterCapabilities` enum goes (core 4). `ContractIdentity`, `SnapshotCopy`,
`ContextCarriage` and `MessageIdentity` are the layer's envelope and codec: every adapter has them by carrying bytes.
`TypedGroups`, `GroupFanOut`, `NodeFanOut`, `ZeroTargetEvents` and `BoundedAcceptance` are lane semantics, proved by
the lane specs.

**Profile data** (values with no behaviour, each owed a spec):

| Value | Type | RabbitMQ | In-process | Redis |
|---|---|---|---|---|
| `Lanes` | list | Transport, Signals, Broadcasts | all four | Broadcasts |
| `Assurance` | ordered level, used by election (`CommunicationRouter.cs:470-474`) | DurablyAcknowledged | ProcessMemory | BestEffort |
| `IngressTrust` | ordered level: what the transport gives before the layer's signature | Unverified | HostTrusted | Unverified |
| `SettlementObservable` | yes/no | no | yes | no |
| `MaxPayloadBytes` | number or none; enforced by the layer (exists) | from options | none | none |

**Capabilities:**

| Interface | Kind | Limit members | Fallback | Has it |
|---|---|---|---|---|
| `IBrokerRedelivery` (new) — `DeliveryCount(Delivery)` | mechanism | — | the layer counts by message id in core's memo; the count is lost on restart, and facts say so | RabbitMQ (quorum `x-delivery-count`) |
| `IBrokerDeadLetter` (new) — `Settle(d, DeadLetter)` routes natively; `DeadLetterName(queue)` | guarantee (the message survives) | — | logged and counted by the layer, and recorded in facts as a degraded guarantee | RabbitMQ (DLX, `RB:337-350, 552-554`) |

## 5. Tools

| Tool | Replaces | Adapter still supplies |
|---|---|---|
| T1 Binding host over core's `AdapterWorker` — `Open`, `Bind` per binding, bounded drain (the node is `inactive` with reason `stopping`, core 5.2), `Close`, dispose order, state on the node | three state machines: `IP:65-140` (~96), `RB:81-150, 222-285, 501-524` (~113), `RC:67`, `:214` (~50) | `Open`, `Bind`, `Close` |
| T2 Topology names over core 5.7 — mesh slug, lane, hashed channel, group and contract, version particle, dead-letter suffix | `RB:532-584` (53); `RC:233-243` (10) | grammar as profile data (AMQP 255 bytes) |
| T3 Settlement policy — outcome, lane and count to `Settlement` | `RB:413-444` (~31); `IP:213-227` (15); `RC:191-219` dispatch (part of ~29) | native ack spelling |
| T4 `BoundedInbox` (new) — per-binding queue with a byte budget, one sequential reader, overload rule, abandoned deliveries settled on stop | `IP:142-211, 259-337` (~150); `RC:86-96, 191-219` (~42) | nothing (in-process); offers from a subscription (Redis) |
| T5 Envelope signing — HMAC over the encoded envelope inside the payload, key per decision 2, fixed-time verify at ingress (`Runtime/CommunicationIngress.cs`) | `RB:464-489` (~26) and its header (`Infrastructure/Constants.cs:45`) | nothing |
| Codec, router, payload limit, settlement counting, outbox (exist) | — | — |

## 6. Contribution points

| Point | Receives | Answered by |
|---|---|---|
| Context carriage (exists, `Semantics/CommunicationContextPlan.cs:11`) | composed context | tenancy, identity and other scoping modules |

## 7. Initialization steps

| Tier | RabbitMQ | In-process | Redis |
|---|---|---|---|
| Compose | route via `ServiceDiscoveryAdapterBase`, `auto` per core 5.4 (replaces `RabbitMqDiscoveryAdapter.cs:59-60`); credential via core 5.6 (no `koan/koan`, no raw `RABBITMQ_URL`); mesh key (Q2) present when a lane requires `Authenticated` | — | route from `Koan.Redis`; mesh key as RabbitMQ |
| Reach | probe on the route (replaces a full connection per discovery check, `Discovery/RabbitMqDiscoveryAdapter.cs:25-27`) | — | `PING` |
| Provision | exchanges, then each claimed binding's queue and dead-letter queue, through core's gate (`RB:114-134, 301-364`) | route table | subscribe |
| Verify | every claimed binding consuming → ready | — | subscribed → ready |

A cache coherence coordinator depends on whichever node carries `FrameworkBroadcasts` ([cache](cache.md) §7).

## 8. Catalog slot

On the adapter node: its profile and bound capabilities. On each lane and channel: the route decision (exists,
`Runtime/CommunicationRouteDecision.cs`). On each binding: its inbox (T4) or its broker queue names (T2).

## 9. Specs

- **Kit:** `CommunicationAdapterConformance` (new), built from the 15 spec files in `Koan.Communication.Tests` that run
  only on the in-process runtime today (`CommunicationTestHost.cs`); RabbitMQ and Redis derive from no shared base
  (SCM "Spec adoption").
- **Mandate specs, every adapter:** the four lane specs for the lanes its profile lists; `SettlementMeaning`,
  `RedeliveryLimit`, `OverloadMeaning`, `MessageIdentity`, `IngressTrust`; core's `ProbeContract`,
  `SecretRedaction`, `NameLimits`.
- **Capability specs:** `IBrokerRedelivery` (count survives a consumer restart); `IBrokerDeadLetter` (a poison
  message is on the dead-letter queue after the limit).
- **Fallback specs:** both interfaces hidden on RabbitMQ: the layer counts and dead-letters.
- **Profile specs:** `SettlementObservable` true means acceptance reports target groups; `MaxPayloadBytes` is
  refused before the adapter is called.

## 10. Removed

`CommunicationAdapterCapabilities`; `CommunicationAdapterDescriptor` (its values move to the profile);
`CommunicationDeliveryOutcome` as the dispatch result; `ICommunicationAdapter.Start`, `Stop`, `IsReady`;
`CommunicationAdapterException.FailureKind.Unavailable`; RabbitMQ `DeriveTrustKey`, signature header, `Topology`
naming, `PublisherConfirmWindow`'s unbounded queue, credential defaults, unused constants
(`Infrastructure/Constants.cs:55-62`); in-process `LocalBinding` queue and byte budget; Redis ingress channel, pump
and its options (`RedisCacheBroadcastOptions`).

## 11. Order of work

1. Core steps 2, 5, 6 (failure kinds, node graph, `AdapterWorker`).
2. The conformance kit from today's in-process specs, unchanged, so the in-process runtime proves it first.
3. T5 and the mesh key (decision 2), with RabbitMQ's own HMAC removed in the same step. **Rule:** no step leaves
   RabbitMQ without message authentication; its HMAC goes only where the layer's signature replaces it.
4. T1, T3, T4 and the profile replacing the descriptor; **in-process** and **RabbitMQ** prove the layer: one
   process transport, one broker, every lane and both capabilities between them.
5. Redis pub/sub on T1, T2, T4, in `Koan.Communication.Connector.Redis`; with T5 in place it earns `Authenticated`.

## 12. Decisions

Decided by the owner on 2026-12-02.

| # | Question | Decision |
|---|---|---|
| 1 | Where the Redis pub/sub transport lives | Its own package, `Koan.Communication.Connector.Redis`, referenced by the Redis cache package. It owes the messaging conformance class, and its lane offer no longer depends on cache settings. |
| 2 | Where the mesh signing key for T5 comes from | A configured mesh `Secret`, resolved by core's `CredentialResolver` and verified in fixed time; `Koan.Security.Trust` is unchanged. It works with nothing configured: outside Production the layer uses one fixed, well-known development key (every host of a mesh must hold the same key, so it cannot be generated per process), declared as a `KoanMagic` behind `KoanEnv.Gate`, with a warning at boot. In Production with no key the mesh has no `Authenticated` lane, the node is degraded with that reason, and the host still runs. |

**Other technologies.** Connectors are grouped by what the technology is, as data's are: queue brokers
(RabbitMQ), publish and subscribe (Redis), and logs (Kafka, when one is written). Today each group has one
adapter, so none has a sub-layer: `CommunicationProfile` and the capability interfaces (`IBrokerRedelivery`,
`IBrokerDeadLetter`) state the differences. A group gets a sub-layer when its second adapter shows the shared
code, and a log connector's offsets, partitions and consumer groups are that sub-layer's first candidates.

The questions as they were put:

| # | Question | Options | Recommendation |
|---|---|---|---|
| 1 | The Redis pub/sub transport lives in the cache package and offers itself only when the cache store is Redis and coherence is on (`RC:49`) | Keep it there; or `Koan.Communication.Connector.Redis`, referenced by the Redis cache package | Its own package: it is a messaging adapter, owes the messaging kit, and its lane offer stops depending on cache settings |
| 2 | Where the mesh signing key for T5 comes from; core 5.6 no longer allows deriving it from a credential, and `Koan.Security.Trust` holds only issuer key rings today (`Issuer/EcdsaKeyRing.cs:12`) | (a) a symmetric mesh key added to `Koan.Security.Trust`; (b) a configured mesh `Secret` resolved by core's `CredentialResolver`, verified in fixed time, with no change to Trust; (c) no layer signature: `IngressTrust` states that trust is the broker's access control | (b): it uses parts core already has, adds no type to Trust, and keeps the secret out of logs by core's `Secret` mandate. A host with no mesh secret has no `Authenticated` lane, and election says so. (a) becomes worth it only when keys must rotate without a restart |
