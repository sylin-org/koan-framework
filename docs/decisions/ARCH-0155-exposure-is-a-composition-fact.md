---
id: ARCH-0155
slug: exposure-is-a-composition-fact
domain: ARCH
status: Accepted
amended_by: ARCH-0157
date: 2026-12-09
title: What a host exposes, and under which gate, is a composition fact that can be diffed
related:
  - ARCH-0146
  - SEC-0020
  - SEC-0043
---

# ARCH-0155: What a host exposes, and under which gate, is a composition fact that can be diffed

## Context

An Entity with a controller and no `[Access]` is open to anonymous callers on every action,
including remove (SEC-0020). That is a deliberate default, and it is reported as one sentence in the
facts: the host's default decision. What a particular host exposes, route by route and tool by tool,
is recorded nowhere. A reviewer, or an agent that just generated a controller, has no artefact that
says "this change opened delete on `Order` to anyone".

The material exists at start. `IActionDescriptorCollectionProvider` lists every MVC action.
`McpEntityRegistry`, `McpCustomToolRegistry` and `McpAiWorkRegistry` list every tool.
`IAccessGateCache` holds each compiled gate. `KoanModule.ReportComposition` runs with the built
provider, before any start check, and its output already feeds the resolved lock file.

Two existing mechanisms are close and fall short:

- The checked-in `koan.lock.json` is written by the build. It never boots the host and cannot see a
  route.
- `RoutesDeclareAccess` enumerates actions at start and refuses one that declares nothing. It
  exempts any assembly stamped with `KoanModuleIdentity`. The build targets stamp every project that
  references Koan, so the check exempts the application it exists to inspect.

**The business sentence:** the set of things my application lets a stranger do is written down, and
a change to it shows up in review.

## Decision

1. **Exposure is a section of the composition.** `KoanCompositionBuilder` gains `AddExposure`. Each
   entry records the surface (`http`, `mcp`, `sse`), the address (route template and method, or tool
   name), the Entity and action it projects, and the effective gate in the form
   `AccessGateEvaluator.Describe` already produces, with `open` stated as `open`.

2. **The owners report it.** `Koan.Web` reports every controller action; `Koan.Mcp` reports every
   tool from its three registries; `Koan.Web.Sse` reports its streams. Each reports from
   `ReportComposition`. No new discovery is added.

3. **It appears in the facts and in the resolved lock.** `/.well-known/Koan/facts`, `koan://facts`
   and `obj/koan.lock.resolved.json` carry the section. `KoanLockfile` moves to schema 3.

4. **A project that wants review-by-diff checks the section in.** `koan.exposure.json` beside
   `koan.lock.json` is written from the resolved composition by an explicit step: a test-host
   helper (`host.Exposure()`) whose result a spec asserts against the file and can rewrite on demand.
   When the file is present, boot compares it and reports drift as a fact, as it does for the lock.
   The framework does not boot an application during build.

5. **An open remove is announced.** A host whose exposure contains an anonymous remove or
   delete-by-query on an Entity reports it once at start as a notice naming each one, in every
   posture. In Production posture it is a `KoanMagic` with consent (`Koan:Web:Authorization:
   AllowOpenRemove`). SEC-0020's default is unchanged; what changes is that the consequence is
   visible and, in Production, chosen.

6. **`RoutesDeclareAccess` tells framework from application by composition, not by stamp.** The
   application is the entry assembly, as the lock builder already defines it; a module is an
   assembly that contributes an active `KoanModule` descriptor and is not the entry assembly. The
   `KoanModuleIdentity` metadata is not consulted for this.

## Consequences

- **Positive:** the default-open posture stays cheap for the first hour and becomes legible at the
  first review. A generated controller produces a line in a diff.
- **Positive:** the conformance kit of SEC-0043 has its enumeration for free: it walks this section.
- **Negative:** reading the MCP registries inside `ReportComposition` builds them earlier than they
  build today. That ordering is not covered by a spec and must be before this lands.
- **Breaking:** lock schema 3. A Production host with an open remove refuses to start without the
  consent key. Samples that are open by design set it and say why.
- **Risk:** an application that defines its own `KoanModule` is still the entry assembly and is
  still inspected. An application split across several assemblies, each with a module, would have
  its non-entry assemblies exempt. Recorded; the fix is to treat assemblies the application
  project references by project, not by package, as application. Needs the manifest to carry that.

## Coalescence

- **Owner:** `Koan.Core/Composition` for the section; each projection's module for its entries.
- **Closest pattern:** `AddEntity` / `AddCapability`, the two builder calls that already flow into
  lock sections.
- **Absorbs:** the enumeration half of `RouteAccessStartCheck` and `McpToolStartCheck`.

## References

- ARCH-0146 (the start check amended in point 6); SEC-0020 (the default kept in point 5).
