# Koan Communication technical notes

## Ownership

`Koan.Communication` owns two Entity-facing intents—Event occurrence and Entity Transport—and two
internal framework routes: stable competing groups and every-active-node broadcast. It owns
typed handler discovery, copy boundaries, opaque context carriage, bounded publication, local
dispatch, settlement, and composition facts. Data.Core contributes only `EntityCardinality`; it has
no reference to Communication.

The public lanes remain distinct. Events own occurrence/details/fan-out policy; Transport owns
snapshot/receiver-group policy. Framework signals are typed, bounded module hints with no Entity or
application registration surface. Cache owns invalidation meaning; Communication only carries its
internal node broadcast. Shared mechanisms do not become a public generic pipeline.

## Composition and provider election

`KoanCommunicationModule` contributes construction-free descriptor availability. On the supported
composition path, the host constitution activates it only from direct or explicit bundle intent, then
one retained module instance performs registration and startup; the constitution projects the
activation fact. No parallel initializer, registrar, DI-construction, or provenance-reconstruction
path owns its lifecycle. A host without a generated constitution may use Core's explicitly degraded
fallback; that mode is not
declaration evidence. One immutable
`CommunicationHandlerCatalog` discovers closed `IHandleEntityEvent<TEntity,TEvent>` subscriptions and
`IReceiveEntity<TEntity>` receivers from the generated registry. Concrete handler classes are scoped;
each dispatch creates a fresh DI and host/context scope.

One host-owned `CommunicationRouter` builds the complete immutable route plan. It normalizes the
inferred `default` plus startup-declared business channels, elects a provider independently for each
public lane/channel and each internal route, creates channel-qualified bindings, scopes each adapter
host to only its elected bindings, and owns the shared wire/dispatch contract.
The router compiles adapters through Core's immutable provider catalog for ID/alias validation,
direct-reference matching, memoized priority, and stable ties. Communication still owns lane eligibility,
assurance ordering, layered/built-in admission, failure policy, binding construction, and startup. Each
route carries one safe selection receipt, and composition facts project that receipt rather than re-electing.
An adapter states what it is in its `CommunicationProfile`: its id, election kind (`Referenced`, `Layered`,
`BuiltIn`), reference identities, lanes, assurance, ingress trust, settlement observability and payload limit.
Listing a lane is the whole promise: there are no capability flags, and the lane's conformance specs hold the
adapter to it. The profile also declares immutable context-ingress provenance. Public Transport and Events
routes are eligible only when that provenance meets every composed carrier requirement; unknown trust
values and explicitly selected under-trusted providers fail before adapter startup. Framework signals
and broadcasts are context-free and therefore retain the unverified floor.

