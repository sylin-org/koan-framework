---
type: GUIDE
domain: communication
title: "Adapter convergence: phase 4 cards (messaging)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: reviewed
  scope: task cards for the messaging layer and its three adapters; paths and counts are as of authoring (branch
    adapter/messaging at 2f3a1b451) and must be verified
---

# Phase 4: messaging

Read [BOOTSTRAP.md](../BOOTSTRAP.md), [specs/core.md](../specs/core.md), then [specs/messaging.md](../specs/messaging.md).
The lane works in its own worktree on `adapter/messaging`; each card is one commit, message ending
"(adapter convergence phase 4, messaging N)". The lane's record is `LEDGER-messaging.md`, not `LEDGER.md`.

Every card's proof includes: build of the projects touched, `Koan.Communication.Tests`, the RabbitMQ suite on
Docker (containers prefixed `koanmsg-`), `pwsh scripts/forge-verify.ps1 -DockerFree`, docs-lint.

Abbreviations as in the spec: `CC` contracts, `RB` RabbitMQ adapter, `IP` in-process runtime, `RC` Redis pub/sub.
Sizes at authoring: `CC` 186, `RB` 585, `IP` 363, `RC` 243, `CommunicationRouter.cs` 674; the 15 spec files in
`Koan.Communication.Tests/Specs` total 1904 lines.

## M1 · Conformance kit from today's in-process specs

**Spec.** messaging 9 (kit), core 9; register R4.
**Start here.** `tests/Suites/Communication/Koan.Communication.Tests/Specs` (15 files),
`Support/CommunicationTestHost.cs`, `Support/LimitedAdapter.cs`; `Koan.Testing.AdapterConformance`.
**Deliver.** `CommunicationAdapterConformance`: one abstract class, partial across files by lane, deriving the
core conformance class, with one hook that composes the adapter under test into the `AddKoan()` host. The 15
files' specs become its methods with their assertions unchanged. `Koan.Communication.Tests` derives it once for
the in-process runtime and keeps only what is the layer's own (election, composition, the gateway).
**Replaces.** The in-process-only fixture adoption (SCM "Spec adoption").
**Ruled.** Its own project, `tests/Suites/Communication/Koan.Communication.AdapterSurface.TestKit`, added to
`Koan.sln` (Q1).
**Proof.** The same spec count passes on in-process before and after. The core class's three specs join in M4, when
the adapters become nodes (the core class requires a node).
**Not here.** RabbitMQ deriving the kit (M6); new mandate specs (each lands with its card).

## M2 · Envelope signing (T5) and the mesh key

**Spec.** messaging 3 "Ingress trust", 5 T5, 11 step 3, 12 decision 2; core 5.6, 5.8.
**Start here.** `Runtime/CommunicationWireCodec.cs`, `Runtime/CommunicationIngress.cs`,
`Runtime/CommunicationRouter.cs:148, :480-505`; `RB:464-489` (`DeriveTrustKey`, `Sign`, `ValidSignature`),
`RabbitMqCommunicationOptions.MeshTrustKey`, `Infrastructure/Constants.cs:45` (signature header).
**Deliver.** The mesh `Secret` through `CredentialResolver`; outside Production a fixed well-known development key
as a `KoanMagic` behind `KoanEnv.Gate`, warned at boot; in Production with no key, no `Authenticated` lane and a
degraded reason, host running. The layer signs the encoded envelope (HMAC-SHA256) and verifies it in fixed time at
ingress for every adapter whose profile trust is below `Authenticated`; a valid signature lifts the delivery to
`Authenticated`, an invalid or missing one settles as `IngressRejected` (new messaging kind over core 5.8).
**Delete, same commit.** RabbitMQ's HMAC, key derivation, signature header and `MeshTrustKey`; RabbitMQ declares
`Unverified`. No intermediate state leaves RabbitMQ unauthenticated (spec 11 rule).
**Ruled (Q4).** Key `Koan:Communication:MeshKey`; the development key a constant in `Infrastructure/Constants`;
`KoanMagic` `communication.mesh-dev-key`; outer HMAC-SHA256 frame; wire schema 3. With no key nothing is signed, a
lane that requires `Authenticated` is unavailable with a reason, one boot warning, everything else flows.
**Proof.** Layer specs with a loopback adapter (signed and delivered; tampered and rejected; the development key never
logged; Production with no key boots and the route says why). RabbitMQ: a forged envelope is dead-lettered. RabbitMQ
Docker suite green.

## M3 · `CommunicationProfile` replaces the descriptor

**Spec.** messaging 4, core 4.
**Start here.** `CC:31-73`; `CommunicationRouter.cs:132-505` (election, eligibility, assurance order).
**Ruled (Q3).** Election identity (id, election kind, reference identities, aliases) stays on the profile.
**Deliver.** `CommunicationProfile` with the five profile values and the election identity;
election reads it; lane eligibility is the profile's `Lanes`.
**Delete.** `CommunicationAdapterCapabilities`, `CommunicationAdapterDescriptor`, the router's flags checks
(`CommunicationRouter.cs:18-42, :487`).
**Proof.** Kit lane specs (`LaneTransport`, `LaneEvents`, `LaneSignals`, `LaneBroadcasts`) on in-process; the
profile specs (`SettlementObservable`, `MaxPayloadBytes` refused before the adapter); election specs unchanged.

