---
type: GUIDE
domain: architecture
title: "Layer spec: core adapter layer"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: proposal for the core adapter layer of ARCH-0151, written from the family inventories and the three
    core-needs briefs of 2026-12-02; nothing is implemented; statements about today's code cite those files or
    source
---

# Layer spec: core adapter layer

Method: [README](README.md). Decision:
[ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md). Evidence: the briefs
[AI](../inventory/core-needs-ai.md) (**A**), [storage, cache, messaging](../inventory/core-needs-infra.md)
(**S**), [auth](../inventory/core-needs-auth.md) (**W**), and the data spec's [section 13](data.md) (**D**).

## 1. Scope and chain

This layer sits above every adapter family: data, AI, storage, cache and messaging. It has no parent. It lives
in `Koan.Core`, which already holds parts of it under other names: `IdentifierComposer`,
`ServiceDiscoveryAdapterBase` (20 adapter users), `IKeyedLeaseGate`, `JsonDefaults`, `KoanEnv.Gate`, and a
readiness system in `Koan.Core/Adapters` (13 files, about 720 lines) that one adapter outside core uses.

A part is in this layer only when two families carry a copy of it today. A part one family needs stays in that
family's layer (section 12 lists the ones the briefs raised and where each goes).

Three decisions shape the rest:

1. **One graph of nodes for the whole host** (section 5.2). A provider source in any family is a node with the
   same five states. Health, facts and the startup report read the graph; nothing else keeps readiness.
2. **An adapter declares; it does not build.** It declares a profile (data), a probe, a failure map and the
   capability interfaces it implements. It does not build an HTTP client, a client cache, a retry loop, a
   credential lookup, a name, or serializer options.
3. **Auth connectors are not adapters in this model** (W, opening paragraph): there is no backend election and
   no capability negotiation, and three of five are data over two ASP.NET handlers. Auth consumes core parts
   (the HTTP client, credentials, the memo, a node per provider) and gets no mandate or capability spec.

## 2. What an adapter is, after

In every family, the part of an adapter that this layer sees is the same five things:

```csharp
sealed class RedisAdapter : IAdapter,            // (new) identity is the provider name it is elected by
    IAdapterProbe                                // Probe(route, ct)
{
    public AdapterProfile Profile { get; }       // (new) declared data: limits, name grammar, timeouts
    public FailureMap Failures { get; }          // (new) native code -> AdapterFailureKind
    // route inputs it accepts, and the credential it expects, are declared in the profile
}
// plus the family's contract (IDataStore, IVectorStore, a chat verb, a blob store) and capability interfaces
```

Everything else in an adapter is its family's contract and the store's own spelling.

## 3. Mandates

| Mandate | Decision | Changes | Proved by |
|---|---|---|---|
| Probe | Every adapter with something to reach implements `IAdapterProbe` (new). It returns a result and never throws. The result separates unreachable, unauthenticated, not installed and missing dependency. The same call serves discovery, the reach tier and health. | Storage and cache stores have none (S); RabbitMQ health reads flags and its discovery opens a full connection per check (S); Ollama and ComfyUI probe the same endpoint twice (A); the Redis data adapter opens a throwaway connection to probe (S) | `ProbeContract` (new), on every adapter with a route |
| Failure | Classified from a native code into `AdapterFailureKind` (new). No matching on message text, in any family. | Replicated storage matches message text (S); Sqlite and Redis cache throw raw (S); eight AI adapters classify on their own (A) | the family's `FailureClassification` spec over a core base |
| Capabilities | An interface with the member that does the work, or declared data in the profile. No flags enum, no string set, no token. | `DataCaps`, `StorageCaps` (checked together with the interface), `CacheCaps`, the communication `[Flags]` descriptors, AI string sets stated two or three times (A, S); 31 files reference `IDescribesCapabilities` | compiler: the flag types are deleted and no layer API accepts one |
| Secrets | A credential is a `Secret` (new) from the point it is resolved. It does not appear in a log, a fact, an exception or a captured response. Comparison is fixed-time. No adapter carries a default credential in its own code; a development default is a declared `KoanMagic` behind `KoanEnv.Gate` (ARCH-0128), used with a warning at boot. | RabbitMQ `koan/koan` from raw configuration (S); Test provider defaults in source and a non-constant-time compare (W) | `SecretRedaction` (new), on every adapter that takes a credential |
| Retry | Only the core HTTP client and the family's declared retry tool retry. A call is retried only when it is declared safe to repeat. | Four vector HTTP adapters retry writes (vector inventory); AI retries any replayable verb (A) | `RetryScope` (new) on the HTTP client; family specs for the rest |
| Environment | No raw environment read; `KoanEnv.Gate` (ARCH-0128). | as ARCH-0128's guard spec lists | existing guard spec |
| Owned infrastructure | An adapter constructs no `HttpClient`, no client cache, no `JsonSerializerOptions`, and reads no ambient state. | 6 unbounded AI client caches (A); S3 client and two raw `HttpClient`s (S); 9 serializer option sites in data (D) | by construction (section 9) |

