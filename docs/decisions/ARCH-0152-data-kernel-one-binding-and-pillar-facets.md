---
id: ARCH-0152
slug: data-kernel-one-binding-and-pillar-facets
type: ARCHITECTURE
domain: architecture
audience: [developers, architects, ai-agents]
status: Implemented
date: 2026-12-07
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-09
  status: reviewed
  scope: decision record of the 2026-12-07 architecture review; implemented in ARCH-0151 phase 5 (cards M1 to M5 of the data-spine plan), section 2 amended to facets by concern and section 3 reduced (card M3)
title: The data kernel hosts every family through one binding and operation contract; an Entity descriptor is a set of pillar facets; one ambient frame ends at the operation entry
related:
  - ARCH-0151
  - ARCH-0103
  - ARCH-0084
  - ARCH-0135
  - DATA-0185
---

# ARCH-0152: The data kernel hosts every family through one binding and operation contract; an Entity descriptor is a set of pillar facets; one ambient frame ends at the operation entry

> **Status: accepted on 2026-12-07 as the direction for the data spine. Not implemented.**
> [ARCH-0151](ARCH-0151-adapter-layers-publish-tools-and-specs.md) converged every adapter family
> onto one store contract. This record is about the layer above the adapters: the machinery that
> hosts a family, describes an Entity, and carries an operation. It does not reopen ARCH-0151's
> adapter decisions.

## Context

The vector phase of ARCH-0151 (`V1`-`V16`, closed 2026-12-07) ended with every vector store on
`IVectorStore<TKey>` and one conformance class. It also exposed three structural problems that no
adapter card could fix:

1. **A pillar hosts itself by reaching into the kernel.** `Koan.Data.Vector` uses `SourceBindings`,
   `SourceBinding`, its `Lease`, `StorageVariants` and `DataOperationContext`, all internal to
   `Koan.Data.Core`. The only reason it compiles is
   `[assembly: InternalsVisibleTo("Koan.Data.Vector")]`. The vector service even constructs Core's
   own binding (`new SourceBinding(...)`) inside the family callback that Core hands its internals
   to. `R69` records it; removing the grant breaks 14 sites.
2. **`EntityDescriptor` is one object for every pillar.** Identity, mapping, vector adapter, search
   fields, embedding metadata, web exposure, classification and MCP shape are compiled together. A
   pillar that needs one facet depends on all of them, so a vector change can perturb web or AI and
   every consumer reads the monolith.
3. **The framework has two ambient frames.** `EntityContext` is the product's grammar; below it,
   `CurrentDataOperation` / `LegacyStoreAmbient` is a second frame that exists because the first is
   not sufficient once a store has to know its variants. Every bridge row in ARCH-0151's register
   traces back to it.

The principles the code already follows where it is good: one owner per decision, capability by
implemented interface, limits as immutable profile data, break-and-rebuild with no `[Obsolete]`
shims, and inheritance instead of opt-in conformance.

## Decision

### 1. The data kernel hosts every family through one published contract

`Koan.Data.Core` owns binding creation, leasing, variant resolution and operation capture for every
family. A family (record, vector, cache, storage, communication) contributes a store factory, a
naming capability and a family slot; it does not construct the kernel's objects.

The published language, implemented by internal Core types:

```csharp
public interface IBindingSource
{
    ValueTask<IBindingLease> RentFamily(string family, Type entityType, string routeKey,
        FamilyFactory create, CancellationToken ct = default);
}

public interface IBindingLease : IAsyncDisposable
{
    IBindingContext Binding { get; }
}

public interface IBindingContext : IDataStoreBinding   // the existing public base
{
    bool IgnoreAmbientPartition { get; }
    StorageLocation ResolveVariant(string? partition, IReadOnlyList<string> containerParticles);
    AdapterNode VariantNode(ContainerName container);
}

public interface IDataOperationContext
{
    DataScopeBinding Bound { get; }
    string? Partition { get; }
    ReadScopeInput ReadScope(EntityDescriptor entity);
}

public readonly record struct StorageLocation(ContainerName Container, AdapterNode? Node);

public delegate FamilyAttachment FamilyFactory(IBindingContext context);
public readonly record struct FamilyAttachment(object Slot, IDataTargetLifecycle? Lifecycle = null,
    Func<ValueTask>? Release = null);
```