Communication earns `Authenticated` itself; an adapter never declares it. With a mesh key
(`Koan:Communication:MeshKey`, a `Secret` resolved by Core's `CredentialResolver`), every route whose
adapter declares `Unverified` carries each encoded envelope inside a frame: a version byte (2), the
HMAC-SHA256, an 8-byte send time, a 16-byte random nonce, then the envelope; the MAC covers the send time and
nonce as well as the envelope. Ingress verifies the frame in fixed time before decoding: a valid frame restores
context as `Authenticated`, and a missing or invalid one is `IngressRejected`, which the adapter settles as
a dead letter at once. Ingress also refuses a frame whose send time is further than
`Koan:Communication:MeshTolerance` (default 5 minutes) from the host's `TimeProvider` clock, in either direction, and a
nonce it has already seen for the same binding inside that window; the seen-set lives twice the tolerance and holds at
most 100,000 nonces, the oldest forgotten first. Fan-out of one publication to several bindings is not a replay, and a
delivery that failed forgets its nonce so the broker's redelivery is accepted. Hosts of one mesh need clocks within the
tolerance. A signed frame of the earlier layout (version 1, no send time or nonce) is refused in Production and
accepted, with one warning, below it, so a mesh upgrades host by host
(`communication.unstamped-frames` `KoanMagic`). A signed publication counts its frame against the adapter's declared
payload limit. Outside
Production, with no key configured, the layer uses one published development key, declared as the
`communication.mesh-dev-key` `KoanMagic` and warned once at boot; every host of a mesh must hold the same
key, so it cannot be generated per process. In Production with no key nothing is signed, those adapters
stay `Unverified`, and a lane whose composed context requires `Authenticated` cannot elect them; the boot
log says so once. A Production host with no key that would still carry a lane (the context-free framework signals and
broadcasts) on an `Unverified` cross-process adapter refuses to start, because that lane would travel unsigned
(`communication.unsigned-mesh` `KoanMagic`); `Koan:Communication:AllowUnsignedMesh=true` (or
`Koan:AllowMagicInProduction`) consents, and the host then warns once. A host whose lanes are all in-process is
unaffected. Broker connectors that connect without TLS in Production warn once naming the endpoint host
(`BrokerTransportSecurity`); they do not refuse. The key's value appears in no log or fact. The wire envelope is schema 3.
`InProcessCommunicationRuntime` implements the same
`ICommunicationAdapter` seam as external connectors and remains the minimum-priority built-in floor.
Direct application reference provenance admits external candidates. A layered candidate may also participate when
its owning engine activates it; declaring zero lanes keeps it dormant. Explicit provider options override direct intent; lanes, ingress trust, assurance,
Core-owned provider priority, and stable ID resolve eligible candidates.
The profile is also the startup source for settlement observability; each publication
acceptance must match it, so receipts and composition facts cannot tell different stories.

The local adapter is a route table of the layer's `BoundedInbox` (T4), one per binding: every receiver,
subscription, and framework group on every channel it carries. An inbox is a byte-bounded backlog with one sequential
reader; a requeued delivery goes back into it. No binding can head-of-line block
another, and none can block a publisher. Bindings share lifecycle and aggregate operation accounting.
Generic dispatch is closed during catalog construction rather than reflected per item.

Each elected adapter is a required node in the host's graph, `communication:{provider}`. Its provision step opens the
adapter and binds each of its queues to the layer's delivery sink, up to eight at once (`Bind` may run concurrently
for one node's groups, so a host with many receiver groups opens in N / 8 round trips); boot does not wait for it, and a publication waits
until the node is ready. A provider that cannot open leaves its node unavailable with the reason and the host
running; its routes carry nothing, a publication on them fails, and there is no local reach fallback. A route that
needs the mesh key and has none degrades its adapter's node instead. The layer decides every settlement (handled or
filtered: acknowledge; mesh signature fails: dead-letter; failed while stopping: return; a failed framework signal or
broadcast: drop; a failed Transport or Events delivery: return until its message has failed more than five times,
then dead-letter) and the adapter applies it. The count is the adapter's when it is an `IBrokerRedelivery`; otherwise
the binding host keeps it by message identity (operation and ordinal, carried in the envelope) in a bounded memo, and
a restart loses it. An adapter that is not an `IBrokerDeadLetter` has nowhere to keep a dead letter: the host logs
and counts it. The publication's operation settles only when its delivery settles for good. Facts state both. A publication failure is classified through the adapter profile's failure map
over core's kinds; messaging adds `NoRoute` and `IngressRejected`. The profile also carries the node's route (or
`auto` with its discovery service), its credential source and its name grammar; the node probes the route when the
adapter is an `IAdapterProbe`, and `Open` receives the node (resolved route and credential) and the layer's
`CommunicationNames` for the mesh: root, dead-letter root, each queue and its dead-letter queue, and each route,
composed over core's `IdentifierComposer` in the adapter's grammar. An adapter composes no name of its own.

Named channels are declared at `Koan:Communication:Channels:{name}` and may pin Transport and Events
independently. A missing pin follows normal direct-reference/built-in election. Every public typed
handler group binds once to every declared public channel; internal Jobs/Cache routes remain on their
framework-owned default channels. Channel identity is part of binding and wire validation. Unknown,
malformed, duplicate-normalized, and reserved-`default` declarations fail before publication; an
unknown terminal channel fails before source enumeration.

## Publication boundary

The Entity facets normalize scalar, `IEnumerable<TEntity>`, and `IAsyncEnumerable<TEntity>` sources
to one lazy async source. Each coordinator then:

1. resolves the lane route, binds every hard segmentation obligation, and captures the composed context once;
2. validates policy knowable at the selected boundary before enumeration;
3. serializes each yielded Entity, plus Event details when present, with shared JSON settings;
4. encodes the immutable host wire envelope and, when the elected adapter declares a transport limit
   (`CommunicationProfile.MaxPayloadBytes`), rejects a larger encoded publication with
   `PayloadTooLarge`; the process-local adapter declares none;
5. publishes the envelope through the elected adapter; and
6. seals a fixed-size acceptance when enumeration completes or fails.

Every accepted envelope contains JSON rather than an object reference. Correlation includes the
operation and source ordinal; Events additionally assign one occurrence id and timestamp per Entity.
Every Event subscription for that Entity sees the same occurrence identity.

## Ingress and dispatch

Local publication never waits. For each target binding the adapter offers the delivery to that
binding's backlog, which is bounded by memory, never by a count. The backlog counts the encoded bytes
of every publication waiting in it; one encoded publication is shared by every binding it targets and
counts once in each. A delivery is admitted while the waiting bytes are below the budget, so a binding
with nothing waiting always admits, and a binding's memory exceeds `InProcessBacklogBytes` by at most
one publication, plus per-delivery bookkeeping and the one delivery in flight, which are not counted;
shared publications make the process total usually less than the sum. A handler whose backlog stays
within the budget never loses a delivery. A binding whose waiting publications reach it fails further
deliveries immediately and visibly, settling each as failed and overflowed.
Admission and the overflow episode are decided under one lock, so each episode logs one warning when
it begins and one note, with its true count, when the binding admits again. The budget reaches only
the binding that is over it. Each binding's consumer takes one delivery at a time, in the order it was
offered, so per-binding order is publication order; there is no order across bindings. It runs each
handler on the thread pool rather than its own thread and waits for it there, so a forced stop always
reaches that wait. Framework-signal callers use a separate bounded, non-blocking egress
because loss only delays the owning subsystem's fallback; that egress holds a fixed number of small
fixed-shape hints and drops the newest when full.

