---
type: GUIDE
domain: communication
title: "Adapter convergence: messaging lane ledger (phase 4)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: reviewed
  scope: the messaging lane's record on branch adapter/messaging; folded into LEDGER.md by the consultant at merge
---

# Messaging lane ledger

Cards: [tasks/phase-4-messaging.md](tasks/phase-4-messaging.md). Branch `adapter/messaging`, worktree
`koan-wt/messaging`. Docker containers of this lane are prefixed `koanmsg-`.

Commits are named as they stand after the rebase onto `arch/greenfield-v2` at `579d71da5` (merge point 1, after
M4b); the M4b row says "this commit".

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| M0 | Cards | Done | `1d475ccee` | consultant's rulings, 2026-12-03 |
| M1 | Conformance kit from today's in-process specs | Done | `a0cc9d769` | 64/64, forge docker-free, docs |
| M2 | Envelope signing (T5) and the mesh key | Done | `aafad3280` | Communication 68, RabbitMQ 15 (Docker), Redis cache 6 (Docker), forge docker-free, docs |
| M3 | `CommunicationProfile` replaces the descriptor | Done | `ee772efe0` | solution build, Communication 67, RabbitMQ 15, Redis cache 6, Cache.Topology 149, Jobs 177 and Sqlite 142, EntityLanguage 28, forge docker-free, docs |
| M4a | Contract (`Open`, `Bind`, `Settle`, `Close`) and the settlement policy (T3) | Done | `f9b48d9ca` | Communication 76, RabbitMQ 15, Redis cache 6, Cache.Topology 149, forge docker-free, docs |
| M4b | Adapters as nodes, the binding host on `AdapterWorker` (T1), `FailureMap` | Done | `133a3a299` (merge point 1) | Communication 83, RabbitMQ 15, Redis cache 6, Cache.Topology 149, Jobs 177 and Sqlite 142, EntityLanguage 28, forge docker-free, docs |
| M5 | `BoundedInbox` (T4), redelivery, overload | Done | `8e8ad7e90` | Communication 90, RabbitMQ 15, Redis cache 6, Cache.Topology 149, Jobs 177 and Sqlite 142, EntityLanguage 28, forge docker-free, docs |
| M6 | RabbitMQ rebuilt and proved | Done | `837fff393` | Communication 90, RabbitMQ 53+21 skipped (3 runs in a row beside other lanes' containers), Core.Probe 19, Redis cache 19, Cache.Topology 152, Jobs 177 and Sqlite 142, EntityLanguage 28, forge docker-free, docs |
| M7 | Redis pub/sub connector | Done | this commit | Redis connector 7+46 skipped (Docker), Communication 90, RabbitMQ 53, Core.Probe 19, Redis cache 19, Cache.Topology 152, Jobs 177 and Sqlite 142, EntityLanguage 28, forge docker-free, docs |

## Consultant rulings (2026-12-03)

| # | Ruling |
|---|---|
| Q1 | New projects and their `Koan.sln` entries are allowed; the kit is its own TestKit project, as data's is. |
| Q2 | The `Koan.Core.Probe.Tests` row and reference removal is this lane's (M6). `Koan.Cache.Adapter.Redis` is the cache lane's: M7 builds the connector and its tests and makes no edit there; this ledger lists the cache-package changes M7 implies, and both paths may coexist on this branch only if election stays deterministic. |
| Q3 | Election identity (id, election kind, reference identities) stays on `CommunicationProfile`; descriptor fields the router does not read are dropped. |
| Q4 | With a key, every adapter whose trust is below `Authenticated` signs and verifies; a missing or invalid signature is always `IngressRejected`. With no key (Production without one) nothing is signed, those adapters stay `Unverified`, a lane that requires `Authenticated` is unavailable with a reason, the node is degraded with one boot warning, and everything else flows. Key `Koan:Communication:MeshKey`; the development key a constant in `Koan.Communication`'s `Infrastructure/Constants`; `KoanMagic` capability `communication.mesh-dev-key`; an outer HMAC-SHA256 frame; wire schema 3. The key is held and compared as a `Secret`; the development key appears in no log or fact. |
| Q5 | The Redis connector offers Broadcasts whenever referenced and its route resolves, `Layered` over the in-process floor, pinnable as today; when its route does not resolve it does not offer, the floor serves, and the node says why. |
| Q6 | The Redelivery mandate applies in-process too: a failing in-process handler runs up to 5 times before dead-letter. |
| Q7 | No `Koan.Testing` change expected: a node whose binding has no `IAdapterProbe` passes the core class. |
| Q8 | The codec's own `JsonSerializerOptions` and the outbox loops are recorded as rows; the outbox loops are the data lane's. |
| Q9 | Rulings fold into the cards in the commit of the slice they affect. |

## Entries

### M1 · Conformance kit from today's in-process specs — Done

**Explore.** Business sentence: every messaging adapter proves the same lane semantics an application relies on
(acceptance before handler completion, an independent copy per receiver group, zero-receiver Events accepted,
context flow, lifetime, burst and binding independence, broadcast reach). Owner: the messaging layer's test kit,
one abstract class (core 9, register R3/R4). Closest pattern: `tests/Suites/Data/AdapterSurface/Koan.Data.AdapterSurface.TestKit`
(not a test project, carries the registry generator so its fixtures are discovered). Failure boundary: none in
production code; the kit is test-only.

**Delivered.** `tests/Suites/Communication/Koan.Communication.AdapterSurface.TestKit`: `CommunicationAdapterConformance`,
one abstract partial class with `AdapterId`, `AssuranceName`, `Compose(IServiceCollection)` and `Start(...)`; 11 spec
partials holding the adapter-meaningful methods of 11 of the 15 spec files, names and assertions unchanged except that
the literals `"in-process"` and `"process-memory"` read `AdapterId` and `AssuranceName`; the six fixture files moved
under the kit's `Support`, plus `ScopedFixtures`. `Koan.Communication.Tests` derives it once (`InProcessConformance`)
and keeps the layer's own specs: election, channel routing, module lifecycle, the gateway, the payload limit
(`LimitedAdapter`), the in-process backlog option, and broadcast election. `Koan.Communication.csproj` grants the kit
internals (framework broadcasts are internal contracts).

**Proof.**

| Check | Result |
|---|---|
| Build: kit, `Koan.Communication.Tests` | 0 errors, 0 warnings |
| `Koan.Communication.Tests` before (base `9c7276023`) | 64 / 64 |
| `Koan.Communication.Tests` after, rebased on `23daab7f8` (in-process through the kit, plus layer specs) | 64 / 64 |
| `forge-verify -DockerFree` | GREEN, 5 of 5 |
| `docs-lint` | Errors: 0 |
| `skills-verify -Structure` | passed |

**Deviations.**
- The kit does not derive the core `AdapterConformance` yet: the core class asserts that the adapter declares a node in
  the graph, and no messaging adapter is a node before M4. The derivation lands in M4.
- Not every spec of the 15 files moved: tests of the in-process backlog option, the payload limit and broadcast
  election are the layer's own and stay. Helpers they shared with moved tests (`Bound`, `WaitUntil`, `PageSize`, `Page`)
  are duplicated in the staying classes; the moved copies of two colliding helpers are renamed `EventSource` and
  `BurstWaitUntil`.
- The broadcast fixtures are defined twice (kit: `KitProbeBroadcast`; the layer's election spec: `ProbeBroadcast`),
  because the election spec's adapter is not a kit concern.

**App-visible behaviour changes.** None.

**Consolidation seen.**
- RM1 · `src/Koan.Communication/Runtime/CommunicationWireCodec.cs:43` builds its own reflection
  `JsonSerializerOptions(JsonSerializerDefaults.Web)` beside core's JSON defaults; AOT wants a source-generated context.
  Owning seam: core's JSON defaults with a generated context in the layer. (Q8.)
- RM2 · R28's outbox loops (`KoanOutboxSweeper`, `KoanOutboxProcessor`) live in `Koan.Data.Core`: the data lane's. (Q8.)

**Seen, not done.** None.

### M2 · Envelope signing (T5) and the mesh key — Done

**Explore.** Business sentence: a host's messages over a broker reach handlers with authenticated context only when
Koan verified them, and a forged one never runs a handler. Smallest expression: one setting,
`Koan:Communication:MeshKey`, shared by the mesh; nothing in development. Owner: the layer (router at publish and
ingress); the adapter carries bytes. Closest pattern: RabbitMQ's own HMAC (`RB:464-489`), lifted. Failure boundary:
a bad frame is `IngressRejected`, settled as a dead letter; no key in Production makes a route unavailable, not the
host.

**Delivered.**
- `MeshSignature` (`Runtime/MeshSignature.cs`, 119 lines): the key through `CredentialResolver` as a `Secret`
  (revealed only inside the MAC, its bytes zeroed after); outside Production the published development key, the
  `communication.mesh-dev-key` `KoanMagic` through `KoanEnv.Gate`, one boot warning; in Production with no key, none,
  one boot warning. A frame is a version byte and the HMAC-SHA256 of the encoded envelope, verified in fixed time.
- The router elects on the lifted trust: an `Unverified` adapter carries `Authenticated` context when a key is present.
  It seals at publish and opens at ingress for every route whose adapter declares `Unverified`.
  `CommunicationDeliveryOutcome.IngressRejected` (new) tells the adapter to dead-letter at once.
- No key, and a route that needs `Authenticated` through an `Unverified` adapter: the route is elected with the reason
  `unavailable-no-mesh-key` (projected in facts), it is not bound, its adapter is not started for it, and a send on it
  fails `Unavailable` with a correction naming the key. The host starts.
- A signed publication counts its 33-byte frame against the adapter's declared payload limit
  (`CommunicationRouteDecision.Published`). Wire schema 3.
- RabbitMQ: `DeriveTrustKey`, `Sign`, `ValidSignature`, the signature header, the derivation prefix and
  `MeshTrustKey` deleted; it declares `Unverified` and rejects `IngressRejected` without requeue. 585 → 545 lines.
- Docs: Communication README (the key, in application terms) and TECHNICAL; RabbitMQ README and TECHNICAL.

**Proof.**

| Check | Result |
|---|---|
| Build: Koan.Communication, RabbitMQ, the three test projects | 0 errors, no new warnings |
| `Koan.Communication.Tests` | 68 / 68 (4 new: `MeshSignatureSpec`) |
| `Koan.Communication.Connector.RabbitMq.Tests` (Docker, Testcontainers) | 15 / 15 (1 new: a forged envelope is dead-lettered with reason `rejected`) |
| `Koan.Cache.Adapter.Redis.Tests` (Docker; Redis broadcasts are now signed) | 6 / 6 |
| `forge-verify -DockerFree` | GREEN, 5 of 5 |
| `docs-lint` | Errors: 0 |

**Deviations.**
- The node is not degraded yet: no messaging adapter is a node before M4. Until then the no-key state is the boot
  warning and the route's reason in facts; M4 puts the reason on the node.
- The card named a kit `IngressTrust` spec. A tampered frame needs a hook inside the adapter, so the layer's rule is
  proved by a loopback adapter in `MeshSignatureSpec`, and RabbitMQ's by a forged publication in its own suite. The kit
  spec arrives with the profile (M3), where an adapter's declared trust is readable.
- An expectation changed by ruling Q4: `ProviderElectionSpec.Unverified_provider_is_ineligible_for_composed_authenticated_context`
  becomes `..._carries_composed_authenticated_context_only_through_the_layer_signature` (the route is signed and
  `authenticated`); the no-key refusal is in `MeshSignatureSpec`.

**App-visible behaviour changes.**
- RabbitMQ no longer derives its signing key from the broker password. In Development, Test and Staging a mesh
  signs with the published development key, with a boot warning. In Production, set `Koan:Communication:MeshKey` on
  every host. Without it, Transport and Events over RabbitMQ carry nothing and a send fails with a correction; the
  framework signal lanes still flow.
- `Koan:Communication:RabbitMq:MeshTrustKey` is gone; the key is `Koan:Communication:MeshKey`.
- Wire schema 2 → 3, signature in a frame, not a header: hosts on the old version and the new one do not
  exchange messages.
- Redis cache broadcasts are signed too (the Redis adapter declares `Unverified`).

**Consolidation seen.**
- RM3 · `CommunicationRouteDecision.Assurance` and `.IngressTrust` (`Runtime/CommunicationRouteDecision.cs:21-37`)
  spell enum values as strings by hand, and `Constants.Transport`/`Constants.Events` restate `"in-process"` and
  `"process-memory"` (`Infrastructure/Constants.cs:24-36`). Owning seam: `CommunicationProfile` (M3).

**Seen, not done.** None.

### M3 · `CommunicationProfile` replaces the descriptor — Done

**Explore.** Business sentence: an adapter says what it is in values, and listing a lane is its promise; the lane's
conformance specs, not a flags check, hold it to that. Owner: `Koan.Communication.Adapters`. The router reads every
descriptor field except the capability flags (Q3: nothing else to drop).

**Delivered.**
- `CommunicationProfile(Id, Lanes, Assurance, IngressTrust)` with `Election` (`CommunicationElection`: `Referenced`,
  `Layered`, `BuiltIn`), `References`, `Aliases`, `SettlementObservable`, `MaxPayloadBytes`.
  `ICommunicationAdapter.Profile` replaces `Descriptor`.
- Deleted: `CommunicationAdapterDescriptor`, `CommunicationAdapterCapabilities`, the router's four requirement sets and
  its missing-capability refusal. Lane eligibility is the profile's `Lanes` plus ingress trust.
- In-process, RabbitMQ and the test adapters state profiles. `FrameworkBroadcastSpec` (one spec left after M1:
  "a provider without node fan-out cannot claim broadcasts") is deleted: the flag it asserted no longer exists, and
  `LaneBroadcasts` in the kit holds the rule.
- Cache package, by ruling (contract shape only): `src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs`,
  its descriptor field and property become a `CommunicationProfile` (`Layered`, references unchanged, `Unverified`
  as before). No behaviour change.
- M2 fix found by this proof: `MeshSignature` required `IConfiguration`, so a container without one (cache topology
  specs) failed to build the router. Configuration is now optional; no configuration means no configured key.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | succeeded |
| `Koan.Communication.Tests` | 67 / 67 (68 − the deleted flag spec) |
| `Koan.Communication.Connector.RabbitMq.Tests` (Docker) | 15 / 15. One run under the solution build's load failed the 200-send 500 ms timing spec; it passed twice alone |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 6 / 6 |
| `Koan.Tests.Cache.Topology` | 149 / 149 (after the M2 fix above; 148 / 149 before it) |
| `Koan.Jobs.Tests` | 177 passed, 8 skipped |
| `Koan.Jobs.Adapter.Sqlite.Tests` | 141 / 142 in a 12-minute run under other lanes' load; the failing timing spec (`different_entities_run_concurrently`) passed twice alone |
| `Koan.Tests.EntityLanguage` | 28 / 28 |
| `forge-verify -DockerFree` | GREEN, 5 of 5 |
| `docs-lint` | Errors: 0 |

**Deviations.**
- The card named kit lane specs. Their gate (a kit method returns early for a lane the profile does not list) lands in
  M6, with RabbitMQ, the first adapter that lacks a lane; in-process lists all four.
- `CommunicationRouteDecision`'s hand-written string spellings (RM3) stay: they are fact text, not profile data.

**App-visible behaviour changes.** None. A third-party adapter now states a `CommunicationProfile`; there are no
capability flags to declare.

**Consolidation seen.** None new.

**Seen, not done.** `Koan.Jobs.Tests` skips 8 specs on the base too (not this lane's).

### M4a · The contract and the settlement policy — Done

**Split, as the card allows.** The explore step counted 13 source and test files for the contract alone and about 15
more for nodes, the worker and the failure map, so M4 is two commits. M4a moves every adapter onto the new contract
and puts settlement in the layer. M4b makes each adapter a node, moves the binding loops onto `AdapterWorker` with a
bounded drain, replaces `CommunicationAdapterException` with a `FailureMap`, and deletes `IsReady` and
`RabbitMqHealthContributor` (R22).

**Delivered.**
- `ICommunicationAdapter` is `Profile`, `Open(mesh)`, `Bind(BoundQueue, DeliverySink)`, `Publish`,
  `Settle(Delivery, Settlement)`, `Close`, plus `IsReady` until M4b. `Start`, `Stop` and `CommunicationAdapterHost`
  are deleted. `BoundQueue` replaces `CommunicationAdapterBinding` and carries the mesh.
- `Settlement` (`Ack`, `Requeue`, `DeadLetter`, `Drop`); `Delivery` (queue, bytes, the adapter's native handle);
  `DeliverySink`, the one place an adapter hands a delivery. `CommunicationDeliveryOutcome` is now internal: no adapter
  sees an outcome.
- The router builds one sink per adapter. It dispatches, records the outcome on the publication's operation where
  settlement is observable (`CommunicationOperation.Mark`, moved from the in-process runtime), decides the settlement
  (`CommunicationRouter.Decide`, T3) and has the adapter apply it. A delivery's outcome is claimed once, so a stop that
  abandons a handler and the handler itself never both count it.
- T3 as of this slice: handled or filtered → `Ack`; signature fails → `DeadLetter`; failed while the host stops →
  `Requeue`; failed on a node queue (broadcast) → `Drop`; failed otherwise → `Requeue`. The delivery count joins it in
  M5.
- RabbitMQ: `Open` connects and declares the exchanges; `Bind` declares and consumes one queue; `Settle` is the only
  native settle call (`Requeue` is a counted reject, or an uncounted nack while stopping; `DeadLetter` and `Drop` are
  rejects without requeue). Its own settle tree is deleted. `Close` is the former `Stop`.
- In-process: `Open`, `Bind` (one backlog and consumer per queue, added to the route table copy-on-write), `Settle` a
  no-op until M5 (a failed delivery fails once, as before).
- Cache package, by ruling (contract shape only): `src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs`.
  `Start` becomes `Open` (records the mesh) and `Bind` (subscribes once per contract, as before, adding each queue to
  that contract's list); the pump hands each message to the queue's sink; `Settle` is a no-op; `Stop` becomes `Close`.
  The "active" boot line no longer counts contracts, since `Open` runs before the binds. No other change.
- Tests: the four test adapters move onto the contract; `MeshSignatureSpec`'s loopback asserts settlements (`Ack`,
  `DeadLetter`) instead of outcomes. New `SettlementPolicySpec` (9 cases) holds T3.

**Proof.**

| Check | Result |
|---|---|
| build of the touched projects and their test projects | succeeded |
| `Koan.Communication.Tests` | 76 / 76 (67 + 9 policy cases) |
| `Koan.Communication.Connector.RabbitMq.Tests` (Docker) | 15 / 15 |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 6 / 6 |
| `Koan.Tests.Cache.Topology` | 149 / 149 |
| `forge-verify -DockerFree` | GREEN, 5 of 5 |
| `docs-lint` | Errors: 0 |

**Deviations.** The kit's `SettlementMeaning` and `FailureClassification` and the core conformance derivation land in
M4b, when adapters are nodes: the core class requires a node, and failure classification needs the `FailureMap`. The
policy is held by a layer spec here.

**App-visible behaviour changes.** None. A third-party adapter implements `Open`, `Bind`, `Settle` and `Close` and
settles only what Koan tells it to.

**Consolidation seen.** None new.

### M4b · Adapters as nodes, the binding host (T1), `FailureMap` — Done

**Delivered.**
- `CommunicationBindingHost` (T1): each elected adapter is a required node `communication:{provider}` that the router
  declares in the host's graph, with two steps. Validate degrades the node when one of its routes needs the mesh key
  and has none (reason `NotConfigured`, correction naming `Koan:Communication:MeshKey`). Provision opens the adapter
  and binds its queues to the host's sink, only when one of its routes carries anything, and closes the adapter
  again when it fails. The host is an `AdapterWorker` on that node: on stop the node turns inactive for reason
  `stopping`, every delivery that arrives from then on is returned unhandled (`Requeue`, marked `Interrupted`),
  the deliveries in a handler finish within the drain bound (the handler timeout), then the handlers still running
  are cancelled and the adapter is closed.
- The settlement policy (T3, `Decide`) moved with the sink into the binding host.
- `CommunicationProfile.Failures`: the adapter's `FailureMap`. The router classifies what `Publish` throws through
  it and raises `AdapterFailureException` with the node id. Messaging's kinds: `CommunicationFailureKind.NoRoute`
  (over `NotFound`) and `IngressRejected` (over `Unauthenticated`), as `CommunicationFailure` meanings. Unavailable
  becomes core `Unreachable`; the route with no mesh key is `Unauthenticated`. The coordinators read
  `FamilyKind is NoRoute` for "no receivers".
- `Delivery.Interrupted`: a delivery Koan returned unhandled because the host is stopping. RabbitMQ settles it with
  an uncounted nack, as before.
- Deleted: `ICommunicationAdapter.IsReady`, `CommunicationAdapterException`, the router's `Start`, `Stop` and state,
  both adapters' lifecycle machines (RabbitMQ's state, abort token, in-flight tracking and startup wrapper;
  in-process's state and `EnsureAvailable`), in-process's own no-route refusal (the router's applies),
  `RabbitMqHealthContributor` and its registration (R22).
- RabbitMQ's failure map: a returned mandatory publication is `NoRoute`, an unconfirmed one `Timeout`,
  `BrokerUnreachableException` and `AlreadyClosedException` `Unreachable`.
- `MeshSignature` no longer warns when there is no key: the degraded node says it once, and only when a lane needs
  the key.
- Cache package, by ruling (contract shape only): `src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs`.
  `IsReady` is removed (its own state check stays, inline); its `CommunicationAdapterException`s become
  `AdapterFailureException`s of the same meaning (`Unreachable`; `Timeout` for its publish timeout;
  `InvalidRequest` for a lane it does not claim). No other change.
- The kit derives core's `AdapterConformance` (`Node` is `communication:{AdapterId}`; the default `Configure`
  composes the adapter) and gains `SettlementMeaning` (handled, filtered), `FailureClassification` (no route) and
  `Drain` (a stopped host reports the node inactive for `stopping`; facts name the node).
- Docs: Communication and RabbitMQ `TECHNICAL.md`, RabbitMQ `README.md`. RabbitMQ `TECHNICAL.md` still said wire
  schema 2; it says 3, as M2 made it.

**Proof.**

| Check | Result |
|---|---|
| build of the touched projects and their test projects | succeeded |
| `Koan.Communication.Tests` | 83 / 83 (76 + core's three on the in-process node + four kit specs) |
| `Koan.Communication.Connector.RabbitMq.Tests` (Docker) | 15 / 15 |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 6 / 6 |
| `Koan.Tests.Cache.Topology` | 149 / 149 |
| `Koan.Jobs.Tests` | 177 passed, 8 skipped (as on the base) |
| `Koan.Jobs.Adapter.Sqlite.Tests` | 142 / 142 |
| `Koan.Tests.EntityLanguage` | 28 / 28 |
| `forge-verify -DockerFree` | GREEN, 5 of 5 |
| `docs-lint`, `skills-verify -Structure` | Errors: 0; structure passed |

**Changed expectations.**
- `ProviderElectionSpec.Unavailable_explicit_provider_fails_startup_without_local_fallback` becomes
  `..._leaves_the_host_running_its_node_unavailable_and_never_falls_back`: the host starts, the node is unavailable
  with the adapter's failure, a send fails, and in-process receives nothing.
- `MeshSignatureSpec` (Production, no key) also asserts the node is degraded with the key in its correction.
- `RabbitMqTransportSpec`: the health-contributor assertions become node assertions (elected: required and ready,
  the graph ready; unelected: no node).
- `RabbitMqDeliverySpec` (forged envelope) waits for the node before it writes straight to a queue, since boot no
  longer waits for the binds.

**App-visible behaviour changes.**
- A provider that cannot open no longer stops the host. Its node is unavailable with the reason, `/health/ready`
  reports it, the graph retries it, and a publication on its routes fails; there is still no local fallback.
- Boot does not wait for adapters to open and bind. A publication waits for its adapter's node to be ready (up to
  30 s).
- The `communication.rabbitmq` health contributor is gone; the required node `communication:rabbitmq` replaces it.
- On host stop, a delivery that has not reached its handler is returned unhandled: a broker keeps it, in-process
  fails it. Before, in-process ran its whole backlog before stopping. Deliveries already in a handler still finish.
- An adapter implements no lifecycle state and no readiness; it declares a `FailureMap` and lets its exceptions
  propagate. A publication failure is an `AdapterFailureException` (as the inner exception of the lane's own).

**Consolidation seen.**
- RM4: a delegate `IInitializationStep` is written twice, `DataSourceNodes.Step` (data) and
  `CommunicationBindingHost.Step` (messaging). Core could offer one.

**Seen, not done.**
- The Redis coherence adapter keeps its own state machine (ruling: contract shape only), so after a failed `Bind` the
  layer's reopen is refused and its node stays unavailable until restart. M7 replaces the adapter.

### M5 · `BoundedInbox` (T4), redelivery and overload — Done

**Delivered.**
- `BoundedInbox` (T4), public in the layer: one bound queue's backlog, bounded by bytes, with one sequential reader
  that hands each delivery to the queue's sink off its own thread and abandons a handler that ignores the host's
  stop. An offer never waits. An arrival to a full inbox is refused: failed in settlement as overflowed where the
  publisher observes settlement, otherwise dropped and counted (`Dropped`); each overflow episode logs one warning and
  one recovery note. `Settle(delivery, Requeue)` puts a delivery back past the budget (it was already admitted); an
  interrupted one, or one arriving after `Close`, is failed. `Close` fails what waits and abandons what runs. M7's
  Redis connector offers into it.
- The in-process runtime is a route table of inboxes: 91 lines with its profile and comments (was 363). Its `Settle`
  forwards to the delivery's inbox, so a requeued delivery is delivered again.
- Redelivery (messaging 3): `Decide` reads the lane and the message's failure count. A failed Transport or Events
  delivery is requeued until its message has failed more than `RedeliveryLimit` (5) times, then dead-lettered; a
  failed framework signal or broadcast is dropped; stopping still requeues, marked interrupted. The count is the
  adapter's when it is an `IBrokerRedelivery`, else the binding host's, by message identity (the envelope's operation
  and ordinal, which the router's dispatch now returns with the outcome) in core's `BoundedMemo` (4096 messages per
  host), forgotten at the final settlement. An envelope that never decoded has no identity and is dead-lettered at
  once.
- The publication's operation is marked only at the final settlement, so an observable settlement counts a
  redelivered message once.
- `IBrokerRedelivery` (`DeliveryCount`) and `IBrokerDeadLetter` (`DeadLetterName`) are declared in the layer.
  RabbitMQ implements `IBrokerDeadLetter` now (it already dead-letters to the group's queue); `IBrokerRedelivery` and
  both capability specs are M6's. Without `IBrokerDeadLetter` the host logs each dead letter with a running count.
- Facts: each Transport and Events bounds fact states the redelivery limit, who counts (the provider, or memory with
  the count lost on restart) and where a dead letter goes (the provider, or logged and lost: degraded).
- RabbitMQ's confirm window is bounded: 128 in flight, 128 waiting, and a publication beyond those is refused at once
  as core `Overloaded` (`AdapterFailureException`, retry-safe, nothing published). The unbounded wait queue is gone.
- Kit: `RedeliveryLimit` (a poison message is handled 6 times, never a 7th; an observable settlement fails once),
  `MessageIdentity` (two poison messages sent together each get their own 6 attempts) and `OverloadMeaning` (with the
  receiver held, 50 sends return accepted and the receiver then gets all 51).
- Deleted: in-process `LocalBinding`, its consume loop, abandonment and overflow logging (now the inbox's);
  `PublisherConfirmWindow`'s `int.MaxValue` queue.
- Docs: Communication `README.md` and `TECHNICAL.md`, RabbitMQ `README.md` and `TECHNICAL.md`, the Communication
  reference.

**Proof.**

| Check | Result |
|---|---|
| build of the touched projects and their test projects | succeeded |
| `Koan.Communication.Tests` | 90 / 90 (83 + `RedeliveryLimit`, `MessageIdentity`, `OverloadMeaning` + four more policy cases) |
| `Koan.Communication.Connector.RabbitMq.Tests` (Docker) | 15 / 15 |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 6 / 6 |
| `Koan.Tests.Cache.Topology` | 149 / 149 |
| `Koan.Jobs.Tests` | 177 passed, 8 skipped (as on the base); the first run failed the timing spec `InMemoryLedgerSpec.claims_cost_the_same_beside_a_deep_backlog_that_is_not_due`, which passed alone three times and in a full rerun (it touches no messaging) |
| `Koan.Jobs.Adapter.Sqlite.Tests` | 142 / 142 |
| `Koan.Tests.EntityLanguage` | 28 / 28 |
| `forge-verify -DockerFree` | GREEN, 5 of 5 |
| `docs-lint`, `skills-verify -Structure` | Errors: 0; structure passed |

**Changed expectations.**
- Kit `A_handler_past_the_handler_timeout_is_cancelled_its_delivery_fails_and_its_binding_moves_on` becomes
  `..._is_cancelled_its_binding_moves_on_and_its_delivery_is_redelivered`: the second delivery is not held, the
  cancelled first one comes back after it and is handled, so settlement is 2 delivered and 0 failed, observed
  `timed:2, timed:1` (ruling Q6).
- `SettlementPolicySpec` decides from the lane and the failure count instead of the queue scope (13 cases).
- `RabbitMqDeliverySpec` (poison): still 6 attempts, but the first-death reason is `rejected`, not `delivery_limit`:
  Koan dead-letters past the limit before the queue's own limit applies.

**App-visible behaviour changes.**
- In-process: a failed Transport or Events delivery is redelivered up to 5 times (it ran once before), then
  dropped with an error log; its settlement fails once, at the end.
- RabbitMQ: a failed competing-group framework signal (Jobs wake hints) is dropped, no longer redelivered by the
  broker.
- RabbitMQ: a publisher more than 256 publications ahead of the broker's confirms gets an immediate `Overloaded`
  failure instead of waiting without bound.

**Seen, not done.**
- A dead letter logged by the layer is counted only in its log line; the node has no counter to carry it. A node
  counter would belong in core.
- The adapter's `Overloaded` exception passes through the router without the node id, as any
  `AdapterFailureException` an adapter raises itself does.
- RM5 · Owner: Jobs. `Koan.Jobs.Tests` `InMemoryLedgerSpec.claims_cost_the_same_beside_a_deep_backlog_that_is_not_due`
  is a timing spec that failed once on this lane's proof and passed alone three times and in a full rerun. The
  consultant recorded it as a flaky base test, not this lane's; not chased here.

### M6 · RabbitMQ rebuilt and proved — Done

**Delivered.**
- T2, the layer's names: `CommunicationNames` (public, `Koan.Communication.Adapters`) issues a mesh's root, dead-letter
  root, each queue and its dead-letter queue, and each route, over core's `IdentifierComposer` under the adapter's
  `CommunicationProfile.Names` grammar (a name past the limit is clamped with a hash). The names are the ones RabbitMQ
  composed before, byte for byte, so no broker topology moves.
- The contract: `Open(CommunicationNames names, AdapterNode node, CancellationToken ct)`. The binding host issues the
  names once per mesh and passes the node, whose route and credential are resolved. `CommunicationProfile` gains
  `Names`, `Route`, `DiscoveryService` and `Credential`, which the binding host copies into the node's declaration, so
  core composes the credential, probes the route (the adapter is an `IAdapterProbe`) or asks discovery for `auto`.
  `CommunicationRedelivery.Limit` (5) is the public mandate both the layer and RabbitMQ's backstop read.
- RabbitMQ: route `ConnectionStrings:RabbitMq` without its password, or `auto`; credential the password, from the
  connection string or `Koan:Communication:RabbitMq:Password`, through core's `CredentialResolver`; probe the AMQP
  0-9-1 protocol header answered by the broker's first frame, shared with discovery; exchanges and queues created
  only where `ProvisioningGate` allows, checked passively elsewhere with the missing name in the node's reason;
  `IBrokerRedelivery` reads the quorum queue's `x-delivery-count`; `IBrokerDeadLetter` names the group's dead-letter
  queue; `AuthenticationFailureException` is `Unauthenticated` in its failure map. The adapter is 455 lines and the package
  682 (was 687): the naming, discovery and credential code left, and the probe, the gate's passive checks and the
  route split came in. The card's estimate of about 420 for the package is not met; the remaining bulk is the
  AMQP calls the spec keeps (channels, declarations, consumers, settlement, recovery settings).
- Kit: `Prepare` lets an adapter add its settings to every kit host, and each kit host is its own mesh. The kit is now adapter-honest: `RequireLane` skips a fact (xunit `Assert.Skip`) when the router elects another
  adapter for its lane, so an adapter is held only to the lanes its profile lists; `Observable` gates every settlement
  assertion on the lane's adapter reporting settlement; every effect is awaited with a bounded poll (`Until`,
  `Patience`, 30 s); the foundation facts expect the elected route's own reason, trust, assurance and payload text.
  In-process keeps every assertion it had and gains two (the handler-failure attempt count, the cancelled stream's
  handler count).
- RabbitMQ's test project derives the kit (`RabbitMqConformance`), and with it core's `ProbeContract`,
  `SecretRedaction` and `HostClock`. New `RabbitMqCapabilitySpec`: the failure count survives a consumer restart
  (`IBrokerRedelivery`), and with both interfaces hidden the layer counts and its facts say the count is lost on
  restart and dead letters are lost. `IBrokerDeadLetter` stays proved by the poison spec in `RabbitMqDeliverySpec`.
  `RabbitMqTopologySpec` proves the names over `CommunicationNames`, `NameLimits` (every issued name within 255
  bytes and unique for a 300-character mesh), a route that never carries the password, and a refused publication
  past the confirm window's waiting bound.
- R21 closed: the RabbitMQ row and project reference leave `Koan.Core.Probe.Tests`.
- Cache package, contract shape only: `RedisCacheCommunicationAdapter.Open(string mesh, ...)` becomes
  `Open(CommunicationNames names, AdapterNode node, ...)`, reading `names.Mesh`; and the bind lock below. No other change.
- Deleted: RabbitMQ `Topology` naming (`Exchange`, `DeadLetterExchange`, `Queue`, `DeadLetterQueue`, `Route`,
  `MessageType`, `Slug`, `Hash`), `ResolveEndpoint` and its discovery call, the `MessageId` broker property, the
  `koan`/`koan` credential defaults, the discovery adapter's `RABBITMQ_URL` candidate, credential injection and full
  AMQP connection probe, and the unused constants (`DeliveryLimit`, `ExchangePrefix`, `ExchangeGeneration`,
  `DeadLetterSuffix`, `DefaultApplicationSlug`, `ClientNamePrefix`, `EnvironmentUrl`, `DefaultUsername`,
  `DefaultPassword`, the container environment names, `DataPath`, `HealthCheckCommand`, `ContainerImageReference`,
  `StartupPriority`, `DiscoveryHealthTimeout`, `OrchestrationHealthTimeout`, `Health`, `Configuration.Username`).
- Concurrent binding (consultant ruling A, 2026-12-03): the binding host binds one node's queues at most
  `Constants.Node.ConcurrentBinds` (8) at a time, and the contract says `Bind` may run concurrently for one node's
  groups. Found when the kit joined RabbitMQ's suite: binding 24 groups in turn overran the provision step's 30 s on a
  loaded machine, so the node was not ready and facts failed at random (52/1, 49/4, one run hung). A real application
  with many receiver groups pays the same cost, so this is the layer's policy, not a test workaround. RabbitMQ's
  consumer list is appended under one lock.
- Cache package, a second edit (ruled, K6 deletes the adapter): `RedisCacheCommunicationAdapter.Bind` takes a
  one-permit `SemaphoreSlim` around its body, since its route table and subscription lists were not safe for
  concurrent binds.
- Docs: RabbitMQ `README.md` and `TECHNICAL.md`, Communication `TECHNICAL.md`.

**Proof.**

| Check | Result |
|---|---|
| `Koan.Communication.Tests` | 90 passed |
| `Koan.Communication.Connector.RabbitMq.Tests` (Docker) | 53 passed, 21 skipped (Events facts; Events route to the floor), three runs in a row with 9 to 11 other lanes' containers up: 3 m 9 s, 1 m 49 s, 1 m 11 s |
| `Koan.Core.Probe.Tests` (R21) | 19 passed |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 19 passed |
| `Koan.Tests.Cache.Topology` | 152 passed |
| `Koan.Jobs.Tests` / `Koan.Jobs.Adapter.Sqlite.Tests` | 177 passed, 8 skipped / 142 passed |
| `Koan.Tests.EntityLanguage` | 28 passed |
| `forge-verify -DockerFree` | GREEN, 5 of 5 (one earlier run read RED 4 of 5 on a loaded machine and GREEN on rerun) |
| `docs-lint` | Errors 0 |
| `skills-verify -Structure` | passed |

Before concurrent binding and the expiry policy the RabbitMQ suite failed at random on a loaded machine: 52/1, 49/4,
and one run that hung until xUnit's pipeline failed; the same overrun (the node not ready within its 30 s step) and
the broker refusing quorum declarations explain every failure seen.

**Changed expectations.**
- `RabbitMqTopologySpec`: the naming facts read `CommunicationNames`; the delivery-limit argument reads
  `CommunicationRedelivery.Limit`. `RabbitMqDeliverySpec` reads the dead-letter queue from `CommunicationNames`.
- Kit, every fact on an adapter that does not observe settlement: the handler's effect is awaited and asserted,
  settlement only where observable. `Handler_failure...` asserts `CommunicationRedelivery.Limit + 1` attempts on any
  adapter; `Stream_cancellation...` asserts the handler ran exactly for the accepted prefix; the broadcast fact waits
  for the adapter's node before it broadcasts (a best-effort broadcast sent before the queue is bound is lost).
- On RabbitMQ the kit skips 21 Events facts (its profile does not list Events; they route to the floor) and runs 53.

**App-visible behaviour changes.**
- RabbitMQ has no default credentials: a route with no user and no `Password` connects as the client's default
  user, which RabbitMQ admits only on loopback. Set the user in the connection string or `Username`.
- `RABBITMQ_URL` is no longer read; use `ConnectionStrings:RabbitMq`.
- In Production, RabbitMQ creates no exchange or queue unless `Koan:AllowMagicInProduction` is set; the node is
  unavailable with the missing name and the gate's refusal until the topology exists.
- The node probes the broker with one handshake before it opens, so a wrong address fails in reach with a
  correction, and refused credentials are `Unauthenticated`.
- Broker messages no longer carry `message_id`; the message identity travels in the envelope.

**Seen, not done.**
- RM6 · `ProvisioningGate` takes the source's consent, and RabbitMQ has no consent setting the spec names, so it
  passes none; a deployment that wants RabbitMQ to create its topology in Production uses the framework-wide magic.
  A per-adapter consent would be a spec decision.
- RM8 · Owner: messaging, test hygiene done here. A host binds every receiver group its application contains: the
  RabbitMQ test host holds 24 Transport receivers (16 from the kit, 8 from RabbitMQ's own specs) and declares 48
  quorum queues (each group and its dead-letter queue) whichever fact it runs; Events stay on the floor there. That is a
  real application's shape and is not split. What broke the suite was accumulation: each kit host is its own mesh, so
  every test left 48 durable quorum queues on the one broker, thousands over a run, until the broker slowed and then
  refused (`INTERNAL_ERROR - Cannot declare quorum queue`). `RabbitMqFixture` now sets a broker policy that deletes a
  queue unused for 20 s, so only live hosts' queues remain. A production mesh is stable and does not accumulate.
- The spec draws `Open(ct)`; the adapter needs the names and its resolved route and credential from somewhere, and
  passing the node and the layer's names is the leanest way that gives an adapter no graph access.

### M7 · Redis pub/sub connector — Done

**Delivered.**
- New package `Koan.Communication.Connector.Redis` (`src/Connectors/Communication/Redis`), referencing
  `Koan.Communication` and the shared backend `Koan.Redis`. The adapter is 145 lines, the package 189 with its module
  and options; it owns subscribe, publish and unsubscribe, nothing else.
- It carries `FrameworkBroadcasts` only, `Layered`, `BestEffort`, `Unverified` (a mesh key earns `Authenticated` by
  Koan's signature). Q5: it lists the lane only while the shared backend's route is not `auto`; without one it offers
  nothing, warns at boot, and the built-in floor carries broadcasts. Its node takes the backend's route and credential
  (`RedisAdapter.Declare`) and the backend's `PING` probe, so an unreachable Redis degrades the node with the
  backend's reason.
- Channels are the layer's names: `names.Root + "." + names.Route(lane, channel, contract)`. Each bound queue has
  its own subscription and its own `BoundedInbox`; `Koan:Communication:Redis:BacklogBytes` (16 MiB) is its budget.
- Its failure map: `NOAUTH`/`WRONGPASS` unauthenticated, `NOPERM` forbidden, connection unreachable, timeout timeout.
- Tests: `Koan.Communication.Connector.Redis.Tests` derives the kit (`RedisConformance`: broadcast, drain and core's
  `ProbeContract`, `SecretRedaction`, `HostClock`; the 46 Transport and Events facts skip, those lanes route
  elsewhere) and `RedisBroadcastSpec`: a broadcast reaches both nodes of a two-host mesh, and with no route the floor
  carries it.
- Docs: the package's `README.md` and `TECHNICAL.md`.

**Proof.**

| Check | Result |
|---|---|
| `Koan.Communication.Connector.Redis.Tests` (Docker) | 7 passed (kit broadcast and drain, core's `ProbeContract`, `SecretRedaction`, `HostClock`, both `RedisBroadcastSpec` facts), 46 skipped (Transport and Events facts) |
| Every M6 check | as M6, the same run: this tree held both slices |

**Coexistence with the cache package (Q2).** No edit to `src/Koan.Cache.Adapter.Redis`. Both broadcast providers may
be registered on this branch: both are `Layered` and `BestEffort`, and the connector's `[ProviderPriority(200)]` is
above the cache provider's 100, so the connector is elected whenever both are active. A direct reference to RabbitMQ
still wins the lane by assurance (durably acknowledged).

**What K6 implies for the cache package** (for the cache lane; none done here):
- Delete `Coherence/RedisCacheCommunicationAdapter` (its subscription, ingress channel and pump, channel hashing),
  `Options/RedisCacheBroadcastOptions` and its binding, `Constants.BroadcastProviderId`, `BroadcastIngressCapacity`,
  `DefaultChannelName` and `ProviderPriority`, the module's `FrameworkBroadcasts` setting line, and the
  `InternalsVisibleTo` of `Koan.Communication` to it if nothing else needs it.
- Reference `Koan.Communication.Connector.Redis` instead, so a Redis L2 cache with coherence brings Redis broadcasts.
  The cache provider listed the lane only when Redis was the active remote tier and coherence was on; the connector
  lists it whenever the backend has a route. If coherence must stay the only thing that lights Redis broadcasts, that
  is a cache-lane decision; the leaner reading is that a referenced connector is intent.
- Its specs that pin `redis-cache` as the broadcast provider id read `redis`.

**App-visible behaviour changes.**
- A host that references the connector and has a Redis route broadcasts across its mesh over Redis; before, only a
  Redis cache with coherence did.

**Seen, not done.**
- The adapter resolves `IRedisConnectionProvider` from the container in `Open`, not by injection: the backend's
  provider throws on construction when its route is `auto`, and the adapter is constructed for election before
  anything knows whether it will be elected. A lazy connection on the backend side would remove that; it is
  `Koan.Redis`'s change, not this lane's.