`SourceBindings`, `SourceBinding`, `Lease`, `StorageVariants`, `StorageVariant` and
`DataOperationContext` stay internal. `Koan.Data.Core` grants no `InternalsVisibleTo` to a pillar
assembly. A pillar may read the contracts and return its own slot; it may not name the kernel's
implementation types.

### 2. An Entity descriptor is a set of pillar facets

`EntityDescriptor` keeps only identity and the facet registry. Each pillar owns and compiles its
facet: data/mapping, vector, search, AI, web, MCP, classification. A pillar asks for the facet it
needs; no pillar reads another pillar's facet fields.

Facets are immutable values compiled once per Entity type and cached by the descriptor. A facet that
is absent is absent by type, not by a null field or a boolean flag.

### 3. One ambient frame, at the entry

`EntityContext` remains the application grammar. The facade captures it once at the entry into an
immutable operation plan (effect, source, scope, partition, filter, clock, variants). Everything
below the entry - record stores, vector pipelines, adapters, contributors - receives that plan as an
argument. No second ambient frame exists, and the store never reads a static for the operation it is
in.

### 4. Three rules about what a type may say

- **A capability is an interface the type implements.** No `Supports*` boolean, no capability
  registry, no `Describe(ICapabilities)` projection.
- **A limit is immutable profile data.** `VectorProfile`, `StoreProfile`, `AdapterProfile`.
- **A policy is a host decision.** Access, storage lifecycle, consent and environment posture are
  read from the operation plan, never inferred by an adapter.

An interface member has a required implementation. A default that throws "not supported" is a
claimed capability that lies; the capability is a separate interface instead.

## Enforcement summary

A rule is held by a shape, and every guard is mechanical:

| Rule | Guard |
|---|---|
| No pillar `IVT` from Core | an architecture spec reflecting over `Koan.Data.Core`'s assembly attributes |
| A pillar depends on ports, not implementations | the ports are public and the implementations are `internal`; the compiler is the guard |
| One ambient frame | no `CurrentDataOperation` reader remains; the type is deleted in the last slice |
| A capability is an interface | conformance asserts behavior; no `*Caps` type exists to assert against |
| Descriptors are per-pillar facets | the mapping compiler and each pillar consume only their facet type |
| Adapters derive the family conformance | inheritance, as in ARCH-0151 |

No structural guard spec that only checks adoption by scanning source, and no fleet check for a
missing spec: both were rejected in ARCH-0151 and stay rejected.

## Failure boundary

A binding that cannot resolve its route or variants fails as the node does, with the adapter's
corrective reason. A family that returns no slot is a composition error, not a runtime fallback. An
operation outside its plan's access fails before the store is called. A missing facet is a
compile-time gap for the pillar that asks for it, never a silent default.

## Consequences

**Positive.**

- A pillar is a domain module again: it depends on a published contract, not on the kernel's
  internals. External contributors get the same language without the mechanics.
- The bridge class of defects disappears by construction rather than by ledger discipline.
- A descriptor change stops being a cross-pillar risk.
- One operation frame removes the "which ambient am I reading" class of bugs recorded in
  `docs/MEMORY.md`.

**Negative and risks.**

- A real public contract surface must be designed and documented; each port needs a reason to
  exist and a consumer today.
- The inversion touches the binding lease and disposal path, the most subtle part of the data host.
  It needs the existing lease specs as acceptance tests, not new ones written after the fact.
- Splitting the descriptor touches every pillar's compile path; the mapping compiler, the registry
  generator and the AOT trim roots must move together.
- Removing the second ambient touches every store constructor and every contributor; it is the
  largest slice and must come last.

## Implementation order

The detailed plan is [docs/initiatives/data-spine/PLAN.md](../initiatives/data-spine/PLAN.md). In
summary:

