---
id: SEC-0043
slug: a-projection-is-admitted-by-the-entity-gate
domain: Security
status: Accepted
date: 2026-12-09
title: A projection reaches entity data through one admission, issued by the entity gate
related:
  - SEC-0004
  - SEC-0013
  - SEC-0020
  - SEC-0039
  - SEC-0042
  - ARCH-0141
  - ARCH-0146
---

# SEC-0043: A projection reaches entity data through one admission, issued by the entity gate

## Context

`EntityEndpointService<T>` is the one place where an entity operation is judged: the coarse gate
(`EntityAuthorization.Decide`), the row bounds (`IEntityHookPipeline<T>.BuildOptions`, which carries
`EntityAccess<T>.Constrain`), field admission, hooks and the mutation audit. A projection that calls
it inherits all of that.

Several projections do not call it. They read or write through `Data<T>`, a search provider, a
change hub or a runtime of their own, and each rebuilds the ladder by hand: the Search action, MCP
domain verbs and MCP search, the SSE change stream, `AnalyticsAccessGuard`, the relationship
expander, the audit controller, the Canon intake routes and the media sources. SEC-0042 brought five
of them to parity by repeating the ladder in each place. The copies have since drifted in the ways
copies do: one applies row bounds without the coarse gate, one applies neither, one applies the
gate for the root type and not for the types it expands into.

The defect is the shape, not any one copy. There is no value a projection must hold in order to
touch entity data, so nothing distinguishes a projection that was judged from one that was not.

**The business sentence:** declare access once on the Entity, and every way the framework serves
that Entity answers to it, including the ways added next year.

## Decision

1. **One admission.** `Koan.Web` exposes a single entry, `IEntityGate.Admit<TEntity>(principal,
   action, ct)`. It returns a refusal (ARCH-0143 shape) or an `Admitted<TEntity>`. `Admitted<TEntity>`
   has no public constructor; only the gate issues it. It carries the caller, the action, the
   compiled row filter for that action, the stamps, and the field projection.

2. **Data verbs hang off the admission.** `Admitted<TEntity>` offers the reads and writes a
   projection needs (`Get`, `Query`, `Count`, `Search`, `Upsert`, `Remove`, `Observe` for change
   streams), each already folded with the row filter and field projection. A projection never
   composes a filter with a constraint itself.

3. **`EntityEndpointService<T>` is the first consumer**, not a parallel path. Its private `Gate`
   and its row-bound helpers move behind `Admit`. The update, patch and upsert paths take the read
   constraint as a floor, as delete already does (this closes the SEC-0013 follow-up).

4. **Every framework projection moves onto it and its copy is deleted.** In order of exposure:
   Canon intake, the relationship expander (one admission per related type; a refusal is a walled
   edge), Search and its snippets, the audit controller, the SSE change stream (which also re-admits
   on a bounded interval instead of once at connect), MCP domain verbs and MCP search, Analytics.
   `AnalyticsAccessGuard` and the hand-built `EntityRequestContext` sites are removed.

5. **A domain verb's or transition rule's own `[Access]` narrows the entity gate; it does not
   replace it.** The admission is for the entity action; the verb's declaration is evaluated in
   addition. The same holds across inheritance: a derived Entity's `[Access]` composes with its
   base's, and an action neither names stays as the base declared it.

6. **A controller's `[Authorize]` on an entity controller is lowered into the entity gate or
   refused at start**, as `McpCustomToolRegistry` already refuses it on a custom tool. A gate that
   one projection honours and another cannot see is not a gate.

7. **Storage is not an entity projection.** A route that serves stored objects serves them through
   the admission of the Entity that owns the reference. A route with no owning Entity addresses only
   the container the module declares for that purpose and never a caller-named container.

`Data<T>` and the Entity statics stay public and unjudged. They are the application's language, and
in-process code is trusted. This decision governs what the framework projects, not what an
application may write.

**Note, 2026-12-09, on the owner's ruling (media by entity reference).** Media delivery is a capability
surface: a media id in gives content out, bounded by the tenant and partition the request runs in,
which the ambient request context already supplies. The one exception is a media Entity that declares
a read restriction, meaning an `[Access]` read gate that is not open to anyone or an
`EntityAccess<T>` read constraint. For such an Entity every route that serves its bytes, metadata,
derivations or cached derivations admits the caller through `IEntityGate` for a read of that row. A
refusal and an absent row answer as an unknown id, so existence is not revealed, and the response
carries a private `Cache-Control` so a shared cache never stores it. An Entity with no such
declaration is served as before and makes no gate call. `/media/ref` stays bounded by the single
container the host declares for media (point 7), since it has no owning Entity.

## Consequences

- **Positive:** one owner for the ladder. A new projection has one short way to reach data, and it
  is the judged one. Parity stops being something each surface maintains.
- **Positive:** the conformance proof becomes enumerable. One kit boots a host with a deny-all
  Entity, walks every route in `IActionDescriptorCollectionProvider` and every tool in the three MCP
  registries, and asserts each is refused. It asserts behaviour on the running host; it reads no
  source.
- **Negative:** `EntityRequestContext` and its builder lose their public construction path.
  Fifteen files build one today.
- **Risk:** the hold is by convenience and by the kit, not by the compiler. A framework projection
  can still call `Data<T>` directly. The kit is what catches it; that is accepted because removing
  the Entity statics from framework code is not available.
- **Breaking:** an application that relied on a derived Entity's `[Access]` replacing its base's, or
  on a verb's `[Access]` widening the entity gate, is narrowed. Koan is not announced; no
  compatibility shim is kept.

## Coalescence

- **Owner:** `Koan.Web` (`Authorization/`), beside `EntityAuthorization` and `AccessGateCache`.
- **Absorbs:** `EntityEndpointService.Gate` and `DeleteBound`; `AnalyticsAccessGuard`; the ladders
  in `EntityController.Search`, `EndpointToolExecutor`, `StreamChangesEndpointContributor`,
  `GovernedRelationshipExpander`.
- **Deletes:** public `EntityRequestContext` construction; hand-written `Decide` + `BuildOptions` +
  `Constrain` sequences outside the gate.
- **Open design point:** the admission is issued in `Koan.Web`, and `Koan.Canon.Web`,
  `Koan.Media.Web`, `Koan.Data.Analytics.Web`, `Koan.Mcp` and `Koan.Web.Sse` already reference it.
  A projection in an assembly that does not reference `Koan.Web` has not been found; if one exists,
  the contract moves to an abstractions assembly.

## References

- SEC-0042 (the per-surface parity this decision replaces with one owner).
- SEC-0044 (what a wire write may bind), which the Canon and state-transition cases also need.
