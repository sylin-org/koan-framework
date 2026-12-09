RabbitMq — src/Connectors/Communication/RabbitMq — 905 .cs lines (excluding obj/ and bin/)

Sections A, D, E, F, G, M. Adapter type: RabbitMqCommunicationAdapter (ICommunicationAdapter). Discovery, health, options, module and descriptor types are in the same directory.

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(585) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:27 | Only type over 100 lines. Primary-constructor class, base none, implements ICommunicationAdapter. Nested Topology (53 lines) is under 100. |
| A2 | SHARED(ICommunicationAdapter.*) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:31 | No base class. Overridden interface members: Descriptor:54, IsReady:70, Start:78, Publish:153, Stop:222, DisposeAsync:287. |
| A3 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:31 | ICommunicationAdapter on the adapter. IServiceDiscoveryAdapter via RabbitMqDiscoveryAdapter (Discovery:14). IHealthContributor via RabbitMqHealthContributor:219. No I*Repository. |
| A4 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:54 | Shared CommunicationAdapterDescriptor. Own values: lanes Transport, FrameworkSignals, FrameworkBroadcasts (33-38); DurablyAcknowledged (57); capabilities ContractIdentity, SnapshotCopy, ContextCarriage, TypedGroups, GroupFanOut, NodeFanOut, MessageIdentity, BoundedAcceptance (58-65); IngressTrust Authenticated (67); MaxPayloadBytes from options (68). |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | OWN(~20) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:534 | Exchange `koan.communication.<slug>.v4`; slug from mesh id. Queue = exchange + lane + channel hash + group hash + contract hash (540-542). |
| D2 | OWN(~15) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:537 | Dead-letter exchange and queue add suffix `dead-letter` (546). Route key `<lane>.channel.<hash>.contract.<hash>` (565-566). MessageType `koan.communication.<lane>.v2` (568-569). Group DLQ routing key = queue name (554). |
| D3 | N/A | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:573 | AMQP names are not quoted. Mesh ids are slugged, and channel, group and contract are hashed, so no escaping is needed. |
| D4 | N/A | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:153 | No query text. Payload is opaque bytes passed to BasicPublishAsync. |
| D5 | N/A | src/Connectors/Communication/RabbitMq/Infrastructure/Constants.cs:55 | No field or JSON paths. Only header key constant `x-koan-signature-v1` (Constants:45). |
| D6 | N/A | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:576 | No string surgery on query text. Slug() maps non-alphanumeric to '-' on the mesh id only (573-580). |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | OWN(~70) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:114 | Triggered by Start(). Declares durable direct exchanges (114-127), then per claimed binding declares queues and binds them (129-134, 301-364). Declare-only, no alter. |
| E2 | N/A | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:548 | RabbitMQ has no indexes. Queue arguments at 548-557 are quorum-queue settings. |
| E3 | ABSENT | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:114 | No validation of existing exchanges or queues. A declare mismatch surfaces only as a broker error inside the Start catch (138-150). |
| E4 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqHealthContributor.cs:18 | Own report from IsReady flags (adapter:70-73); no broker ping. Shared IHealthContributor (RabbitMqHealthContributor:16). Discovery probe opens a connection (Discovery:25-27). |
| E5 | OWN(~10) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:41 | `_inFlight` set bounded by in-flight receives. `_trustKey` memo set once in Start (97). `_descriptor` lazy (54). `_consumers` copy-on-write array (315). PublisherConfirmWindow queue is unbounded: QueueLimit int.MaxValue (Publishing/PublisherConfirmWindow.cs:19). |
| E6 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:101 | One connection per adapter, client auto-recovery (91-93), one publisher channel (105), one channel per group (306). No retry beyond client recovery. Endpoint via SHARED(IServiceDiscoveryCoordinator.DiscoverService) (449). PublishTimeout 15 s (Options:21). |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:98 | Mesh scoping by SHARED(CommunicationAdapterHost.MeshId) into exchange, queue and client name (90, 98-99). Channel and ContractId hashed into route keys (187). No EntityContext or tenant reads. |
| F2 | ABSENT | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:167 | Payload treated as opaque bytes. Adapter does not handle managed fields, soft delete or classification. |
| F3 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:171 | Payload bytes arrive pre-serialised. Adapter owns only ContentType `application/vnd.koan.communication+json;v=2` (Constants:46). No serializer or converters here. |
| F4 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:195 | Maps PublishException.IsReturn to SHARED(CommunicationAdapterException.FailureKind.NoRoute) (195-200). Timeout to Unavailable (201-206). Others to Unavailable (211-217). Start wraps in InvalidOperationException (146-149). Matches on type and flag, not text. Messages pass SHARED(Koan.Core.Redaction.DeIdentify). |
| F5 | MIX | src/Connectors/Communication/RabbitMq/Discovery/RabbitMqDiscoveryAdapter.cs:30 | Options bound via BindConfiguration with three Validate calls (RabbitMqModule:23-28). Endpoint from SHARED(ServiceDiscoveryAdapterBase). Own `auto` handling: Concrete() maps "auto" to null (Discovery:59-60). Credential defaults koan/koan (Discovery:49-50). |
| F6 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:143 | Logs via SHARED(ILogger) with BindingId and de-identified error (143-145, 415-417, 432-435). Connection string and credentials not logged. Provenance settings in RabbitMqModule:37-48 contain no secrets. |
| F7 | MIX | src/Connectors/Communication/RabbitMq/Discovery/RabbitMqDiscoveryAdapter.cs:36 | Direct env read of `RABBITMQ_URL` (Discovery:36). SHARED(KoanEnv.OrchestrationMode) read at adapter:453. No IsDevelopment or IsProduction reads found. |