1. **M0 - Freeze and measure.** Inventory every use of Core internals from pillar assemblies, every
   descriptor field by consumer, and every reader of the second ambient. Record counts in the plan.
2. **M1 - Binding contracts and inversion (R69a/R69b).** Ports, `RentFamily` inversion, vector
   adoption, grant deleted, architecture guard. Proof: full `Koan.Tests.Data.Core`, `Tenancy`,
   `Axes`, vector matrix `11/11`, docker-free forge.
3. **M2 - Descriptor identity and facets.** Introduce the facet contract and the registry, move one
   pillar facet at a time (vector first, because it is the freshest), keep the monolith as an
   internal implementation until the last facet moves, then delete it.
4. **M3 - Operation plan at the entry.** Introduce the immutable plan, make stores and
   contributors take it explicitly, migrate families one at a time.
5. **M4 - Delete the second ambient.** Remove `CurrentDataOperation`, `LegacyStoreAmbient` and
   `LegacyPath` with zero callers.
6. **M5 - Close.** Re-measure the ARCH-0151 baseline, update adapter-authoring docs, mark
   ARCH-0151 and this record implemented, archive both initiatives.

Each milestone is a bounded unit with its own commit and proof; no milestone starts before the
previous one is green. Break-and-rebuild applies: no forwarding type, no `[Obsolete]`, no dual path.

## Alternatives considered

- **Make the three types public.** Smallest diff, but it freezes the mechanics as API and invites
  every future adapter to couple to them. Rejected: the contract is the language, not the classes.
- **Keep `IVT` and govern it with review.** Rejected: a governance exception where a structural fix
  exists is exactly the kind of moving part this record removes.
- **Give each pillar its own host.** Rejected: that is today's state and the source of the parallel
  naming, variant and operation machinery.
- **Keep `EntityDescriptor` whole and add a facade per pillar.** Rejected: the monolith stays, and a
  facade over a god object is still a god object.
- **Keep the second ambient for compatibility.** Rejected: it is the root of the bridge register,
  and the record is explicitly break-and-rebuild.

## Evidence

- ARCH-0151 vector close (`V16`, 2026-12-07): `forge-verify -All -Plane vector` 11/11 green,
  45 conformance methods each; `R69` remains the one open register row.
- `src/Koan.Data.Core/AssemblyInfo.cs` grants `InternalsVisibleTo` to `Koan.Data.Vector`.
- `src/Koan.Data.Vector/VectorService.cs` constructs `SourceBinding` inside `RentFamily`'s callback.
- `src/Koan.Data.Core/Pipeline/DataOperationContext.cs` documents the second frame and its readers.

## Amendment (2026-12-09): implemented; facets by concern

Adapter convergence phase 5 closed this record. The status moves from Accepted to Implemented. Where the build differs
from the text, with the owner's decision `O2` (2026-12-08):

- **Section 2 reads "facets by concern", with pillars as consumers.** The descriptor is identity, a member table and a
  facet registry. Three of the four facets (policy, search, storage) live in `Koan.Data.Core` because they compile from
  the member table, which the descriptor builds before any facet exists; a member facet would have to exist before the
  descriptor knows its members. A pillar reads the facet it needs and no other pillar's fields. See
  `docs/initiatives/data-spine/PLAN.md` M2b and M2c.
- **Section 3 is delivered in reduced form (card `M3`).** No operation plan type was added: the operation context
  already reaches every store call through `PrimitivePath`. The five ambient reads below the entry are gone, and a store
  binds a counterpart target from the container it is given. 67 reads of `EntityContext.Current` remain, all at an
  entry; the ones a plan at the entry would fold are register rows `R90` and `R91`.
- **Section 1** is built as `IBindingSource`, `IBindingLease`, `IBindingContext` and `IDataOperationContext` over
  `SourceBindings`; the legacy repository path, `IDataAdapterFactory` and `IRecordStoreFactory` are deleted (`Z1`).
- The read executor, one `ReadPlan` and the read window (phase 5, `RW1` to `RW7`) follow from sections 1 and 3 and
  are recorded in `docs/initiatives/data-spine/READ-WINDOW.md`.