## 4. Capabilities

The core layer defines no capability. It defines the rule every family follows and the binder that reads it.

- **Behaviour is an interface with a member.** It cannot be claimed without being implemented.
- **A partial limit is a member of that interface**, and may take an argument. A capability that varies per
  model (vision, tools, embedding dimension; A) is `CanSee(model)`, as data's `CanGenerate(keyType)`.
- **A property with no behaviour is profile data**: an ordered level, a list, a number (messaging lanes,
  `Assurance`, `MaxPayloadBytes`; S). Each such value is owed a spec.
- **Kind and fallback** are stated by the family for each interface. There are three kinds: a mechanism (the
  framework does the work when it is absent), a guarantee (a contributor supplies it, or the framework
  proceeds with a warning), and a **native operation** (nothing can stand in for it: a raw query, a presigned
  URL, a listing). A call to an absent native operation fails with a correction naming what has it.
- **A limit member is synchronous and does no I/O.** It answers from state an initialization step loaded (a
  model catalog, a server version). A value absent from that state causes one single-flight refresh before
  the request fails.

`CapabilityBinding` (new) inspects an adapter once at compose and stores one typed reference per interface. A
hot-path check is a null test. A layer asks the binding; it never casts an adapter.

## 5. Tools

### 5.1 Memo

