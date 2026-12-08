---
id: ARCH-0153
slug: data-plane-decisions-expressed-once
type: ARCHITECTURE
domain: architecture
audience: [developers, architects, ai-agents]
status: Accepted
date: 2026-12-08
last_updated: 2026-12-08
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-08
  status: reviewed
  scope: decision record of the 2026-12-08 architecture review after ARCH-0152's first milestones; nothing in it is implemented yet. Statements about today's code come from working the tree at 6589b65d4.
title: Express each data-plane decision once - a variant is an explicit state machine, scope identity is a value object, facets are pillar compilers, the pipeline is split by reason to change, conformance composes, options and provenance share one schema, naming is a service, and failure translation uses codes
related:
  - ARCH-0152
  - ARCH-0151
  - ARCH-0084
  - ARCH-0103
  - DATA-0185
---

# ARCH-0153: Express each data-plane decision once

> **Status: accepted on 2026-12-08 as the direction for the data plane. Not implemented.**
> [ARCH-0152](ARCH-0152-data-kernel-one-binding-and-pillar-facets.md) owns the binding,
> descriptor and ambient decisions. This record is about the seams below and beside it: lifecycle,
> identity, application services, and the test and configuration surfaces that repeat them.

## Context

The adapter convergence (ARCH-0151) and the data spine work (ARCH-0152) repeatedly fixed the same
shapes in different files: a ready-set that was never invalidated, a shape mismatch that was not
kept, a scope identity spelled three ways, a capability asserted as a flag, a fake adapter that had
to reimplement a storage engine to participate in election, a retry decided by a paragraph of
message text. Each was a local fix. The pattern is one: **a decision is expressed downstream, as a
boolean, a virtual method, a string match or a duplicated helper, instead of as an owned type at
its source.**

This record makes the pattern the decision. It does not restate ARCH-0151's adapter rules or
ARCH-0152's binding rules; it applies the same discipline to eight remaining seams.

## Decision

### 1. A storage variant is an explicit state machine

The lifecycle is one owned state, not a set of side-channel booleans:

```csharp
public abstract record VariantState
{
    public sealed record Absent : VariantState;
    public sealed record Declared(ContainerName Container) : VariantState;
    public sealed record Validated(ContainerName Container, NativeShape Shape) : VariantState;
    public sealed record Provisioned(ContainerName Container, NativeShape Shape) : VariantState;
    public sealed record Ready(ContainerName Container, NativeShape Shape, VisibilityPath Visibility) : VariantState;
    public sealed record Blocked(AdapterReason Reason, string Correction) : VariantState;
}
```

One owner computes the next state or a corrective. The adapter node projects a state to health,
status and facts; no factory keeps its own ready set, mismatch reset or retry decision.

### 2. Scope identity is a value object

`ScopeIdentity` is issued once from the ordered scope dimensions and is the only form families
store, compare or hash. A family never re-derives, re-encodes or digests it.

### 3. A facet is a pillar compiler over a registry descriptor

`EntityDescriptor` is identity, the compiled member table, and a facet registry. A pillar's facet
compiles its own declarations and owns its rules; the descriptor knows no pillar's domain.

### 4. The vector pipeline splits by reason to change

`VectorOperationHost` (binding, space, operation context), `VectorSearchService` (orchestration),
`VectorWriteService` (ids, metadata, batching, outcomes) and `VectorProvisioner` (shape, visibility,
variant lifecycle), each an application service over ports.

### 5. Conformance composes; it does not inherit

A contract spec is a class over a fixture (`IVectorStoreFixture`); a suite is a list of specs. An
adapter supplies its fixture and may add proofs, but cannot override or weaken one.

### 6. Options and provenance share one declarative schema

Each adapter declares its keys once (name, type, default, bound, description); binding, validation
and the reported facts derive from it. No hand-written `AddSetting` list and no second key table.

### 7. Naming is a service and its capability a value object

`IStorageNaming` owns the naming capability and a memoized `Compose<TEntity>(partition)`. The
capability never needs an `IServiceProvider` to answer a static fact.

### 8. Failure translation is a code lookup, never message text

`FailureMap` is the only place a native code means something. An adapter reads codes through its
driver; an uncoded error is `Unknown`, not reinterpreted by matching a message.

## Enforcement summary

| Rule | Guard |
|---|---|
| One variant state owner | no adapter keeps a ready set or resets a shape; the state type is the only lifecycle input |
| One scope identity | the type is the only parameter families accept; `rg` finds no family-local hashing of scope |
| Facets compile their pillar | the descriptor has no pillar-specific fold or field |
| Pipeline split | each service has its own specs and no service reaches another's state |
| Conformance composes | a spec is sealed over the fixture; no virtual proof in the suite |
| One options schema | a key exists in one declaration; provenance is generated from it |
| Naming is a service | no `GetNamingCapability(IServiceProvider)` call site |
| Failure by code | no `Message.Contains` in an adapter's failure path |

## Consequences

**Positive.** Defect classes disappear by construction rather than by review; adapters shrink;
tests stop encoding adapter internals; a new adapter implements one schema, one store and one
fixture.

**Negative and risks.** The state machine and the pipeline split touch the hottest code in the
framework and must land behind the existing conformance suites. The options schema is a public
configuration surface change. The conformance composition rewrites every adapter suite once.

## Implementation order

1. Catalog on `IAdapterFactory`, delete the legacy adapter contract and `LegacyPath` (ARCH-0152 M4 tail).
2. `ScopeIdentity` value object.
3. Variant state machine.
4. Vector pipeline split (with 3).
5. Conformance composition.
6. Options/provenance schema.
7. Naming service.
8. Failure-code sweep.

Each is a bounded unit with its own proof. The whole-solution run stays in the final close.

## Alternatives considered

- **Keep adapting the current shape.** Rejected: every convergence card re-fixed the same classes.
- **Publish the internals instead of the contracts.** Rejected in ARCH-0152; here too, a flag or a
  virtual method is not a contract.
- **Rewrite the framework from scratch.** Rejected: the seams above are independently replaceable,
  and each has a conformance suite that makes a gradual rebuild honest.
