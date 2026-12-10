---
uid: reference.modules.Koan.core
title: Koan.Core - Technical Reference
description: Core utilities, primitives, and conventions used across Koan modules.
packages: [Sylin.Koan.Core]
source: src/Koan.Core/
---

## Contract

- Inputs/Outputs: foundational types, result helpers, guards, common abstractions, and the generic
  logical-flow context/carriage contract used by higher pillars.
- Options: follow ADR ARCH-0040 for constants/options.
- Error modes: required terse host-backed surfaces use `KoanHostContextException`; avoid magic values.
- Runtime ownership: there is no process-wide host. A Koan host binds to the logical flow that builds it, through the
  standard host's `HostBuilt` announcement (`HostFlowBinding`), until its root provider is disposed. Entry points open
  flows: an application's `Main` (its `Build()`), each test (the test tree's per-test hook), each request (Koan.Web's
  outermost middleware), and each background owner (it enters its own host). Hosts that run side by side in one
  process never see each other (T4).
- Startup order is Koan's, not the application's: the host is bound before it starts, runtime discovery runs and every
  module's `Start` runs in `IHostedLifecycleService.StartingAsync`, which the host completes before any hosted
  service's `StartAsync`. An application hosted service registered before `AddKoan()` starts inside the host's flow
  and with Data's routes hydrated (ARCH-0140). A host configured to start services concurrently
  (`HostOptions.ServicesStartConcurrently`) runs the starting phase concurrently too, and loses this order; its
  services still inherit the host's flow.

## Key types

