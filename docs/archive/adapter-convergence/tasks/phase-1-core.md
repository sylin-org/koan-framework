---
type: GUIDE
domain: architecture
title: "Adapter convergence: phase 1 cards (core)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: task cards for the core adapter layer; paths and counts are as of authoring and must be verified
---

# Phase 1: core adapter layer

Read [BOOTSTRAP.md](../BOOTSTRAP.md), then [specs/core.md](../specs/core.md). Each card is one task and one
commit. Everything lands in `Koan.Core` unless the card says otherwise; tests go in
`tests/Suites/Core/Koan.Core.Tests`. Run the tasks in order.

Every card's proof also includes the acceptance contract in [README.md](../README.md).

## C1 · `BoundedMemo`

**Spec.** core 5.1.
**Start here.** `src/Koan.Data.Core/Runtime/BoundedSingleFlightCache.cs` (internal, synchronous, throws at
capacity; three files reference it).
**Deliver.** `BoundedMemo<TKey,TValue>`, public, in `Koan.Core`: single flight, async factory, least-recently-used
eviction at capacity, a failed factory not kept (or kept for a declared time), optional expiry per entry, and
`Rent` returning a lease for a value that owns a resource, with disposal when the last lease of an evicted
entry returns. One type. Keep the trimming note in the existing file in mind: no `Lazy<T>`.
**Move.** Data's readers of `BoundedSingleFlightCache` onto it.
**Delete.** `BoundedSingleFlightCache`.
**Proof.** New specs for each property in the table of core 5.1, including a concurrency spec (many callers, one
factory run) and a lease spec (evicted while rented is disposed only on return). `Koan.Tests.Data.Core` passes.
**Not here.** Moving any other cache onto the memo; each moves with its owner's task.

## C2 · Failure kinds, `Secret`, `CredentialResolver`

**Spec.** core 5.6, 5.8, and the Failure and Secrets mandates in core 3.
**Start here.** `src/Koan.Data.Abstractions/Failures/DataFailureKind.cs`,
`src/Koan.Data.Core/Failures/DataFailurePolicy.cs`, `src/Koan.AI/Resilience/AiProviderFailure.cs`.
**Deliver.** `AdapterFailureKind`, `AdapterFailureException` (kind, native code, retry safe), `FailureMap`;
`Secret` (never prints, fixed-time equality, explicit reveal at the point of use) and `CredentialResolver`
(ordered sources; reports the source, not the value; "none expected").
**Move.** `DataFailureKind` and `AiProviderFailure` are expressed over the core kind: each keeps only the kinds
its family adds. `DataFailurePolicy` consumes a `FailureMap`.
**Delete.** Nothing yet in adapters: their classifiers move with their family rebuild.
**Proof.** Specs: every core kind round-trips through a map; `Secret` does not appear in `ToString`, in a
formatted log message, in JSON serialization, or in an exception built from it. Data core and AI unit suites
pass.

## C3 · `AdapterHttp`

**Spec.** core 5.5, the Retry mandate in core 3, and core 12 decision 3.
**Start here.** `src/Koan.AI/Resilience/` (`AiHttpClientFactory`, `AiTransientRetryHandler`, `AiRetryAfter`,
`AiResilienceConstants`).
**Deliver.** `AdapterHttp` in `Koan.Core`: a client per route, and per call a retry scope (`Safe` or `Never`,
with the defaults by verb), `Retry-After`, a bounded attempt count, a timeout that is always present, capture
of at most 8 KiB with the profile's secret headers and query keys redacted, a never-captured mark, and the
option for user-directed endpoints (no redirects, no private addresses).
**Move.** The four AI adapters that use `AiHttpClientFactory`. They declare their inference calls `Safe`; no
other behaviour changes.
**Delete.** `AiHttpClientFactory`, `AiTransientRetryHandler`, `AiRetryAfter` as AI types.
**Proof.** The `RetryScope` spec of core 9 against a local test handler: a `Never` call is sent once; a `Safe`
call honours `Retry-After`; a stream is not retried after headers; a redacted header and query key do not
appear in a capture. The AI resilience suite passes.
**Not here.** Ollama, ComfyUI, the OpenAI-compatible sub-layer, S3, the vector HTTP stores, Atproto: each moves
with its family.

## C4 · Probe, `auto`, `LocalRoute`, clients per route

**Spec.** core 5.4, and the Probe mandate in core 3.
**Start here.** `src/Koan.Core/Orchestration/ServiceDiscoveryAdapterBase.cs` (about 20 adapter users);
`src/Koan.Redis/Connections/RedisConnectionProvider.cs` (the existing example of one client per route,
bounded).
**Deliver.** `IAdapterProbe` and its result type (reachable, or a reason kind with a message and a correction;
never throws). Discovery validation calls the probe. `auto` discovers and fails with a correction when nothing
is found. `LocalRoute` (base directory, containment, the default `.koan/...` location). A route-keyed client
holder on `BoundedMemo` with leases.
**Move.** `ValidateServiceHealth` implementations become `Probe` in each of the discovery adapters (a
mechanical change: same body, new contract). `Koan.Redis` holds its connections through the holder.
**Delete.** `ServiceDiscoveryAdapterBase.ValidateServiceHealth`; any `auto` branch that returns null or a
default address.
**Proof.** The `ProbeContract` spec of core 9 on every adapter that has a discovery adapter today (an
unreachable address yields "unreachable" within the timeout, without a throw). `LocalRoute` specs: a path
outside the base is refused; the default is applied.

