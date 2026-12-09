# Messaging-adapter playbook

Authority: [adapter standards](../../../../docs/engineering/adapter-standards.md), the messaging layer spec (`docs/initiatives/adapter-convergence/specs/messaging.md`, a design record) and the code in `Koan.Communication`. Package mechanics and gates are in [data.md](data.md) and `docs/engineering/adding-a-connector.md`. Exemplars: **RabbitMQ** (`src/Connectors/Communication/RabbitMq/`, durable broker) and **Redis** (`Koan.Communication.Connector.Redis`, best-effort pub/sub); the in-process adapter is the reference semantics.

## What an adapter is

An `ICommunicationAdapter` (`src/Koan.Communication/Adapters/CommunicationAdapterContracts.cs`) carries bytes; the framework owns meaning. Application code expresses intent (`order.Events.Raise<T>()`, `order.Transport.Send()`); lanes, settlement policy, payload limits, redelivery, the inbox and envelope signing are Koan's.

| Member | Rule |
|---|---|
| `Profile` (`CommunicationProfile`) | id, `Lanes` (`CommunicationLane`: transport and events), `Assurance` (`CommunicationDeliveryAssurance`), `IngressTrust` (`ContextIngressTrust`), `Election`, `References` and `Aliases`, `SettlementObservable`, `MaxPayloadBytes`, `Failures` (`FailureMap`), `Names` (`NameGrammar`) |
| `Open(CommunicationNames names, AdapterNode node, ct)` | connect on the node's route; the names are issued, not built |
| `Bind(BoundQueue queue, DeliverySink sink, ct)` | start delivering a queue's messages into the sink |
| `Publish(CommunicationAdapterPublication, ct)` | returns a `CommunicationAdapterAcceptance`; the framework rejects a publication over `MaxPayloadBytes` before it reaches you |
| `Settle(Delivery, Settlement, ct)` | acknowledge, requeue or dead-letter as the framework's policy decides |
| `Close(ct)` | stop deliveries and release; also `IAsyncDisposable` |

Declare `Assurance` and `SettlementObservable` truthfully: a best-effort broadcast (Redis pub/sub) is not at-least-once, and the facts and the acceptance report what you declared.

## What the framework does so you do not

Envelope signing and the mesh key, the settlement policy and redelivery, `BoundedInbox` and overload handling, payload-limit enforcement in `EventCoordinator`, `TransportCoordinator` and the signal runtime, and the lane router. The adapter runs on an `AdapterWorker` for its consumer loop; it does not start threads of its own. Time is the host's `TimeProvider`.

## Node and failure

The adapter is a node `communication:{id}` with a route, a probe returning `ProbeResult`, and provisioning of queues and exchanges through `ProvisioningGate`. A server connection is shared with its backend owner where one exists (Redis reuses `Koan.Redis`). Classify native codes in the profile's `FailureMap` (AMQP reply codes, Redis errors); never match message text. A broker that is down is `Unreachable` with a correction, not an exception thrown from composition.

## Oracle

Derive `CommunicationAdapterConformance` (`tests/Suites/Communication/Koan.Communication.AdapterSurface.TestKit/`), as `RedisConformance` and `RabbitMqConformance` do: name the `AdapterId` and `AssuranceName`, implement `Prepare` (the route settings in every host the kit starts) and `Configure` (point the node at a port with a credential for core's specs), and `Compose` the adapter when it is not referenced. The kit starts a real `AddKoan()` host per fact, each its own mesh under a unique application code, and runs the transport and event semantics for the lanes the adapter carries, plus core's `ProbeContract`, `SecretRedaction` and `HostClock` on its node. A fact for a lane or assurance the adapter does not carry is declined by the kit from the profile, never skipped by hand.