`BoundedMemo<TKey,TValue>` (new; from data's internal `BoundedSingleFlightCache`, moved here and made public).

| Property | Today | After |
|---|---|---|
| Single flight | yes | yes |
| Async factory | no (D) | yes |
| At capacity | throws (D) | evicts the least recently used entry |
| Failed factory | — | not kept, or kept for a declared time (S3 "ensured" verdict, S) |
| Expiry per entry | no | optional (model catalogs, discovery documents; A, W) |
| Entries that own a resource | no | `Rent` returns a lease; an evicted entry is disposed when its last lease returns (Atproto client cache, W; a broker connection with live consumers, S) |

It replaces six unbounded AI client caches, the S3 bucket cache, the OIDC configuration cache, the Atproto
client cache, and the per-type and per-route caches data lists. `IKeyedLeaseGate` (exists) stays a separate
primitive: mutual exclusion around a caller's function, which is not a memo of values (S, cache row).

### 5.2 Node graph and states

`AdapterNode` (new): one per provider source, in every family. Data adds binding and variant nodes beneath a
source node (the entity catalog is the entity-facing view of this graph, ARCH-0151 §13).

- **States:** inactive, pending, ready, degraded, unavailable (ARCH-0151 §10). A state carries a reason kind
  (unreachable, unauthenticated, not installed, missing dependency, misconfigured, not configured, disabled,
  stopping), a message and a correction. The reason is data on the state, not a further state: a disabled
  provider and a worker draining at shutdown are both inactive.
- **Readiness** counts a node only when it is required: elected as a pillar's provider, or depended on by a
  required node. Any other node (a sign-in provider, an optional source) reports its state in facts and in
  health detail without making the host unready.
- **A route named by a request** (AI's per-request endpoint) is a child node of its source, created on first
  use, bounded and evictable, as a data variant is.
- **A source with several servers** declares `Routes` instead of `Route` (one or the other; both is the node's
  misconfigured verdict, not a throw; one entry in `Routes` is the same as `Route`). The first route is the node's
  own: its client, discovery and `AdapterNode.Route` see it. `AdapterNode.RouteChild(route)` owns the route child's
  declaration; route children are the declaration's fixed set, kept apart from the bounded children, so the child
  capacity never evicts them. Reach is the one owner of their state (5.3): it takes each route's child in declared
  order, inside the node's own run, and writes each probe's result as that child's state. The node serves while any child serves; when none does it takes the first route's reason. Its
  shown state names the first unavailable child in declared (creation) order. A recheck reaches every route again;
  a child that is down runs again on its next `Ready()`, without waiting on its parent's run.
- **A route child is how its parent reaches, not a node that stands on it:** its shown state and `Ready()` are its own,
  even during its parent's run; it answers only its own reach, so a caller goes through the parent (awaits it first),
  and a refused parent refuses there. A keyed child (`Child(key, declare)`) stands on its parent.
- **Dependencies** may cross families and may name a capability: cache coherence needs a communication node
  (S); Atproto needs a data entity with a conditional write (W); replicated storage needs two provider nodes
  (S). A node is not ready while a dependency it requires is not.
- **Typed slot:** a layer attaches its own state to a node, as families do on the entity catalog.
- **Status change** swaps an immutable snapshot. Readers never lock.
- **One stored value:** a node stores its own state only. What it shows is computed when read: its own state,
  then what it stands on (a required target that cannot serve makes it unavailable, an optional one degraded),
  then, for a node itself ready, its unavailable children. Code that needs the value now to decide or act reads
  `AdapterNode.Status`, `Ready()` or `graph.IsReady`; `Ready()` and `IsReady` read own states only, with no lock
  and no walk of children.
- **Projections:** `/health/ready`, facts, the startup report and `koan.lock.json` read the graph. Health and
  facts are views read at ask time (`IHealthSource`, `IKoanFactSource`); nothing is pushed or recorded for a node,
  so they agree with it in the same instant. The facts envelope's sequence includes one counter the graph moves
  after each write a view depends on.

It replaces `Koan.Core/Adapters` (`IAdapterReadiness`, `ReadinessStateManager`, `AdapterReadinessMonitor`,
`AdapterInitializationService` and the rest), `DataSourceReadinessCoordinator`, the four states of
`AuthProviderPlan`, and the readiness half of AI's eleven activation flows (A).

### 5.3 Initialization pipeline

Runs steps on a node, single flight, in tiers: compose, reach, validate, provision, verify (ARCH-0151 §11).
Layers contribute steps (section 7); core contributes two tiers itself:

| Tier | Core step |
|---|---|
| Compose | Resolve the route; resolve the credential's presence and source; bind capabilities; check the profile; check dependencies exist. No I/O. |
| Reach | `Probe`. Skipped for a node whose owner has nothing to reach and implements no probe. A node with several `Routes` reaches each through its child, in declared order (5.2). |

Triggers: startup, first use, recheck, background retry. First use awaits a run in flight, up to the node's
declared timeout, then fails with the node's reason and correction. A step's verdict is fine, degraded, or
could not; "could not right now" schedules a retry through the worker (5.9). A fine verdict may carry a message
(`StepVerdict.FineWith`): the node stays Ready with no reason, and shows the message, every fine step's in step
order; a degraded verdict outranks them.

### 5.4 Routes and connections

- **Resolution** stays in `ServiceDiscoveryAdapterBase` (exists): explicit configuration, service discovery,
  environment, discovery candidates. Candidate validation calls `Probe`; the separate `ValidateServiceHealth`
  goes.
- **`auto` has one meaning:** discover, and fail with a correction if nothing is found. It never falls back to an address Koan supplies or to null (RabbitMQ, S). A driver's own resolution
  chain (the AWS endpoint and credential chain) is discovery, and is reported as the source.
- **A path is a route.** `LocalRoute` (new) resolves a file or directory under a base, checks containment and
  applies the default `.koan/...` location. It replaces three copies (local storage, replicated state, Sqlite cache; S) and serves Json,
  SQLite and DuckDB in data. It has a named in-memory form whose lifetime is the holder's lease (SQLite's
  shared in-memory database and its keeper connection).
- **Each route has one holder**, in a `BoundedMemo` with leases. It holds the driver's per-route object where
  the driver has one (a data source, a multiplexer, an HTTP handler). Where the driver pools by connection
  string itself (SqlClient, MySqlConnector, Firebird, Microsoft.Data.Sqlite), it holds the normalized string
  and the driver's pool is the cache. A shared driver package owns the client
  for its driver and publishes it as a tool, as `Koan.Redis` does today for data, cache and vector (S, "Redis
  connections today"). `Shared/Aws` and the Npgsql sub-layer follow the same shape.

### 5.5 HTTP client

`AdapterHttp` (new; lifted from `AiHttpClientFactory` and `AiTransientRetryHandler`, which four AI adapters
use). An adapter asks for a client for its route, or for the handler alone when a framework
component builds its own client (ASP.NET's OIDC and OAuth handlers, W). Redaction and timeouts come from an
`HttpProfile` (new; a plain value), which is part of `AdapterProfile` and can also be passed by a consumer that
is not an adapter. Per call it states:

| Stated per call | Rule |
|---|---|
| Retry scope | `Safe` (repeating it changes nothing on the server) or `Never`. `GET` and `HEAD` default to `Safe`; everything else defaults to `Never`. A family marks its stateless calls `Safe` (AI inference; a vector search). |
| What is retried | Connection failure, 408, 429, 5xx and 529, with `Retry-After` honoured and a bounded attempt count. A streamed response is retried only before its headers arrive. |
| Timeout | Per operation, from the profile. There is no call without one (Ollama, A). |
| Capture | At most 8 KiB of a failed response, with the profile's secret headers and query keys redacted. A call may be marked never captured (signed URLs, S; provider bodies in auth, W). |
| Response bound | `HttpProfile.MaxResponseBytes` (null: unbounded) bounds a successful body: a larger declared length fails at once, an undeclared one as the read passes the bound, as `InvalidResponse`. |
| Private roots | `HttpProfile.TrustedRoots` (null: system trust alone) names a PEM file of roots. System trust is tried first; only a chain it rejects is repaired, when it builds to a root in the file, read again on each repair (an emulator's per-run CA). A name mismatch still fails; validation is never off. `RootTrust.Validation` is the same check for an SDK that builds its own socket handler. |

An SDK or framework component that builds its own `HttpClient` takes a handler. Where the node's profile declares
`AdapterProfile.Http`, it is the handler of the node's bound client (`AdapterNode.Http.Handler()`): the same retry,
timeout, response bound, guard and pool, the credential attached for the route's origin, so route and credential stay
bound by the graph; the component holds it while that client serves and takes the new client's after a rebinding.
A component outside a node takes `AdapterHttp.Handler(profile, time)`, which attaches no credential.

It replaces raw `HttpClient` use in Ollama, ComfyUI, the OpenAI-compatible sub-layer, S3's diagnostic handler
(139 lines), the vector HTTP stores, and Atproto's client.

### 5.6 Credentials

`CredentialResolver` (new) resolves, in a declared order: options, a list of environment variables, a file's
presence, an adopted emulator or discovery result. It returns a `Secret` and reports the source without the
value. A profile may declare that no secret is expected (a public client, W). Handing a secret to a child process goes through the `Secret`, never a string. `Redactor` (new) is
the one bounded capture with secrets removed: `AdapterHttp` uses it for responses, and anything else that
captures output uses it too (a child process's output in the CLI sub-layer, A).

Signing keys and JWT signing stay in `Koan.Security.Trust`; protection of persisted state stays with ASP.NET
data protection. Neither is an adapter-layer part.

### 5.7 Names

`IdentifierComposer` (exists). The profile declares the grammar: longest name in bytes, allowed characters,
case rule. The composer hashes an unbounded part to a fixed width and can add a version particle (RabbitMQ
`.v4`, S). Families issue their own name types over it (`ContainerName` in data; bucket, key prefix, queue and
channel names elsewhere). AI and auth issue no names.

### 5.8 Failure

`AdapterFailureKind` (new) holds what every family means the same way: unreachable, timeout, unauthenticated,
forbidden, rate limited (with a retry-after), overloaded, invalid request, invalid response (the store answered
as a success but the answer breaks its contract, empty where content is required or unreadable; not transient, and
nothing may be assumed about whether the call took effect), not found, conflict, transient (retry the unit). `AdapterFailureException` (new) carries the kind, the native code and whether a retry is
safe. A family adds its own kinds over it and keeps its own user-facing vocabulary: unique conflict in data, a
refused or blocked answer in AI, `NoRoute` in messaging, `SignInFailure` in auth (W). An adapter supplies a
`FailureMap` from native codes, including an error event inside a successful stream and a process exit code
(A).

### 5.9 Worker and retry schedule

`AdapterWorker` (new; a thin base over `BackgroundService`): starts once, stops with a bounded drain, disposes
in order, and reports its state on its node. `RetrySchedule` (new; a plain value): delays with backoff and an attempt limit. Together they replace three messaging start and stop state machines, the replicated storage sync loop
(every 5 s with no limit, S), RabbitMQ's fixed 5 s reconnect, and the expiry sweeps in data and auth; the
pipeline's background retry runs on them.

### 5.10 Clock and JSON

`TimeProvider` is the only clock, and layers read it: an adapter receives each instant it needs as a value
(section 9). `JsonDefaults` (exists) is the options source for a document an adapter owns, applied by the part
that sends or stores it; entity bodies use data's `EntityJsonSerialization`.

## 6. Contribution points

| Point | Receives | Answered by |
|---|---|---|
| Initialization step | node, tier | every layer and family |
| Node dependency | node | a family, when one of its nodes needs another |
| Failure kinds | — | a family, over `AdapterFailureKind` |
| Secret headers and query keys | — | a profile |

Order is explicit (an `Order`, then an id). Registration order is not an ordering rule.

## 7. Initialization steps

Section 5.3 lists the two tiers core supplies. Validate, provision and verify belong to families. Core supplies
the gate that provisioning passes through (data's `RelationalDdlGate`, generalized), so "may this host create
things" is one decision for tables, buckets, queues and indexes.

## 8. Catalog slot

The node registry is the catalog at this level: an array of nodes by dense number, each with typed slots. The
entity catalog (ARCH-0151 §13) is data's structure over it.

## 9. Specs

- **On every adapter with a route:** `ProbeContract` (an unreachable address yields "unreachable" within the
  timeout, without a throw), `SecretRedaction` (boot with a marker secret, force a failure, and find the marker
  in no log, fact, exception or capture), `NameLimits` where the family issues names.
- **On the HTTP client:** `RetryScope` (a `Never` call is sent once; a `Safe` call honours `Retry-After`; a
  stream is not retried after headers).

**A spec proves an outcome on a running adapter.** No spec reads source text, and there is no list of
exceptions to maintain. A rule that an adapter could break is closed by the shape of the layer, so that the
break has nowhere to live:

| What must not happen | The shape that removes it | What shows the outcome |
|---|---|---|
| An adapter builds its own HTTP client | It is handed an `AdapterHttp` already bound to its route, credential, timeouts and redaction. It never holds the address together with a revealed secret. | `RetryScope`, `SecretRedaction`, `ProbeContract` |
| An adapter keeps its own client cache | The route holder (5.4) owns the per-route object and its lifetime; the adapter supplies only how to open one. | the holder's specs |
| An adapter builds serializer options | The part that sends or stores a document serializes it (`AdapterHttp`; data's stored-body writer). The adapter hands over a value and, for a wire type of its own, the type information for it. | the existing AOT lint |
| A capability is claimed by a flag | The flag types are deleted and no layer API accepts one. A claim is an implemented interface. | compiler |
| A failure is classified by its message | An adapter does not catch in order to classify. The layer wraps each adapter call and classifies through the adapter's `FailureMap`, whose keys are an exception type and a native code. | the family's `FailureClassification` |
| An adapter reads the wall clock | Every instant it needs arrives as a value: the expiry on a record, the clock on the operation context, timeouts inside `AdapterHttp`, delays inside `RetrySchedule`. | conformance hosts run on a controlled `TimeProvider`, so an adapter on the wall clock fails the expiry specs |
| An adapter builds a name | The name types are constructible only by the framework, and the layer's members accept only those types. | compiler |
| An adapter reads the environment | ARCH-0128, unchanged. | its existing spec |

**Adoption is by inheritance, and is not checked separately.**

- The test kit publishes **one abstract conformance class per layer**. A layer's class derives from its
  parent's (data's from core's, relational's from data's), and the layer's specs are its test methods.
- An adapter's test project has **one class** deriving from the deepest layer in its chain, supplying one
  fixture. There is nothing else to opt into, so nothing can be left out.
- **Every spec runs on every adapter.** What a capability spec asserts comes from `CapabilityBinding`, the same
  reading the runtime uses: with the interface present, the native answer equals the oracle; with a mechanism
  absent, the framework's answer equals the same oracle; with a native operation absent, the call fails with
  its correction; with a guarantee absent, the call proceeds with its warning. No spec is skipped for a missing
  capability.

## 10. Removed

`Koan.Core/Adapters` readiness types; `IDescribesCapabilities` and every per-family capability enum or string
set; `ServiceDiscoveryAdapterBase.ValidateServiceHealth`; `AiHttpClientFactory` and `AiTransientRetryHandler`
as AI types; `BoundedSingleFlightCache` as a data type; every adapter-owned client cache; default credentials
in adapters.

## 11. Order of work

1. `BoundedMemo`; move data's users onto it.
2. `AdapterFailureKind`, `AdapterFailureException`, `FailureMap`; `Secret` and `CredentialResolver`.
3. `AdapterHttp`, lifted from AI; the four AI adapters that use the factory move first, with no behaviour
   change other than the retry scope becoming explicit.
4. `IAdapterProbe`; discovery validation calls it; `auto` gets its one meaning; `LocalRoute`.
5. `AdapterNode`, the graph and the pipeline; health and facts read the graph; the old readiness types go.
6. `CapabilityBinding`; `AdapterWorker` and `RetrySchedule`.
7. The core conformance class (section 9): the base every family's class derives from, running on a
   controlled clock.

Proved on two adapters before any family rebuild: **Redis** (one driver package under data, cache and vector)
and the **OpenAI-compatible sub-layer** (HTTP, discovery, and the only user of today's readiness types). Data
spec step 1 is this list.

## 12. Open questions

The owner accepted this spec on 2026-12-02 as the basis for the family specs, with each recommendation below as
the decision. Nothing is implemented.

| # | Question | Options | Decision |
|---|---|---|---|
| 1 | AI uses `auto` for two other things: "register cloud and CLI transports and rank them", and a local discovery switch (A) | Keep the word; or give election its own word | `auto` means discovery only. Ranking registered transports is election, and the AI spec names it. |
| 2 | Stream transfer with bounded buffering (four storage copies) and media normalisation (seven AI copies): each brief says the other family "plausibly" needs it (S, A) | Core now; or family layers until a second family shows a copy | Family layers. Neither has a second family's copy today. |
| 3 | A guard for user-directed endpoints (no redirects, no private addresses) has one copy, in Atproto (W) | Leave in auth; or an option on `AdapterHttp` | An option on `AdapterHttp`, as the one exception to the two-family rule: the next user-directed fetch must not write its own. |
| 4 | Provider election (`Koan:Providers`) was not inventoried; four places read it | Inventory it before step 5; or treat its decision as the compose tier's input, unchanged | Unchanged for now; a short read before step 5 confirms it has one owner. |
| 5 | A fleet-wide claim over a row has one copy, in Atproto; jobs and consumers plausibly need it (W) | Core part; or a data tool over the conditional write | Not this layer. It is a data tool over `IConditionalWriteRepository`, decided when jobs are reviewed. |

Parts the briefs raised that stay in a family layer: streamed response reading, model catalog, subprocess
hosting, usage accounting, provider concurrency gate, vendor option overlay, model provisioning and job
polling (AI); object-key grammar, range read meaning and content hash (storage); tag index and expiry
arithmetic beyond an absolute instant (cache); redelivery, dead letter and the bounded queue (messaging);
discovery document caching, consume-once state, PKCE and claims mapping (auth).

## 13. Amendments from the family review

Gaps the family leads reported after this spec was accepted, and the ruling on each. The sections above already
read as amended.

| Raised by | Gap | Ruling |
|---|---|---|
| relational, document, vector | The name grammar was declared here and in data's `StoreProfile` | Here, in `AdapterProfile` (5.7) |
| relational | Drivers that pool by connection string have no per-route client object | The holder holds the normalized string (5.4) |
| relational | SQLite's shared in-memory database is not a file route | `LocalRoute` has an in-memory form (5.4) |
| document | DynamoDB with `auto` uses the AWS default chain | A driver's own chain is discovery (5.4) |
| AI | Three assemblies each hold two or three adapters, so identity cannot be the assembly's | An adapter's identity is its provider name; the module's stays the assembly's (2) |
| AI | A per-request route has no node and no probe | A child node, created on first use (5.2) |
| AI | A per-model limit needs a remote catalog | Limits are synchronous over loaded state (4) |
| AI | Child process output was outside the capture rule | `Redactor` (5.6) |
| storage | Listing and presigned URLs are neither mechanism nor guarantee | Native operation, the third kind (4) |
| messaging | Deriving a signing key from a credential was allowed by 5.6 | The sentence is removed. Where the mesh key comes from is messaging's open question |
| storage, messaging | `RetrySchedule` read as belonging to data | It is a plain value in core (5.9) |
| messaging, auth | No reason for stopping, disabled or not configured | Three reason kinds added, all on inactive (5.2) |
| auth | An unreachable sign-in provider must not make the host unready; provider nodes have no probe | Readiness counts required nodes only; reach is skipped without a probe (5.2, 5.3) |
| auth | ASP.NET handlers build their own client; providers have no `AdapterProfile` | `AdapterHttp` offers its handler; `HttpProfile` is separable (5.5) |

### Design in place of guards (2026-12-02)

The owner's direction: remove clutter by design, not by added governance. Section 9 as first accepted held a
**fleet guard** (a spec scanning connector sources for forbidden text, with a list of exceptions) and a **fleet
check** (a build failure for an adapter lacking a spec its chain owes). Both are withdrawn before either was
built. Each rule they stood for is now closed by a shape (the table in section 9), and adoption is by
inheritance from one conformance class per layer. The mandates in section 3 are unchanged; only how they are
held changed. The counts in [BASELINE.md](../BASELINE.md) section 3 stay as a measure taken once at the start
and once at the close, not as a standing check.

ARCH-0151 was amended to match on the same day, at the owner's word: §4, §12, its enforcement summary, its
implementation order and one alternative.
