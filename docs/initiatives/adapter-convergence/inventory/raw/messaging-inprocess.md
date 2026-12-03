InProcessCommunicationRuntime | src/Koan.Communication/Runtime (single file InProcessCommunicationRuntime.cs) | 363 .cs lines

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(343) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:21 | InProcessCommunicationRuntime: sealed internal class, no base class, implements ICommunicationAdapter. |
| A1 | OWN(106) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:257 | LocalBinding: nested sealed class with primary constructor, no base, no interfaces. |
| A2 | OWN(~80) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:62 | No base class, no overrides. Implements Descriptor, IsReady, Start, Publish, Stop, DisposeAsync. |
| A3 | SHARED(ICommunicationAdapter) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:21 | Only capability interface, implemented by this class. Interface defined in src/Koan.Communication/Adapters/CommunicationAdapterContracts.cs:158. |
| A4 | OWN(22) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:23 | Lanes Events, Transport, FrameworkSignals, FrameworkBroadcasts. Assurance ProcessMemory. Nine capability flags. IngressTrust HostTrusted. IsBuiltIn and SettlementObservable true. MaxPayloadBytes unset. |
| D1 | SHARED(CommunicationAdapterBinding.Channel) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:94 | Host-supplied channel and contract id used verbatim as route key. No name computed here. |
| D2 | N/A | - | No index, sequence or constraint names. |
| D3 | N/A | - | No identifier quoting; no query text. |
| D4 | N/A | - | No query text. Payload is opaque bytes. |
| D5 | N/A | - | No field or JSON paths. |
| D6 | N/A | - | No string surgery on query text. |
| E1 | OWN(16) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:65 | Start: one-shot state guard (68-69), bindings from host (72-74), route table (75-80), one consumer per binding (81-82). In-memory only. |
| E2 | N/A | - | No indexes; no store objects created. |
| E3 | N/A | - | No existing container to validate. A second Start throws (68-69). |
| E4 | OWN(2) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:63 | IsReady is state equal to 1. No health probe or base class in this file. |
| E5 | OWN(~20) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:49 | _routes and _bindings built at Start, never evicted. Per-binding channel unbounded by count, bounded by byte budget (259, 276-304). |
| E6 | N/A | - | No connection, client or pool. |
| F1 | ABSENT | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:88 | Routes on lane, channel and contract id only. Payload is opaque. Reads no context, tenant or source. |
| F2 | ABSENT | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:276 | Only payload length is read, for budget accounting (278). |
| F3 | UNSURE | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:293 | No serializer in this file; payload forwarded by reference. Searched this file for copy and serialize. Descriptor declares SnapshotCopy (contracts:33); copy site not in scope. |
| F4 | OWN(~20) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:100 | NoRoute and Unavailable thrown as CommunicationAdapterException (100-102, 232-234). Dispatch exceptions caught and mapped to Failed (203-209). No message matching. |
| F5 | SHARED(CommunicationOptions.InProcessBacklogBytes) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:58 | Read once from IOptions value at construction. Validated in src/Koan.Communication/CommunicationServiceCollectionExtensions.cs:35. Priority int.MinValue via shared ProviderPriority attribute (line 20). |
| F6 | OWN(~12) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:161 | Logs at Critical (161), Warning (195, 321), Error (205), Information (311). Binding ids and counts only. No facts emitted here. |
| F7 | ABSENT | - | No environment reads. |
| M1 | OWN(~20) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:88 | Acceptance returns target count with SettlementObservable true (106). Zero-target Events accepted; other lanes with no receiver throw NoRoute (99-102). No batching: one Offer per target (104-105). |
| M2 | OWN(~50) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:142 | One sequential consumer per binding (146-152). Each delivery settled Delivered, Filtered or Failed (213-227). No requeue or redelivery. Next delivery taken only after handler returns. |
| M3 | MIX | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:72 | Receivers SHARED(CommunicationAdapterHost.Bindings) (72-74). OWN route table keyed by lane, channel, contract id (75-80). No external exchanges or queues; each binding's queue is an in-memory Channel (259). |
| M4 | ABSENT | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:293 | No envelope, headers or serializer. MessageId (contracts:106) not read. No adapter payload limit (MaxPayloadBytes unset, line 23-44). |
| M5 | ABSENT | src/Koan.Communication/Runtime/CommunicationOperation.cs:116 | No retry or dead letter. Failed deliveries settle as failed (MarkFailed). Overflow also settles as failed (CommunicationOperation.cs:123-126). |
| M6 | OWN(~30) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:259 | Per-binding FIFO: one channel, single reader, enqueue under lock (282). No de-duplication; MessageId not read. Publication order per group per class doc (12-18). |
| M7 | N/A | - | No connection to recover. Restart refused (68-69). Stop and dispose close bindings (109-140). |
| M8 | OWN(1) | src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:44 | Declares IngressTrust HostTrusted. No signing, verification or ingress check in this file. |

G1 (store-specific spelling, in-process mechanics):
- Unbounded System.Threading.Channels queue, SingleReader, AllowSynchronousContinuations false: src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs:259-265.
- Lock object and Interlocked counters for the byte budget: InProcessCommunicationRuntime.cs:267, 295, 342.
- Task.Run per delivery to isolate the handler: InProcessCommunicationRuntime.cs:186.
- Volatile int state with CompareExchange: InProcessCommunicationRuntime.cs:63, 68, 84, 111.
- Dictionary keyed by record struct RouteKey: InProcessCommunicationRuntime.cs:49, 75-80, 244.
- Abandoned deliveries failed in finally: InProcessCommunicationRuntime.cs:170.

G2 (generic logic, approximate lines):
- Lifecycle state machine across Start, Stop and DisposeAsync: InProcessCommunicationRuntime.cs:65-140 (~76).
- Byte-budget admission and overflow episode logging: InProcessCommunicationRuntime.cs:276-337 (~62).
- Consume loop with abort and settlement of waiting items: InProcessCommunicationRuntime.cs:142-172 (~30).
- Deliver: wait for host dispatch, abandon on forced stop: InProcessCommunicationRuntime.cs:180-211 (~32).
- Outcome-to-settlement mapping: InProcessCommunicationRuntime.cs:213-227 (~15).
- Stop with bounded wait and forced abort: InProcessCommunicationRuntime.cs:109-128 (~20).
- Route grouping and NoRoute check: InProcessCommunicationRuntime.cs:75-80, 94-102 (~12).
- Availability check: InProcessCommunicationRuntime.cs:229-235 (~7).

G3 (surprises, facts only):
- InProcessCommunicationRuntime.cs:68 writes state 3 (starting); IsReady (line 63) tests only state 1, so 3 is never distinguished.
- InProcessCommunicationRuntime.cs:341-342 decrements _waitingBytes outside the _admission lock; Offer reads it under the lock (284).
- Descriptor declares SnapshotCopy (contracts:33) and MessageIdentity (contracts:37); neither is referenced in this file.
- No TODO, HACK, dead code or environment reads found in the file.

UNSURE rows: 1 (F3).