## M. Messaging

| Q | Code | Where | Note |
|---|---|---|---|
| M1 | OWN(~70) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:153 | Publisher confirms on (105-112). mandatory:true (188). No batching. Confirm window limit 128 (Constants:41). Acceptance SettlementObservable false (219). |
| M2 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:362 | Own: manual ack (autoAck false, 362), Ack on Delivered or Filtered (424), requeue on abort (426), reject otherwise (428). Shared SHARED(CommunicationAdapterHost.Dispatch) at 422. Prefetch default 32 (Options:18). Dispatch concurrency 1 per channel (311). |
| M3 | OWN(~90) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:114 | Adapter provisions at Start and Bind. Exchanges direct and durable (114-127). Group queues quorum with DLX (343-350). Node-scoped queues exclusive, autoDelete (322-327). DLQ bound to DLX (341). Bindings filtered by claimed lanes (129-134). |
| M4 | OWN(~25) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:168 | BasicProperties: AppId, ContentType, Persistent, MessageId, Type, UserId, signature header (168-179). Body is raw payload. Payload limit: UNSURE. Adapter only forwards MaxMessageBytes as MaxPayloadBytes (68); I searched this directory and found no size check. |
| M5 | OWN(~20) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:428 | Durable group: quorum delivery limit 5 (Constants:35, Topology:552), then DLX with routing key = queue (553-554). Node broadcast: requeue false, so failures drop (428). Auth failure rejected without requeue (418). |
| M6 | ABSENT | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:361 | No de-duplication or idempotency; MessageId is set (173) but never read on receive. Per-channel delivery awaits each gate (366-377), so one delivery at a time per group. |
| M7 | MIX | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:91 | Own: AutomaticRecoveryEnabled and TopologyRecoveryEnabled (91-92), NetworkRecoveryInterval 5 s (93). Client library performs recovery. IsReady checks channel state (70-73). |
| M8 | OWN(~30) | src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:474 | HMAC-SHA256 over body (474-478). Key derived from MeshTrustKey or broker password (464-472). Verify with fixed-time compare (480-489). Missing key throws (468-469). Descriptor IngressTrust Authenticated (67). |

## G. What is left

