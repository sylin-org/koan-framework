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
| M4b | Adapters as nodes, the binding host on `AdapterWorker` (T1), `FailureMap` | Done | this commit (merge point 1) | Communication 83, RabbitMQ 15, Redis cache 6, Cache.Topology 149, Jobs 177 and Sqlite 142, EntityLanguage 28, forge docker-free, docs |
| M5 | `BoundedInbox` (T4), redelivery, overload | Not started | | |
| M6 | RabbitMQ rebuilt and proved | Not started | | |
| M7 | Redis pub/sub connector | Not started | | |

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
