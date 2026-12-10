---
id: SEC-0046
slug: framework-and-exempt-entities-are-closed-until-declared
domain: Security
status: Accepted
date: 2026-12-10
title: Framework and tenant-exempt Entities are closed until access is declared, and owner needs its realization
related:
  - SEC-0004
  - SEC-0005
  - SEC-0043
  - ARCH-0100
  - ARCH-0155
  - DATA-0183
---

# SEC-0046: Framework and tenant-exempt Entities are closed until access is declared, and owner needs its realization

## Context

Every projection of an Entity (REST, MCP, the SSE change stream, analytics, audit, media and the exposure facts) reads
the same compiled gate: `IAccessGateCache.GetOrCompile`, then `IEntityGate.Admit` (SEC-0043). `AccessGateCache.Compile`
decides it. Its last rung was `AccessGate.Open`: an Entity that declares nothing is served to anyone who reaches a route
or tool for it. That is the right default for an application's own Entity, which the application chose to expose.

Two kinds of Entity were never the application's choice.

1. **Framework Entities** (`[FrameworkEntity]`, DATA-0183): identities, sessions, roles, OAuth clients and refresh
   tokens, agent grants, job ledgers, outbox rows, audit trails. A Koan package owns them as infrastructure.
2. **Tenant-exempt Entities** (`IAmbientExempt`, ARCH-0100): rows no tenant boundary narrows, so one tenant's caller
   who reaches them reads every tenant's.

Once any of these became reachable, by a generic `[RestEntity]`, a terse `[McpEntity]`, a `[StreamChanges]` stream, an
analytics or media route, or an application controller written in haste, it was open. `AgentGrant` is framework and not
exempt, so the exemption alone would not cover it. A controller's bare `[Authorize]` (lowered as "authenticated" by
SEC-0043) admitted every signed-in caller of every tenant.

Separately, an `[Access]` term `owner` with no `EntityAccess<T>` realization has no Owner predicate to bind. The gate
degraded it to "authenticated" and the per-row projection advertised `write` and `remove` on every row to every signed-in
caller. A boot warning said so; nothing stopped it.

**The business sentence:** what Koan stores for itself is not served until the application says who may reach it, and
`owner` means a row's owner or the host does not start.

## Decision

1. **The one compile closes them.** `AccessGateCache.Compile(Type)` compiles `AccessGate.Closed` for an Entity that is
   `IAmbientExempt` (inherited) or carries `[FrameworkEntity]` on itself or any base type, and has no `EntityAccess<T>`
   realization, no entity-level `[Access]` and no entity-level floor attribute. A controller's bare `[Authorize]` does not
   count as a declaration for these Entities. Every reader already goes through this compile, so nothing is checked at
   the registration seams.
2. **Closed is a gate, not an absence.** `ActionGate.Closed` holds one `AccessBag.Never`, a bag with no condition, which
   the evaluator never lets allow. `AccessGate.Closed` maps read, write and remove to it, and `AccessGate.Otherwise` makes
   any action no entry names closed as well. The evaluator forbids it with a reason that names the way to open it;
   `AccessGateEvaluator.Describe` states it as `closed` (`ExposureGate.Closed`), so the exposure facts and the lock file say
   so; `EntityFloorAuthorizationProvider` does not consult `AgentGrant`s for it, and re-evaluation could not satisfy it in
   any case.
3. **An application opens one by writing its realization.** `EntityAccess<T>` is the existing mechanism. A realization
   with no gate overrides opens the Entity; one with gates declares exactly those.
4. **`owner` needs a realization.** `AccessGateRegistrar.Validate(EntityAccessRegistry)` refuses the host when a concrete
   Entity's `[Access]`, declared or inherited, names `owner` and the registry holds no realization for it. The refusal
   joins the aggregated boot exception and names the Entity, the Owner override to write, and the alternative (a role,
   scope or claim). With the declaration refused, the per-row projection's fallback for a missing realization, which
   advertised `write` and `remove` on all rows, can no longer be reached.

The partition refusal for a terse `[McpEntity]` named in the same assessment (a caller's `set` on a tool no entity
controller realizes) was already deny-by-default at one owner, `McpPartitions.Refusal`, read by both MCP entry points;
this record changes nothing there.

## Consequences

- **Positive:** a framework or exempt Entity cannot become a public, cross-tenant surface by a reference or an attribute.
  The facts state `closed` for every route and tool that projects one, so a review sees it.
- **Positive:** `owner` cannot silently mean "any signed-in caller".
- **Breaking:** a route, tool, stream or analytics question over a framework or exempt Entity answers 403 (MCP refuses the
  tool) until access is declared, for every caller, including an administrator and an agent holding a grant. An
  application that served one adds an `EntityAccess<T>` for it:

  ```csharp
  public sealed class JobRecordAccess : EntityAccess<JobRecord>
  {
      protected override ActionGate ReadGate => Gate.Is("operator");
  }
  ```

  An application's own Entity that implements `IAmbientExempt` is closed the same way and opens the same way.
- **Breaking:** a host whose Entity declares `[Access(... "owner" ...)]` without a realization stops at start. Add the
  realization with an Owner predicate, or replace `owner` with a role, scope or claim.
- **Unchanged:** an application Entity that is neither framework nor exempt keeps allow-by-default and the host's
  `DefaultDecision`. A realization that exists but declares no Owner predicate still degrades `owner` to
  "authenticated" at the gate and narrows rows through its `Constrain`.

## Rejected

- **Refusing at each registration seam** (REST, MCP, SSE, analytics, audit, media). It repeats one rule at every consumer,
  and a seam added later skips it. The compile every seam already reads is the one owner.
- **Treating a controller's `[Authorize]` as a declaration.** It admits every signed-in caller of every tenant to rows no
  tenant boundary narrows, which is the exposure this record closes.
- **A snapshot spec of the exempt set.** Holding the rule by listing its members is governance; the rule is held by the
  compile, and one `AddKoan()` spec proves the exposure reads `closed`. An unsealed exempt class stays exempt by
  inheritance, and the compile walks the base chain for `[FrameworkEntity]`, so a subclass of either is closed too.
- **Reading `EntityPolicy.IsFramework` from the descriptor.** It is the type's own declaration (the storage shield is not
  inherited, DATA-0183), so a subclass of an unsealed framework Entity would compile open, and a descriptor the data layer
  refuses to build (`EntityDescriptor.TryFor` answers false) would turn a framework Entity open. The compile reads the type.
- **Keeping the owner warning.** A warning the host starts past leaves every row writable by every signed-in caller.

## References

- SEC-0004 (gate, constrain, project); SEC-0005 (agent grants); SEC-0043 (one admission); ARCH-0100 (`IAmbientExempt`);
  ARCH-0155 (exposure facts); DATA-0183 (`[FrameworkEntity]`).