## M4 · Contract, binding host (T1) and settlement policy (T3)

**Spec.** messaging 2, 3 "Settlement" and "Failure", 5 T1 and T3, 7; core 5.2, 5.3, 5.9; register R22, R28.
**Start here.** `CC:106-186`; `IP:65-140, 213-227`; `RB:81-150, 222-285, 413-444, 501-524`;
`Runtime/CommunicationHostedService.cs`; `RabbitMqHealthContributor.cs`.
**Deliver.** `ICommunicationAdapter` as `Profile`, `Open`, `Bind(BoundQueue, DeliverySink)`, `Publish`,
`Settle(Delivery, Settlement)`, `Close`; `Settlement` (`Ack`, `Requeue`, `DeadLetter`, `Drop`); the binding host
on `AdapterWorker` with each adapter as a node (drain: `inactive`, reason `stopping`); the settlement policy from
outcome, lane and count; `FailureMap` with `NoRoute` and `IngressRejected`. In-process and RabbitMQ move onto it.
**Delete.** `Start`, `Stop`, `IsReady`, `CommunicationAdapterHost`, `CommunicationDeliveryOutcome` as the dispatch
result, `CommunicationAdapterException` (`Unavailable` → core `Unreachable`), both adapters' lifecycle machines,
RabbitMQ's settle tree, `RabbitMqHealthContributor` (R22).
**Proof.** Kit `SettlementMeaning`, `FailureClassification`; `/health/ready` and facts show both nodes; a stop
reports `stopping` and drains within the bound. If the explore step shows more than ~25 files, split host (M4a)
from settlement (M4b) and say so in the ledger first.
**Split.** M4a: the contract on every adapter and the settlement policy in the layer, held by a layer spec. M4b:
adapters as nodes, the binding host on `AdapterWorker`, `FailureMap`; deletes `IsReady`,
`CommunicationAdapterException` and `RabbitMqHealthContributor`; the kit's `SettlementMeaning` and
`FailureClassification` and the core conformance derivation.

## M5 · `BoundedInbox` (T4), redelivery and overload

**Spec.** messaging 3 "Redelivery", "Overload", "Message identity"; 4 `IBrokerRedelivery` fallback; 5 T4.
**Start here.** `IP:142-211, 259-337`; `CommunicationOptions.InProcessBacklogBytes`;
`Publishing/PublisherConfirmWindow.cs:19`.
**Deliver.** `BoundedInbox` per binding (byte budget, one sequential reader on the worker, overload rule,
abandoned deliveries settled on stop); the layer's delivery count by message id in a `BoundedMemo` (lost on
restart, stated in facts); in-process redelivers Transport and Events up to the lane limit, then dead-letters by
the layer's fallback (logged, counted, degraded guarantee in facts); RabbitMQ's confirm window bounded.
**Delete.** In-process `LocalBinding` queue, byte budget and consume loop; the unbounded confirm queue.
**Proof.** Kit `RedeliveryLimit`, `OverloadMeaning`, `MessageIdentity` on in-process. In-process `IP` ≈ 70 lines.

## M6 · RabbitMQ rebuilt and proved

**Spec.** messaging 2, 4, 5 T2, 7, 9, 10; core 5.4, 5.6, 5.7; register R21.
**Start here.** `RB:114-134, 301-364, 532-584`; `Discovery/RabbitMqDiscoveryAdapter.cs:25-27, :59-60`;
`RabbitMqCommunicationOptions.cs:9-12`; `Infrastructure/Constants.cs:55-62`; `tests/Suites/Core/Koan.Core.Probe.Tests`.
**Deliver.** T2 topology names over `IdentifierComposer` (AMQP 255 bytes as profile grammar); `IBrokerRedelivery`
and `IBrokerDeadLetter`; compose (route, `auto`, credential through `CredentialResolver`, no `koan/koan`, no raw
`RABBITMQ_URL`), reach (probe on the route), provision through `ProvisioningGate`, verify. The RabbitMQ test project
derives `CommunicationAdapterConformance` and the core class.
**Delete.** RabbitMQ naming, credential defaults, unused constants, the full-connection discovery check; the RabbitMQ
row and reference in `Koan.Core.Probe.Tests` (R21).
**Proof.** The kit on Docker; capability specs (count survives a consumer restart; a poison message on the
dead-letter queue after the limit); fallback specs with both interfaces hidden. `RB` ≈ 420 lines across the package.

## M7 · Redis pub/sub in `Koan.Communication.Connector.Redis`

**Spec.** messaging 2, 7, 11 step 5, 12 decision 1.
**Start here.** `RC` (243), `src/Koan.Cache.Adapter.Redis/Initialization/RedisCacheModule.cs`,
`Options/RedisCacheBroadcastOptions.cs`; `src/Koan.Redis` (the route-keyed connection holder).
**Deliver.** The connector on T1, T2, T4 and T5 (it earns `Authenticated`); its lane offer independent of cache
settings (per question Q5); the Redis cache package references it.
**Delete.** `RC`, its ingress channel and pump, channel hashing, `RedisCacheBroadcastOptions`.
**Proof.** Its own test project derives the kit for `Broadcasts`; the cache coherence suite on Redis still passes.
`RC` ≈ 70 lines.

## Design questions

Open until the consultant rules; recorded in `LEDGER-messaging.md` when answered.
