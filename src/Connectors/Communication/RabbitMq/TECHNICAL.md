# Koan Communication RabbitMQ technical notes

## Provider boundary

The connector implements `ICommunicationAdapter` and declares `CommunicationLane.Transport`,
`CommunicationLane.FrameworkSignals`, and `CommunicationLane.FrameworkBroadcasts`. Its descriptor advertises the invariants required by these routes: stable
contract identity, serialized snapshot copies, opaque context carriage, typed receiver groups,
group fan-out, node fan-out, message identity, and bounded acceptance. It reports
`CommunicationDeliveryAssurance.DurablyAcknowledged`.

`Koan.Communication` owns the wire envelope, typed handler catalog, context encoding, validation, and
dispatch. RabbitMQ sees host-produced bytes and routing identities; it does not know Entity types,
tenant semantics, or business handlers. The same host-owned wire is exercised by the built-in local
provider.

Provider election is route-specific. An explicit default `CommunicationOptions.TransportProvider`,
named-channel `TransportProvider`, `FrameworkSignalsProvider`, or `FrameworkBroadcastsProvider` binding
wins first. Otherwise a direct package/project reference makes this connector eligible. Without
direct intent, only the minimum-priority built-in provider participates. Capability requirements,
assurance, Core-owned `[ProviderPriority]`, and stable provider ID resolve eligible candidates.
Direct or explicit external intent never falls back locally when unavailable.

## Topology

The application identity code is the mesh identity. Every name is the messaging layer's
(`CommunicationNames`, T2), issued in the adapter's grammar (AMQP names are at most 255 bytes; a longer one is
clamped with a hash). The connector declares one durable direct exchange per mesh for the channel-aware
topology generation:

```text
koan.communication.{mesh}.v4
koan.communication.{mesh}.v4.dead-letter
```

Every discovered Entity receiver or competing internal signal group gets one durable quorum queue.
Queue and routing-key suffixes are deterministic SHA-256-derived identifiers over the logical channel,
stable group, and contract identities. All replicas with the same mesh, channel, contract, and group
consume from the same queue; distinct groups bind separate queues to the same contract route and
therefore fan out. Every-node bindings use unique non-durable, exclusive, auto-delete classic queues, so
each active host gets a copy and departed nodes leave no durable subscription behind.

Each group queue declares `x-delivery-limit` 5 (a backstop: Koan decides first), the mesh's dead-letter exchange, its own name as the
dead-letter routing key, `at-least-once` dead-lettering, and `reject-publish` overflow (which
at-least-once dead-lettering requires). Its dead-letter queue, `{group queue}.dead-letter`, is a durable
quorum queue bound to the dead-letter exchange by that routing key, so each group's dead letters stay
apart. Koan never consumes or expires them; operators inspect, replay, or purge them.

The publisher uses one long-lived channel with publisher confirmation tracking, persistent messages,
and mandatory publication. Publications run concurrently on it: the client serializes only frame
writes and each publication awaits its own confirm. The adapter's confirm window holds a permit around
the whole awaited publish and releases it on every outcome, so up to 128 publications await their
confirms at once with no delay, up to 128 more wait, oldest first, until a confirm settles, and one
beyond those is refused at once as core `Overloaded`, nothing published, so a slow broker cannot make the
publisher hold more. The wait for a permit counts against `PublishTimeout`. The
client's own outstanding-confirmation limiter is off: it releases its lease once the frame is written,
before the confirm is awaited, so it bounds only the write. A returned message becomes `TransportException.NoReceivers`; a
negative/late confirm or closed provider becomes `TransportException.Unavailable`; each publication is
limited by `PublishTimeout`. The adapter declares `MaxMessageBytes` as its transport limit, so a larger
encoded publication fails with `PayloadTooLarge` before it reaches the broker, which would otherwise
close the publishing channel.