G1 (store-specific spelling):
- Direct durable exchanges, ExchangeDeclareAsync: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:114-127
- Quorum queue arguments x-queue-type, x-delivery-limit, x-dead-letter-strategy, x-overflow: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:548-557; Constants:64-75
- CreateChannelOptions with publisher confirms and null rate limiter: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:105-112
- BasicPublishAsync with mandatory true, DeliveryModes.Persistent: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:172, 185-190
- PublishException.IsReturn for no-route: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:195
- BasicRejectAsync requeue versus BasicNackAsync: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:418, 426, 428
- BasicQosAsync prefetch: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:316
- AsyncEventingBasicConsumer and BasicConsumeAsync: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:360-362
- ConnectionFactory with ClientProvidedName and recovery settings: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:87-95
- Exclusive autoDelete node queues: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:322-327
- AMQP userinfo injection with UriBuilder: src/Connectors/Communication/RabbitMq/Discovery/RabbitMqDiscoveryAdapter.cs:51-56
- Discovery connection probe with ConnectionFactory: src/Connectors/Communication/RabbitMq/Discovery/RabbitMqDiscoveryAdapter.cs:25-27
- Aspire key `services:rabbitmq:default:0`: src/Connectors/Communication/RabbitMq/Discovery/RabbitMqDiscoveryAdapter.cs:41
- Container image, tag and ports in service descriptor: src/Connectors/Communication/RabbitMq/RabbitMqServiceDescriptor.cs:6-11

G2 (generic logic):
- Start state gate via CompareExchange, then failure path: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:81-82, 138-150 (~25 lines)
- Bounded publish confirm window (permit held until confirm): src/Connectors/Communication/RabbitMq/Publishing/PublisherConfirmWindow.cs:21-27 (~7 lines)
- Stop: cancel consumers, await in-flight, 2 s grace, then dispose: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:222-285 (~64 lines)
- Dispose ordering over consumers, publisher, connection, confirms: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:501-524 (~24 lines)
- Bind loop over bindings sorted by id: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:129-134 (~6 lines)
- Receive settle decision tree: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:413-428 (~16 lines)
- Receive error catch with secondary reject: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:430-444 (~15 lines)
- Endpoint discovery with health validation and throw: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:447-462 (~16 lines)
- HMAC sign and fixed-time verify: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:474-489 (~16 lines)
- Publish exception translation: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:182-217 (~36 lines)
- Topology naming, slug and hash: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:532-584 (~53 lines)
- Health report assembly: src/Connectors/Communication/RabbitMq/RabbitMqHealthContributor.cs:18-47 (~30 lines)
- Discovery candidates and credential injection: src/Connectors/Communication/RabbitMq/Discovery/RabbitMqDiscoveryAdapter.cs:30-57 (~28 lines)
- Options validation: src/Connectors/Communication/RabbitMq/RabbitMqModule.cs:23-28 (~6 lines)
- Consumer registration copy-on-write: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:314-315 (~2 lines)

G3 (surprises):
- Unreferenced constants in this directory: DataPath, HealthCheckCommand, DependencyTypeEnvironment, DefaultUserEnvironment, DefaultPasswordEnvironment, OrchestrationHealthTimeout: src/Connectors/Communication/RabbitMq/Infrastructure/Constants.cs:55-62
- MaxMessageBytes doc says Koan rejects oversize publications before the broker, but no check exists in these files: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationOptions.cs:205-210
- Options Username and Password are not read by any code here; discovery reads raw IConfiguration keys instead: src/Connectors/Communication/RabbitMq/Discovery/RabbitMqDiscoveryAdapter.cs:49-50
- ApplyConnectionParameters ignores its parameters argument: src/Connectors/Communication/RabbitMq/Discovery/RabbitMqDiscoveryAdapter.cs:43
- Stop returns early unless state was exactly 1, so a failed Start leaves Stop as a no-op: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:224
- Fire-and-forget `_ = RunReceive(...)` with the gate returned to the consumer: src/Connectors/Communication/RabbitMq/RabbitMqCommunicationAdapter.cs:375
- Discovery health probe opens and disposes a full connection on every validation: src/Connectors/Communication/RabbitMq/Discovery/RabbitMqDiscoveryAdapter.cs:25-27
- No TODO, HACK or FIXME markers in these files.