External adapters bind the same stable target declarations and return host-owned wire bytes to the
same ingress. For every target group, ingress creates a scope, pushes it as the current `AppHost`,
admits the carried bag through `KoanContextCarrierRegistry.Admit` when the route's trust is below host-trusted
(a carried tenant must exist on this host; ARCH-0156), restores carriers at the route's trust (the adapter's declared provenance, lifted by a verified signature), deserializes fresh Entity state and
Event details, evaluates `Where`, and invokes the typed handler under `HandlerTimeout`: the handler's
token is cancelled when the timeout passes, and a handler that ends because of it is a failed delivery.
Dispatch returns when the handler returns, so an adapter that awaits it before taking a binding's next
delivery keeps a handler that ignores cancellation from holding anything but its own binding.

`CommunicationContextPlan` is the pillar-owned wrapper over Core's memoized
`SegmentationContextPlan`. It requires every applicable hard axis before restore and re-binds the
segmentation scope under the restored carrier before filters or handlers. A deterministic Development
fallback is materialized into the outgoing opaque bag only for a hard typed operation; it is not ambient
global state and cannot be re-resolved differently by a peer.

Filtering, successful handling, failure, and overflow each settle one target counter; overflow also
counts as failure. Handler exceptions are logged without payload contents and never reach another
group. Host stop turns each adapter's node inactive for reason `stopping`: a delivery that arrives from then on
is returned unhandled (failed in process), the deliveries already in a handler finish within the handler timeout,
and the adapter is closed. Forced shutdown cancels running handlers; a handler that ignores cancellation, or blocks
its thread, is abandoned with its delivery failed, so stop is not held by it.

## Lane policy

An Event kind may be raised without details unless decorated with `[EventDetailsRequired]`; that
misuse is rejected before source enumeration. Zero Event subscriptions is a valid zero-target
occurrence. Every deliberate Raise is a new operation, and every accepted Entity is a new occurrence.

Transport rejects a known zero receiver-group set before source enumeration. An external mandatory
route can learn that no group exists only when publication is returned; the typed failure then carries
the accepted/rejected prefix. Every deliberate Send is a new operation and distributes the accepted
Entity snapshot to each receiver group.

The public acceptance and settlement types contain aggregate counters, not per-item collections.
Operation state lives only while queued/processing envelopes and caller-held receipts require it.

Framework routes have no public receipt. `TryPublish`/`TryBroadcast` report only admission to the bounded host
egress; provider failures are observable on the provider's node and in facts. Jobs wake is the first
consumer: its signal carries no work or business context, replicas compete in one stable worker group,
and the ledger poll remains the correctness fallback. Cache broadcasts use a unique node-scoped binding;
receivers filter their own origin, evict only L1, and rely on L1 TTL as the loss bound.

## Inspection

The retained boot module and its `CommunicationCompositionFacts` projector report each lane/channel's elected provider,
reason, priority, assurance, settlement observability, handler-group bindings, applicable local
bounds, payload limits, and composed context-carrier count. Stable constants feed the same startup,
operator, and authorized-agent fact projections.

When hard segmentation is active, the same fact envelope reports the Communication realization and a
per-route guarantee statement. Logical context is `enforced-or-rejected`; typed contract/group routing
is named separately; local/RabbitMQ physical topology remains shared; RabbitMQ does not imply payload
confidentiality; and remote settlement remains unavailable unless an adapter explicitly proves it.

## In a scope

A `Raise` or `Send` inside `EntityContext.Transaction` or `EntityContext.Hold`, or from a lifecycle hook while an atomic commit dispatches, publishes nothing. It reads its source and copies it, inside the scope, and
`ITransactionCoordinator.AfterCommit` publishes the copies once the scope has committed, under the context of the raise (ARCH-0142). A rollback publishes nothing, the acceptance says `AwaitsCommit`, and a failure of
the publication is logged, because the commit stands. A process that ends between the commit and the publication loses it.

## Unsupported scenarios

- provider-specific features outside an adapter's declared lane and assurance;
- dynamic channel creation, automatic branching, mirroring, or failover;
- channel-based authorization, confidentiality, or receiver selection;
- process-local dedupe, a process-local dead-letter place, replay, or outbox behavior;
- batch atomicity, or an outbox that survives the process between a commit and its publication;
- application-authored non-Entity payloads (typed framework signals remain internal);
- shared-reference semantics; or
- non-cooperative handler shutdown.

No arbitrary-object message bus is adapted underneath Entity Communication.