Every receiver group consumes on its own channel, with that group's prefetch and a dispatch concurrency
of one, so a slow or hung group never delays another group's deliveries. Ingress runs the handler under
Koan's `HandlerTimeout`. Delivered and filtered outcomes are acknowledged. A failed delivery is rejected
with requeue until Koan has counted five redeliveries of its message, then rejected without requeue, which
dead-letters it (the adapter is an `IBrokerDeadLetter`); the queue's own delivery limit stays as a backstop. A
delivery interrupted by host stop is negatively acknowledged with requeue, which the quorum queue does
not count. An envelope that fails authentication is rejected without requeue and dead-lettered at
once. A failed node broadcast is rejected without requeue and dropped.

Publisher confirmation is the only remote acceptance observable by the sender. Consumer settlement
is intentionally absent from the receipt rather than guessed from local topology.

The v4 exchange does not consume earlier generations' topology. RabbitMQ does not delete old durable
exchanges or queues for Koan; an operator retires them after a coordinated upgrade if the broker is
retained.

## Context trust

Core context carriers produce an opaque context object inside the Communication wire envelope. The
connector declares `ContextIngressTrust.Unverified` and carries the bytes it is given: Communication
signs each envelope with the mesh key (`Koan:Communication:MeshKey`) and verifies it at ingress, so a
delivery reaches handlers as `Authenticated` only when its signature verifies. A delivery whose
signature is missing or invalid comes back `IngressRejected`, and the connector rejects it without
requeue, onto the dead-letter queue. See Communication's TECHNICAL.md for the key's sources and the
development key.

The signature also carries a send time and nonce, so a stale or replayed delivery is refused the same way. In
Production, a route that is not `amqps://` logs one warning naming the broker host; the connector still connects.

This authenticates integrity and shared-mesh provenance; it does not encrypt the payload. Broker TLS,
network policy, credentials, and vhost isolation remain operator responsibilities. Participants in
one mesh must share both application code and the mesh key.

## Lifecycle, discovery, and health

The elected adapter is the node `communication:rabbitmq`. Its provision step opens one auto-recovering RabbitMQ
connection and one publisher channel, declares the exchanges, then gives each local receiver group a channel and
its queue; the node is ready once every group consumes. Settlement is Koan's: the adapter only applies it (ack; a
counted reject with requeue, or an uncounted nack for a delivery returned at stop; a reject without requeue for a
dead letter or a drop). Host stop drains in Koan, then cancels the consumers and closes the group channels, the
publisher, and the connection in that order.

The node's route is `ConnectionStrings:RabbitMq` without its password, or `auto`, which asks discovery
(Aspire endpoints and environment-appropriate container candidates). Its credential is the password, from the
connection string or `Koan:Communication:RabbitMq:Password`, held as a secret. Before the node opens, its probe
writes the AMQP 0-9-1 protocol header and reads the broker's first frame, without presenting the credential;
discovery admits a candidate with the same probe. The provision step creates exchanges and queues only where core's
provisioning gate allows it (everywhere but Production, unless `Koan:AllowMagicInProduction`); elsewhere it checks
them passively and names the one missing. The quorum queue's `x-delivery-count` is the redelivery count Koan reads
(`IBrokerRedelivery`), so it survives a restart. The application or its standard deployment tool owns broker
lifecycle.

An unelected connector declares no node. Publication failures are classified by the adapter's failure map: a
returned mandatory publication is `NoRoute`, an unconfirmed one `Timeout`, refused credentials
`Unauthenticated`, a broker that cannot be reached or a closed connection `Unreachable`. Diagnostic errors are de-identified and never include Entity payloads or
credentials.

## Wire compatibility and non-claims

The current wire schema is version `3`; its neutral payload field carries either an Entity snapshot or
a typed framework signal or broadcast. Entity contract identity is derived from CLR full names; there is no
alias registry or rolling schema negotiation yet. Mesh, lane, channel, contract, operation identity,
source ordinal, and Entity payload are validated at host ingress before business dispatch.

No claim is made for deduplication, inbox/outbox, replay, cross-version contracts, cross-mesh
routing, Events, transactional publication, handler settlement, exactly-once effects, or transparent
bounded-context integration. Redelivery makes handler execution at-least-once and can reorder a
redelivered snapshot behind later ones.
