---
uid: reference.modules.koan.testing
title: Koan.Testing - Technical Reference
description: Entity conformance batteries, host ownership, capability gating, and failure behavior.
packages: [Sylin.Koan.Testing]
source: src/Koan.Testing/
---

## Contract

`Koan.Testing` is the application-facing Entity conformance kit. A consumer subclasses
`EntityConformanceSpecs<TEntity>`, supplies `NewValid()`, and receives capability-aware integration
tests without recreating host, storage, partition, or reference-oracle wiring.

The package depends on the xUnit-free `Koan.Testing.Hosting` host, Data.Core's Entity grammar, and
Data.Abstractions' filter oracle. Container fixtures remain in `Koan.Testing.Containers` so application
tests do not acquire Testcontainers dependencies merely by referencing the conformance kit.

## Lifecycle

xUnit creates one conformance instance for each inherited battery. `InitializeAsync`:

1. creates a unique temporary root and Entity partition;
2. seeds Test-environment JSON and SQLite settings;
3. applies the consumer's `Configure` overrides;
4. starts a real `KoanIntegrationHost` with `AddKoan()`.

The generic host's `AppHostBinderHostedService` owns the process-default provider with a
compare-and-release lease. Every inherited battery additionally enters `AppHost.PushScope(host.Services)`,
so static Entity operations resolve the correct provider in
their own async flow even while another conformance host is active. `DisposeAsync` delegates to
integration-host disposal, then removes the temporary root. Both phases are attempted; either failure
fails teardown and dual failures are reported together. Stopping an older overlapping host cannot clear
a newer owner.

The scope is deliberately battery-owned instead of being pushed once from xUnit `InitializeAsync`:
async-local changes made inside a lifecycle callback are not a public scheduling contract for the
later test-method invocation. Consumers therefore need no assembly-wide parallelization switch.

## Battery behavior

### Always applicable

- `RoundTrip_persists_and_reads_back_by_id` verifies id assignment and read-after-write.
- `Paging_returns_every_row_exactly_once` inserts 23 valid instances and reads pages of 10 until the
  short final page.
- `Partition_isolates_writes` verifies visibility in the owning partition and absence in another.

### Capability or trait gated

- `QueryPushdown_agrees_with_reference_evaluator` runs only when the adapter declares
  `query.filter`. It compares `Id` equality, inclusion, inequality, and empty-filter results with
  `InMemoryFilterEvaluator`.
- `Cacheable_invalidates_on_delete` runs only when the Entity has the cache attribute, detected by
  full type name to avoid a hard Cache package dependency.
- `Embedding_does_not_break_the_save_path` runs only when the Entity has the embedding attribute,
  also detected without a hard AI package dependency.

## Consumer extension points

- `NewValid()` is required and must return a fresh business-valid Entity without relying on a
  parameterless-constructor constraint.
- `Configure(IDictionary<string, string?>)` may replace defaults or add adapter settings before host
  construction.

There is intentionally no repository factory, service-registration callback, fixture locator, or
scaffolding generator on the public surface. Tests needing custom DI composition should use
`KoanIntegrationHost` directly.

## Adapter conformance

`AdapterConformance` is the core layer's one conformance class (ARCH-0151, core layer 9). Adoption is by
inheritance: an adapter's test project has one class deriving it, or deriving its family's class, which
derives this one. The fixture is two members: `Node` (the id of the node the adapter declares) and
`Configure(KoanIntegrationHost.Builder, port, credential)` (point the adapter at that loopback port, in
its own route form, with that credential; an adapter written in the test project registers itself
there too).

Each spec boots its own host through `KoanIntegrationHost` with `AddKoan()`, a `FakeTimeProvider`
standing still at 2001-01-01 registered as the host clock, and `Koan:Environment` `Test`. A node the
fixture does not bring in fails the spec, naming the nodes that are declared. Every spec runs on every
adapter; what it asserts comes from the node:

| Spec | Reads | Asserts |
|---|---|---|
| `ProbeContract` | `IAdapterProbe` in `AdapterNode.Capabilities` | On a closed loopback port the probe answers `Unreachable` with a correction, within 3 s (plus 2 s to settle), without a throw. No probe in the binding: nothing to reach, passes. |
| `SecretRedaction` | `AdapterProfile.Credential` | Booted with a marker credential on a closed port, the node is used once (a failure). The marker is in no captured log line (message, structured values, scopes, exception), no fact (`KoanFactJson`), no health sample, no node's message or correction, and not in what first use threw. When the profile declares a credential source (required or optional), the node must hold the marker. |
| `HostClock` | `IAdapterProbe`, `AdapterProfile.Timeout` | On a loopback address that accepts and never answers, the probe, given a token on the host clock, has not given up after 1 s of real time with the host clock still; once the clock passes the profile's timeout it answers `Unreachable` within 2 s, without a throw. An immediate `Reachable` answer did not wait, and passes. |

`HostClock` catches a wall-clock bound shorter than its one-second window; a longer one is caught by the
family specs that read time (expiry). The class reads no source and takes no exception list.

`AdapterConformance.ProbeHolds(probe, route)` and `ClosedPort()` run the probe rule on a probe that is not
yet a node's: the discovery adapters in `Koan.Core.Probe.Tests` until their family rebuilds (register R21).

## Test clock

`TestClock.AdvanceUntil(time, condition, step, cap)` is the one way a spec moves a `FakeTimeProvider` past a wait the
code under test owns (a worker's interval, a retry's backoff, a step's timeout): the clock moves `step` at a time until
`condition` holds, with a short yield between steps so woken code runs before the condition is read again. It returns
how far the clock moved, and fails with `TimeoutException` once `cap` of test time has passed. A wait completes only
once the clock has moved past it; a clock that completes every wait at once is not a substitute.

## Failure and skip behavior

- Host startup, composition, provider access, assertion, and Entity-operation failures propagate with
  their original exception.
- Trait and capability absence produce explicit skips naming the missing declaration.
- Temporary-root deletion is part of the owned lifecycle. A cleanup failure is a failed conformance
  result, and a simultaneous host-disposal failure is retained in the same aggregate exception.

## Evidence boundary

The meta-suite proves positive batteries, trait gating, a deliberately failing paging oracle, fail-loud
provider selection, host-owner preservation, and concurrent same-Entity specifications resolving
distinct hosts through generated module composition. TaskGraph provides an application-level consumer
proof using the one-method inheritance grammar.