- Core primitives surfaced by other modules (data, web, messaging, ai).
- `KoanCompositionScope` (`Koan.Core.Composition`): the one owner of composed catalogs, the per-host state a pillar
  declares into while a host composes. `Declare<T>(operation, create)` requires an open composition and refuses one
  whose `AddKoan` already completed (the session's freeze), naming the operation either way; it finds or adds the
  catalog through a per-collection `Type -> instance` index on `SemanticCompositionSession`, registering the instance
  once as a singleton so the built host resolves the same object. `Attach<T>(services, create)` is the module
  registration path (idempotent, no open scope needed). `Find<T>()` reads the open composition only when one is open,
  otherwise the flow's bound host (a disposed host reads as none); `Find<T>(services)` reads one collection. There is
  no process fallback catalog, no seeding and no reset: two collections never share a catalog.
- `IKeyedLeaseGate`: process-local same-key action exclusion. One short lock joins gate lookup with
  caller registration and final-reference retirement with removal; waiting and executing callers
  retain the same gate. Semaphore waits, actions and releases run outside that lock. Timeout covers
  acquisition only; cancellation is cooperative inside the action. This does not share action
  results, provide a distributed lease, or fence cache invalidation against an in-flight factory.
- `BoundedMemo<TKey,TValue>` (`Koan.Core.Concurrency`): the bounded, single-flight memo adapters and pillars hold
  values in. `Get` takes a synchronous or an async factory; concurrent callers for a key share one creation, and a
  waiter's token ends only its own wait. At capacity the least recently used entry is evicted, preferring one whose
  creation has finished so a creation in progress keeps its single flight. A failed creation is
  not kept unless `keepFailuresFor` declares how long its failure is the answer; `expireAfter` bounds how long a
  value is served. `Rent` leases a value that owns a resource: the memo disposes it at eviction, expiry or its own
  disposal when no lease is out, otherwise when the last lease returns; a value taken with `Get` is never disposed,
  and one key is used through one of the two. A creation that asks for its own key fails with a correction rather
  than waiting for itself. Expiry reads the `TimeProvider` it is given. The memo is process-local and does not
  fence invalidation across hosts.
- `AdapterFailureKind`, `FailureMeaning`, `FailureMap` and `AdapterFailureException` (`Koan.Core.Failures`): what a
  store or provider failure means in the words every adapter family shares (unreachable, timeout, unauthenticated,
  forbidden, rate limited, overloaded, invalid request, invalid response, not found, conflict, transient, and `Unknown` for a code no
  map knows). An adapter declares a `FailureMap` from its native codes (an error number, a SQLSTATE, an HTTP status,
  a vendor code, a stream error event, an exit code) to a `FailureMeaning`; lookup ignores case and surrounding space,
  never reads message text, and refuses a code mapped twice or to `Unknown` when the map is built. A family adds its
  own kinds without a second map: `FailureMeaning.FamilyKind` carries a value of the family's enum over the core kind
  it refines (data's `DataFailureKind.UniqueConflict` over `Conflict`), so a reader that knows only core still decides
  by `Kind`. `AdapterFailureException` carries the whole `Meaning` (`Kind` reads its core kind), the native code,
  whether repeating the call is safe, the store's retry-after, and the `NodeId` of the node that failed when the
  producer knows it; a family refines through `Meaning.FamilyKind` and derives no exception of its own. `kind.IsTransient()` (`AdapterFailureKinds`) is
  the one answer to which kinds waiting can clear (`Unreachable`, `Timeout`, `RateLimited`, `Overloaded`,
  `Transient`).
- `Secret` and `CredentialResolver` (`Koan.Core.Security`): a credential from the point it is resolved. A `Secret` is
  a sealed class whose only text is `[secret]` (`ToString`, interpolation, log formatting, exception messages; it has
  no public property, so JSON writes `{}`); equality compares SHA-256 digests in fixed time, so neither content nor
  length shows in its timing; `Reveal()` is the one way to the value. `CredentialResolver` tries declared sources in
  order (an options value, environment variables read through `Configuration`, the presence of a file whose owner
  holds the credential, a value adopted from discovery) and reports the source's name, never the value. Its one
  `CredentialNeed` says what a missing credential means: `new CredentialResolver()` requires one (compose fails with
  `NotConfigured`), `CredentialResolver.Optional` uses one when a source supplies it, and
  `CredentialResolver.NoneExpected` declares that no credential is taken.
- `AdapterHttp`, `HttpProfile`, `RetryScope` and `HttpFailure` (`Koan.Core.Http`): the HTTP client an adapter is
  handed. An `HttpProfile` is a plain value: the timeout (always present, retry waits included), the `Retry`
  schedule (a `RetrySchedule`: first delay, ceiling, and retries after the first send, stated, 0 to 9; default 1 s
  doubling to 30 s, 2 retries; `RetrySchedule.None` turns retry off), the header and scheme the credential goes in,
  the request headers and query keys that are
  secret, a `FailureMap` with a reader for the server's own error codes, the family's exception factory, and whether
  the endpoint is user-directed, and `TrustedRoots`, a PEM file of private roots that `RootTrust` uses to repair only
  a chain system trust rejects (re-read on each repair; a name mismatch still fails; validation is never off).
  `AdapterHttp.Create(profile, route, Secret?, TimeProvider)` binds it to a route and
  a credential; `At(route)` reaches another route over the same handler and connection pool and holds nothing per
  route. Each call states a path, a body and a `RetryScope` (`GET` and `HEAD` default to `Safe`, every other verb to
  `Never`); `Send<T>(method, path, value, JsonTypeInfo<T>)` serializes the document from source-generated type
  information, so it stays NativeAOT-clean. A `Safe` call with a replayable body is retried when the failure's kind
  is transient (`Unreachable`, `Timeout`, `RateLimited`, `Overloaded`, `Transient`: a connection failure, 408, 429,
  5xx, 529), waiting `Retry-After` (delta, date or `retry-after-ms`), else the wait the profile's `RetryWait` reads
  from the failed body (a quota's retry delay), each cut to the schedule's ceiling, else the schedule's delay, counted
  by the schedule, on the
  `TimeProvider`; a response whose success headers arrived is never resent, so a stream is retried only before its
  headers. One deadline bounds the send, every wait and the read of a failed body. A failed call is classified by the
  codes the profile reads from the body, then by its status (the profile's map, then `AdapterHttp.MeaningOf`), and reaches
  the family as an `HttpFailure` with at most 8 KiB of the body, every secret header value, cookie value, secret
  query value and key-shaped token removed (none when the call is marked `neverCapture`). The credential is sent only
  to the bound route's origin. A user-directed profile follows no redirect, uses no proxy, and refuses a name that
  resolves to a loopback, private, link-local or otherwise non-public address before connecting.
  `AdapterHttp.Handler(profile, time)` is the retry, timeout and guard pipeline alone, for a component that builds its
  own client.
- `IAdapterProbe`, `ProbeResult` and `AdapterReason` (`Koan.Core.Routes`, `Koan.Core.Failures`): whether a route can
  serve. `Probe(route, ct)` is the only member and never throws; a body that does is classified by `ProbeResult.From`.
  `ProbeResult.Within(probe, route, timeout, time, ct)` bounds any probe by a deadline on the `TimeProvider`, returns
  `Unreachable` at the deadline even for a body that ignores its token, and throws only for the caller's own
  cancellation. A failed result carries an `AdapterReason` (`Unreachable`, `Unauthenticated`, `NotInstalled`,
  `MissingDependency`, `Misconfigured`, `NotConfigured`, `Disabled`, `Stopping`), a de-identified message and a
  correction; `AdapterReason.From(kind)` is the one bridge from an `AdapterFailureKind`. HTTP probes go through
  `AdapterHttp` with `RetryScope.Never`.
- `ServiceDiscoveryAdapterBase` (`Koan.Core.Orchestration`) is the resolver: it builds candidates (configuration,
  environment, container, Aspire, the well-known local address) and accepts the first whose probe answers `Reachable`
  or `Unauthenticated` (a refused credential proves the server is there) and that `Admits` the request. `auto` means
  discover: when nothing answers, discovery fails with every candidate tried, its reason, and a correction, and no
  unprobed address is returned. The accepted route is reported with its `ProbeResult`.
- `LocalRoute` (`Koan.Core.Routes`): a route on this machine. `Of(configured, defaultPath, baseDirectory?)` applies
  `.koan/{defaultPath}` when nothing or `auto` is configured and resolves a relative path against the working
  directory; `Combine(...)` places a file or directory under the route and refuses one that leaves it;
  `Replace(temp, path, ct)` commits a file written beside its target so a reader sees the old file or the new one
  (on Windows a POSIX-semantics rename that replaces a file a reader holds; where the volume refuses it,
  `File.Move` retried briefly against a held target, which is not atomic against open readers; never a copy across
  volumes); `InMemory(name)` names a store with no path.
- `RouteHolder<TClient>` (`Koan.Core.Routes`): one client per route over `BoundedMemo`. `Rent` lends a lease for a
  scope; `Hold` keeps a client for the holder's life (bounded by its capacity); disposing the holder disposes every
  client it opened. The adapter supplies only how to open one; `AdapterHttp.At` needs no holder.
- `Redactor` (`Koan.Core`): the one redaction owner. `DeIdentify` masks connection strings and URIs for facts and
  logs; `Redact(text, knownSecrets, maxLength)` removes known values and key-shaped tokens (`sk-`, `AIza`, Zhipu
  `id.secret`, `Bearer` tokens, OpenAI `org-`/`proj_` ids, credential query parameters) from vendor text and folds it
  to one bounded line.
- `Koan.Core.Json.KoanJson`, `JsonDefaults`, `KoanEnumJsonConverterFactory`, and `KoanJsonModifiers`:
  canonical `System.Text.Json` wire and admission options, enum string encoding (honoring
  `[JsonStringEnumMemberName]`, `[EnumMember]`, and `[Flags]`), `ShouldSerialize<PropName>()`
  predicate composition, and additive collection construction for concrete `IEnumerable<T>` types
  with public parameterless constructor + `Add(T)` (requiring public `Clear()` if constructor-seeded).
  Data and Web compose their own persistence/admission policies onto these modifiers without changing
  global `JsonSerializerOptions.Default`.
- `KoanContext`: one exact-type-keyed immutable context snapshot for the current logical execution
  flow. `Push<T>` and `Suppress<T>` restore the prior snapshot when their scopes are disposed.
- `IKoanContextCarrier`: a module-owned serializer/restorer for one opaque, versioned context axis. Its
  default-interface `Admit(captured, ct)` admits everything; a carrier overrides it when a carried value
  must name something that exists on the receiving host (ARCH-0156).
- `KoanContextCarrierRegistry`: the host-owned, deterministic registry that captures registered axes,
  validates all identities and trust requirements before restore, suppresses absent axes, and unwinds
  partial scopes in reverse order. `Admit(bag, trust, ct)` runs each present axis's admission after the
  same validation, only when trust is below `HostTrusted`; an ingress awaits it, then calls the
  synchronous `Restore` in the same method so the pushed scopes stay in its flow. Its value-free
  `Descriptors` projection exposes only each `CarrierDescriptor(AxisKey, MinimumIngressTrust)` in
  ordinal axis order.
- `ContextIngressTrust`: provenance supplied by an ingress (`Unverified`, `Authenticated`, or
  `HostTrusted`); it does not imply confidentiality, authorization, delivery, or payload correctness.
- `KoanContextCarrierException`: safe machine-readable carriage failures containing bounded axis
  identities and trust posture, never carried values or implementation exceptions.
- `KoanContextFingerprint`: a domain-separated, length-delimited SHA-256 identity over a canonical
  carrier bag and optional logical identity parts. It is for dedupe/keys, not confidentiality or trust.
- `AppHost.Current`: the provider of the host this flow belongs to, or null. Released bindings are transparent, so a
  host disposed out of order or a failed start never leaves a dead provider in the flow.
- `AppHost.OpenFlow()`: an entry point opens a flow; hosts bound later in it, even by async helpers, belong to it.
- `AppHost.PushScope(IServiceProvider)`: selects a provider for one flow until disposed, for work that starts outside
  its host's flow (a shared fixture, a callback that does not flow `ExecutionContext`).
- `AppHost.Bind(IServiceProvider)`: joins the calling flow; Koan binds every host it builds.
- `AppHost.GetRequiredService<T>(operation)`: resolves a required service from the selected host and
  distinguishes missing host, disposed host, and missing service through `KoanHostContextException`.
- `AppHost.Identity`: resolves the immutable identity snapshot registered by that same provider;
  hostless callers receive the frozen `KoanEnv` application identity.
- `KoanLog.For<T>()`: creates a category-only reusable scope. Each emission resolves
  `ILoggerFactory` from the current `AppHost` provider, so host flows also govern
  logging without a second ambient owner.
- `IKoanRuntimeFacts`: read-only access to the current host's schema-versioned runtime fact envelope.
  Recording a fact the store already holds unchanged (all but its observation time) takes no lock and writes
  nothing, so a hot path that records the same decision on every call costs one dictionary read. A changed fact is
  written under the store's gate and marks the envelope stale; the ordered envelope is built once per change, when it
  is next read, and its `Sequence` counts the changes (ARCH-0140).
- `KoanFactKind.Guarantee`: schema-2 meaning for a value-free guarantee projected from a canonical
  concern plan or realization receipt. Startup selects by kind; Web and MCP serialize the same envelope.
- `KoanApplicationReferenceManifest`: immutable host-owned direct `PackageReference`/
  `ProjectReference` provenance. `IsPresent=false` means unknown provenance; it must never be replaced
  by inference from loaded assemblies.
- `KoanFactJson`: the canonical deterministic JSON projection used by Web and MCP.
- `KoanModule.ReportComposition`: optional fail-soft evidence projection invoked only on constitution-active
  retained module instances. It reads canonical plans/receipts after host construction; it is not a
  provider-election or structural-contribution lifecycle.
- `ServiceDiscoveryAdapterBase`: the concern-owned discovery template. Adapters supply environment,
  runtime-topology, normalization, and health hooks but cannot replace activation or precedence.
- `KoanServiceAttribute`, `ServiceKind`, and `DeploymentKind` in `Koan.Core.Services`: the
  always-present runtime service description read by discovery and, by metadata name, external
  topology tooling. Core has no dependency on a Koan topology package.
- `AdapterGraph` and `AdapterNode` in `Koan.Core.Nodes` (ARCH-0151 §10, §11): the host's one graph of
  provider sources. A module declares a node with a `NodeDeclaration` (id, family, required, route,
  profile, owner, dependencies, initialization steps), registered in DI when it is known at
  composition or passed to `AdapterGraph.Declare` by its owner. Each node holds an immutable
  `NodeStatus`: one of `Inactive`, `Pending`, `Ready`, `Degraded`, `Unavailable`, with an
  `AdapterReason`, a de-identified message and a correction.
- `AdapterProfile` is what an adapter declares about itself as data: the `Timeout` (first use's
  wait, and the bound on each probe and step), the `Credential` it takes, and the `Http` it speaks. Compose checks it; a
  timeout that is not positive and finite makes the node unavailable with `Misconfigured` until a recheck. With `Http`
  declared, the graph hands the owner `AdapterNode.Http`: one `AdapterHttp` bound to the node's resolved route and
  credential on the host clock, so the owner builds no client and holds no key. There is none while the route is
  unresolved (`auto` before reach); a run that finds the route or credential changed builds it again (the replaced
  client stays open for calls in flight until the next change or the graph's disposal); a route that is not an http or
  https address is `Misconfigured`. A child speaks through its parent's client at its own route.
- `CapabilityBinding` (`Koan.Core.Capabilities`, core layer 4) reads an adapter once and keeps one typed
  reference per interface it implements: a layer calls `Get<T>()`, keeps the reference and tests it for
  null, and never casts the adapter. Compose binds the node's `Owner` into `AdapterNode.Capabilities`; the
  node's probe is the binding's `IAdapterProbe` (an owner without one has nothing to reach, and reach is skipped),
  and a `NodeDependency.OnCapability<T>()` is answered by the nodes whose binding has `T`.
- `AdapterWorker` (a base over `BackgroundService`, core layer 5.9) runs a background loop: it starts
  once, a stop waits for `Work` up to its `Drain` bound, then disposes what it took with `Own` in the
  reverse order, and its node shows inactive with reason `Stopping` from the stop on (unavailable if
  `Work` fails). `RetrySchedule` is a plain value: a first delay growing by a factor to a ceiling, and an
  optional attempt limit (`Delay(attempt)` is null past it).
- A periodic worker (a sweep, a purge, a refresh or rotation loop, the job worker) registers with
  `services.AddKoanWorker<TWorker>()` (or its factory overload), never `AddHostedService`. The worker is a
  singleton, so a caller can still drive it directly, and a `KoanWorkerGate<TWorker>` is the hosted service:
  it starts the worker only while the host's `KoanWorkersOptions.Enabled` (`Koan:BackgroundServices:Enabled`,
  default true) is on, and when it is off never constructs it. Each host binds its own switch; test hosts turn
  it off. The `koan.hosting.workers` fact names the switch and every declared worker (`held: ...` when off).
  A loop that delivers or serves work stays an ordinary hosted service and is never gated: the adapter graph's
  retries, the communication binding hosts, the storage catalogue rebuild, storage replica sync (it carries
  journalled writes to the durable tier) and the MCP stdio transport.
- The initialization pipeline runs the tiers in order: compose (route, credential, capability binding and
  profile check, no I/O), dependencies, reach (the probe, or discovery for an `auto` route), then the declared
  `IInitializationStep`s by tier (`Validate`, `Provision`, `Verify`). A step answers with a
  `StepVerdict`. Triggers are startup (every node, in the background, after compose), first use
  (`AdapterNode.Ready`, which awaits the run and throws what the failing step threw, or
  `NodeNotReadyException` with the reason and correction), `AdapterNode.Recheck` (which rechecks the node's
  parent and dependencies first, depth first, so a dependency that still shows ready but has gone away is
  found before the node runs) and a background retry
  for a verdict that may change later (one `AdapterWorker` per graph, on a `RetrySchedule` of 2 s doubling
  to 1 minute, on the host clock). One run is in flight per node, and every caller in that window
  shares it. Writing the verdict and ending the run are one step, so a caller that sees a verdict and
  asks for a run (a recheck) starts a new one rather than joining a run that has already decided. A provision step asks `ProvisioningGate.Allows(graph, consent)` before it creates anything,
  since only the step knows whether anything is missing. The gate reads the environment and the
  `Koan:AllowMagicInProduction` of the host the graph belongs to, never the process's, so two hosts in one
  process decide for themselves; a graph composed without a host is judged as Production.
- Stopping (the host's `StoppingAsync`, or disposing the graph) starts no step, cancels the runs in
  flight, and waits for every step still running to return, up to the longest of their nodes' timeouts. A
  caller's wait ends at the deadline or on stopping, but the step it waited for is not abandoned: nothing a
  step opens outlives the host.
- A node stores one value, its own state (what its last run or its worker said). `AdapterNode.Status` is
  computed when read: the own state; then what the node stands on, by one rule the run's dependency step
  shares (its parent and a required dependency that cannot serve make it unavailable, an optional one
  degraded); then, for a node itself ready, its children. A node nobody requires whose verdict, until its
  configuration changes, is `NotConfigured` or `Disabled` shows inactive; a required one stays unavailable
  with that reason. `Ready()` and `graph.IsReady` read own states
  only, with no lock and no walk of children: they are the way to ask whether a node can be used now.
  First use of a node that serves itself but stands on one that cannot awaits that one, within the same
  timeout. A dependency that goes away shows on its dependents without running them; one that comes back
  runs the dependents whose own run stopped waiting for it.
- Child nodes (`AdapterNode.Child`, bounded by `ChildCapacity`, least recently used first;
  `AdapterNode.Forget`) are not shown one by one. One rule carries them: while one or more children
  are unavailable, a parent that is itself ready shows as degraded, naming the first of them with its
  reason and correction. The rule reads the children's own states when the parent's status is read (at
  most `ChildCapacity` of them), so a child that recovers, is forgotten or is evicted leaves at once. A
  child that could not serve for now runs again on its next use.
- A node's `koan.node.status` fact and `node:<id>` health sample are views of its status read when asked:
  the graph is an `IHealthSource` the aggregator reads at snapshot time and an `IKoanFactSource` the fact
  store reads when the facts are asked for. Nothing is pushed or recorded for a node, so `/health` and the
  facts agree with the graph in the same instant. The facts envelope's sequence adds the graph's version,
  one counter moved after each write a view depends on (a node's own state, a child created or forgotten,
  who is required).
  Readiness counts required nodes only (a required node makes its dependencies required); an optional
  node that cannot serve shows as degraded. The startup report lists the nodes, and the end of the
  startup run writes one warning block for the nodes that are not ready.
- `ServiceDiscoveryReporting`: reuses the normal discovery adapter to render startup provenance; it
  does not implement another endpoint-election policy.
- `DiscoveryCandidatePriority`: the canonical explicit → environment alias → automatic → host-gateway →
  loopback ordering used by every discovery adapter and optional contributor.
- `buildTransitive/Sylin.Koan.Core.targets`: emits static composition, the embedded resolved-module
  and direct-reference manifests, and trimming roots for applicable executable builds even when Core
  arrives through a bundle.

## Usage guidance

- The host registers `TimeProvider` once (`TimeProvider.System`); every layer reads it from DI, and a test
  host replaces it before `AddKoan()`.

- Prefer these utilities over bespoke helpers; keep concerns separated.
- Put immutable, module-owned meaning in `KoanContext`; keep services and disposable runtime objects
  in the host's DI container. Higher modules should expose business-named facades such as `Tenant`,
  not require application code to manipulate generic context directly.
- Register `IKoanContextCarrier` implementations through the module's normal composition path. The
  caller restoring a durable bag must state its `ContextIngressTrust`; format validation alone is not
  authentication. An ingress that can receive a bag below `HostTrusted` awaits `registry.Admit` before
  `Restore`; a refusal is `KoanContextCarrierException.AdmissionRefused`, naming the axis, never the value.
- Let `AddKoan()` and the generic host manage the default provider. Use `PushScope` for concurrent
  integration hosts, jobs, or other explicit execution contexts.
- Custom hosting integrations that call `Attach` must keep its lease for exactly the provider's active
  lifetime and dispose the lease no later than the provider. Prefer `StartKoan()` for synchronous
  console startup; it owns a standard Generic Host internally.
- Resolve host-specific application identity through `AppHost.Identity` or an explicitly supplied
  provider. Do not retain configuration-derived identity in another process static.
- Do not cache services obtained from `AppHost.Current` in process-static fields. Immutable reflection
  metadata may be process-static; services and configuration remain host-owned.
- Reserve `GetRequiredService<T>(operation)` for terse framework APIs and advanced hosting seams.
  Application business code should use constructor injection. Optional probes should retain explicit
  `Try*`, nullable, or availability behavior instead of throwing this exception.
- Static `KoanLogScope` fields are safe because they retain only category text. A hostless flow or a
  selected provider without `ILoggerFactory` emits nothing and never falls back to another host.
- Read fact `Code`/`ReasonCode`/`State` for automation. Do not parse startup prose or treat
  `Complete=false` as healthy.
- Treat `Guarantee` as explanation, not health or provider-fleet certification. Read its explicit
  bounds and never infer topology, confidentiality, durability, or exactly-once semantics.
- Framework/capability packages that need runtime evidence override `ReportComposition` on their
  descriptor-backed module. Do not create a reporter service, discoverable contributor, or second module
  object; never include configuration values, ambient dimensions, credentials, or business payloads.
- Layer optional engines through the concern-owned contributor seam. Compatibility metadata is inert;
  the engine's Reference = Intent registration activates contribution; adapters never probe assemblies.
- Keep the checked-in `koan.lock.json` under review. It contains static app/module identity and direct
  application reference provenance;
  negotiated elections and runtime facts belong to `obj/koan.lock.resolved.json`.
- Lockfile `app.name` is the executable assembly identity and is excluded from `modules`; friendly
  application identity remains an operator/runtime-facts concern.
- Foundation packages keep their own ordinary identities (for example `Example.Approvals.Foundation`).
  Generated reference manifests accept the build writer's package/project name grammar without a
  `Sylin.Koan` prefix requirement. Only reachable dependency edges activate available modules;
  unrelated modules remain inactive. Malformed records still fail with corrective rebuild guidance.

## Observability & Security

- Runtime facts exclude arbitrary payloads, raw exception messages, stack traces, and configuration
  values. They still expose topology identifiers and should use an operational access boundary.
- Context values and opaque carrier payloads must not enter runtime facts, startup prose, logs, or
  exceptions. `KoanContextCarrierRegistry.Descriptors` is the current safe inspection boundary. A
  later runtime-facts/startup projection may reuse it without widening the data disclosed.

## References

- ARCH-0040 config and constants: `/docs/decisions/ARCH-0040-config-and-constants-naming.md`
- Engineering guardrails: `/docs/engineering/README.md`
- Runtime facts: `/docs/engineering/runtime-facts.md`
- ARCH-0111: `/docs/decisions/ARCH-0111-unified-runtime-facts.md`
- ARCH-0113: `/docs/decisions/ARCH-0113-entity-capability-communication.md`
- ARCH-0114: `/docs/decisions/ARCH-0114-layered-capability-activation.md`

## Registry discovery ordering

Module initialization registers discovered service-discovery adapters after its assembly scan has put every reachable
assembly's descriptors into `KoanRegistry` and filtered them against the compiled host constitution (ARCH-0138,
ARCH-0139). A host composed before any of the application's code ran therefore has the active constitution's adapters;
a collection given only `AddKoanCore()` and never composed has none.