## C5 · Node graph and initialization pipeline

**Spec.** core 5.2, 5.3, 7, 8; ARCH-0151 §10, §11.
**Start here.** `src/Koan.Core/Adapters/` (13 files, about 720 lines; one adapter outside core uses them:
the OpenAI-compatible base), `src/Koan.Core/IHealthContributor.cs`,
`src/Koan.Data.Core/Readiness/DataSourceReadinessCoordinator.cs`.
**Deliver.** `AdapterNode` with the five states and a reason; dependencies across families, optionally on a
capability; typed slots; immutable snapshot on change; the pipeline with its five tiers and four triggers,
single flight per node, with core's compose and reach steps; first use awaiting a run in flight up to the
node's timeout; the provisioning gate. `/health/ready`, facts and the startup report read the graph. Core
registers the host's `TimeProvider` once, and the seven `GetService<TimeProvider>() ?? TimeProvider.System`
sites read it (register R14).
**Move.** The OpenAI-compatible base onto a node. Data's readiness coordinator callers onto the pipeline.
**Delete.** Every type in `src/Koan.Core/Adapters/`; `DataSourceReadinessCoordinator`.
**Proof.** Specs through a real `AddKoan()` host: a node with an unreachable route is unavailable with the
reason "unreachable" in `/health/ready` and in facts; a dependent node is not ready; a recheck after the route
becomes reachable makes both ready; two concurrent first uses run the steps once.
**Note.** This is the largest core task. If the explore step shows it cannot be one reviewable commit, propose
a split in the ledger before writing code.

## C6 · `CapabilityBinding`, `AdapterWorker`, `RetrySchedule`

**Spec.** core 4, 5.9.
**Start here.** `src/Koan.Core/Capabilities/IDescribesCapabilities.cs` (31 files reference it).
**Deliver.** `CapabilityBinding`: inspects an adapter once, one typed reference per interface, a null test on
the hot path. `AdapterWorker` over `BackgroundService` (starts once, bounded drain, ordered dispose, state on
its node). `RetrySchedule` (delays with backoff, attempt limit). The pipeline's background retry runs on them:
`AdapterGraph.ScheduleRetry` (C5a's minimal loop, register R24) is replaced. A capability dependency is answered
by the binding in place of C5a's type test on `NodeDeclaration.Owner`, and compose gains its "bind
capabilities" and "check profile" work.
**Delete.** Nothing: `IDescribesCapabilities` stays as the listed bridge until phase 4 ends. Do not add a reader.
**Proof.** Specs: a binding over a type implementing two of three interfaces exposes exactly two; a worker
asked to stop drains within its bound and reports stopped; a schedule stops at its limit.

## C7 · Core conformance class

**Spec.** core 9.
**Start here.** `src/Koan.Testing`, `src/Koan.Testing.Containers/KoanDataSpec.cs` (the base data's kit classes
derive from today); the four `*.AdapterSurface.TestKit` projects under `tests/Suites` (cache, data, vector,
web), to see what each repeats.
**Deliver.** One abstract conformance class for the core layer, in the existing testing project that every kit
can reference: it boots a real `AddKoan()` host for one adapter on a controlled `TimeProvider`, and holds
`ProbeContract` and `SecretRedaction` as test methods. A method reads the adapter's `CapabilityBinding` and
profile to decide what it asserts (an adapter with no route passes `ProbeContract` by having no probe). No new
project unless no existing one can hold it; say why in the ledger.
**Do not** write a spec that reads source text, an analyzer, or a list of exceptions. If a rule in core 9's
table turns out to have no shape that closes it, record it in the ledger for the consultant.
**Proof.** A test adapter written for the spec, deriving the class: reachable and unreachable routes, a marker
secret forced through a failure. A second test adapter that reads the wall clock fails the class's clock
method, shown once.
**Then.** C8 derives the class twice. Data's kit moves under it in D8.

## C8 · Core proved on Redis and the OpenAI-compatible sub-layer

**Spec.** core 2 and 11 (last paragraph).
**Start here.** `src/Koan.Redis/`, `src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs`.
**Deliver.** Both declare an `AdapterProfile`, implement `IAdapterProbe`, supply a `FailureMap`, resolve their
credential through `CredentialResolver`, and appear as nodes. The OpenAI-compatible base uses `AdapterHttp`.
Nothing about their family contract changes.
**Proof.** Each derives the core conformance class (C7), and it passes on both. `pwsh scripts/forge-verify.ps1 -Adapter
Redis -Plane record` exits `0`. The AI suite for the OpenAI-compatible adapters passes.
**Then.** The consultant reviews phase 1 as a whole against core.md before phase 2 starts, and records any
change to the spec that the proof forced.
