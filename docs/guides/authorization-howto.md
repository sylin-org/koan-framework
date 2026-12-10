---
type: GUIDE
domain: security
audience: [developers, architects]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: front matter added; links to SEC-0002 and SEC-0004 resolve
---

# Authorization How-To

Koan answers one question — *may this subject perform this action on this resource?* — through a single
seam, `IAuthorize`, backed by a capability-graded ladder of providers ([SEC-0002](../decisions/SEC-0002-unified-authorization-model.md)). On top of that seam, **entity surfaces** are authorized with the developer-facing **gate · constrain · project** model ([SEC-0004](../decisions/SEC-0004-capability-authorization-gate-constrain-project.md)) — start there for everyday entity authz; drop to the raw seam (below) for custom actions, capability gates, or a PDP/ReBAC provider.

> Decision records: [SEC-0004 — capability authorization (gate · constrain · project)](../decisions/SEC-0004-capability-authorization-gate-constrain-project.md) · [SEC-0002 — unified authorization seam](../decisions/SEC-0002-unified-authorization-model.md).
> For sign-in / identity, see [authentication-setup.md](./authentication-setup.md).

## Entity surfaces: gate · constrain · project (SEC-0004)

The everyday path. One model authorizes an `Entity` identically on REST **and** MCP, composable from nothing up — mark the entity and it just works; add a layer only when you need it.

| You write | You get |
|---|---|
| nothing | open (allow-by-default) — "just works"; a `[FrameworkEntity]` or `IAmbientExempt` entity is closed instead until an `EntityAccess<T>` declares it ([SEC-0046](../decisions/SEC-0046-framework-and-exempt-entities-are-closed-until-declared.md)) |
| `[Access(...)]` on the entity | a coarse per-action RBAC **gate** |
| an `EntityAccess<T>` realization (`Owner` + `Constrain`) | fine-grained, resource-aware **rows** (+ create-stamp, mass-delete bound) |

**Gate** — *who may touch this entity at all, per action.* A token bag per action; allow-by-default (an unspecified action is open). `[Authorize]` / `[AllowAnonymous]` / `[RequireScope]` are the declarative form of the same thing: they lower into this gate, so one model enforces whichever you write. On an entity, `[Authorize]` lowers roles and the `Policy = "scope:<scope>"` convention; any other named policy, or `AuthenticationSchemes`, is refused at boot rather than weakened to "authenticated" (SEC-0012).

```csharp
using Koan.Data.Core.Model;    // Entity
using Koan.Web.Authorization;  // Access attribute

// read open, write needs sign-in, remove needs the admin role. Tokens: anyone | authenticated | is:role |
// has:scope:x | has:role:y | has:claim:t=v | owner — comma-separates as OR; the row layer stays typed.
[Access(read: "anyone", write: "authenticated", remove: "is:admin")]
public class Ledger : Entity { public string Entry { get; set; } = ""; }
```

An access declaration on a base type and one on the type deriving from it both hold, per action, whether either is `[Access]` or floor sugar: strictest wins, so a derived `[Access]` or `[AllowAnonymous]` never opens what its base's `[Access]` or `[Authorize]` closed. Precedence between `[Access]` and the floor sugar, and `[AllowAnonymous]` over `[Authorize]`, applies only within the one type that declares both. An Entity family has one gate, its root's; a variant that declares `[Access]`, `[Authorize]`, `[AllowAnonymous]` or `[RequireScope]` of its own stops the host at boot. A variant that needs a stricter coarse gate states it in an `EntityAccess<TVariant>` realization ([SEC-0047](../decisions/SEC-0047-access-metadata-is-inherited-strictest-wins.md)).

**Constrain** — *which rows, per action* (the query transform: the rule that authorizes one row IS the filter that scopes the collection). Declare `Owner` once; the same `Constrain` filters the list, 404s an out-of-scope fetch, bounds a mass delete, and **stamps** the owner on create (server-truth — a forged owner id cannot escalate).

```csharp
using Koan.Web.Authorization;   // EntityAccess<T>, AccessAction - the usings every snippet below assumes

public class MemoAccess : EntityAccess<Memo>
{
    protected override Expression<Func<Memo, bool>>? Owner => m => m.OwnerId == CurrentUserId   // CurrentUserId is inherited from EntityAccess<T> - no need to declare it;

    public override IAccessFilter<Memo> Constrain(IAccessFilter<Memo> q, AccessAction action) => action switch
    {
        AccessAction.Create => q.Stamp(m => m.OwnerId, CurrentUserId),                  // no row yet → stamp
        AccessAction.Update => q.Where(Owner!).Stamp(m => m.OwnerId, CurrentUserId),    // own rows; freeze owner
        _ => q.Where(Owner!),                                                           // read/delete: own rows
    };
}
```

**Project** — *what you may actually do, per item* (the honesty counterweight to the open default). Every response advertises the realized `can:[...]` verbs: a single item → the `Koan-Access: read, write` header; a collection → an opt-in `{ items, access: { "<id>": { can: [...] } } }` sidecar (`?access=true`); MCP → per-item `can` in the tool metadata, **default-on**. The per-row `can` is free — gate-result-per-verb ∩ whether the row satisfies that verb's `Constrain`.

### Cross-surface parity (`SEC-0042`)

Declaring `[Access]` and `EntityAccess<T>` once governs every Koan surface, not just standard REST CRUD ([SEC-0042](../decisions/SEC-0042-cross-surface-entity-access-parity-across-mcp-analytics-vector-and-sse.md)):

- **MCP domain verbs (`[Mcp]` instance methods):** `EndpointToolExecutor` evaluates `EntityAccess<T>` `Read` and `Update`/`Delete` constraints before loading the target row or invoking the method.
- **Analytics (`AnalyticsController<T>`, `AnalyticsCatalogController`):** enforces `EntityAuthorization.Decide` and folds `EntityAccess<T>` read filters into `AnalyticsAskOptions.Filter` (bypassing shared materialized projections whenever a caller-scoped filter is active).
- **Vector / Semantic Search:** pushes pushable `EntityAccess<T>` filters into `VectorSearchRequest.Filter` *before* Top-K ranking (over-fetching when residual CLR predicates remain) so other owners' vectors cannot starve the caller's results.
- **SSE change streams (`[StreamChanges]`):** captures visible prior snapshots before physical single, multi, and batch deletes and folds `WebContext.CurrentReadFilter` alongside `EntityAccess<T>`.
- **`[Declared]` `[Writes(...)]` inputs:** `FieldAccessMvcOptions.Input` checks `DemandWritePath` only on the declared writable members so non-admin callers can submit narrow payloads on entities that also declare admin-gated properties.

### Field sensitivity and `WirePolicy` (`[Privileged]`, `[Secret]`)

Root property-level sensitivity on the entity itself ([SEC-0041](../decisions/SEC-0041-privileged-field-policy-hierarchy-and-wire-redaction.md)):

| Attribute | Encrypted at rest? | REST `WirePolicy` | MCP · SSE · AI · Vector · Canon |
|---|---|---|---|
| `[Privileged]` | No (plaintext, SQL-indexable) | `Authorized` (governed by endpoint + property `[Access]`) | Stripped / excluded (unless `[AllowClassifiedAi]` for AI) |
| `[Pii]` / `[Phi]` / `[Pci]` | Yes (AES-256-GCM) | `Authorized` (governed by endpoint + property `[Access]`) | Stripped / excluded (unless `[AllowClassifiedAi]` for AI) |
| `[Secret]` | Yes (AES-256-GCM) | `WriteOnly` (accepted on input, **never** echoed on REST output, filter, sort, or JSON Patch `copy`/`move`/`test`) | Unconditionally excluded |

An override keeps every declaration of the property it overrides, and a restated one never loosens it: the strictest sensitivity and `WirePolicy` across the chain apply (SEC-0047). A member that hides (`new`) a sensitive base member of the same name keeps that member's sensitivity too.

The rest of this guide is the **seam beneath** the entity model — use it for custom (non-entity) actions, the generic capability gates, and adding your own provider rung.

## The model in one picture

```
[RequireCapability] / [Authorize] / IAuthorize.Authorize(...)   ← requirement sources (the WHAT)
                              │
                          IAuthorize  ← the one decision seam (subject defaults to WorkloadIdentity.Current)
                              │  runs providers in Order; first non-null wins; else AuthorizeOptions.DefaultDecision
        ┌─────────────────────┼───────────────────────────────┐
  RbacAuthorizationProvider   PolicyAuthorizationProvider       (your) PDP / ReBAC provider
   (Order 0, role floor)      (Order 100, named policies via    (Order 200+, opt-in)
                               ASP.NET IAuthorizationService)
```

The decision is always an `AuthorizeDecision`: `Allow` · `Forbid(reason)` · `Challenge`.

## Where the seam comes from

Referencing `Koan.Web` registers `IAuthorize` and the entity-floor rung, so `[Authorize]`, `[Access]`, and
`EntityAccess<T>` are enforced from the ordinary `AddKoan()` bootstrap. With no rung granting or denying,
the ladder falls through to `AuthorizeOptions.DefaultDecision` — `Allow`, the open default the `Project`
half above is the counterweight to.

The open default is the product stance ([SEC-0020](../decisions/SEC-0020-the-open-default-is-the-product-stance.md)):
a bare entity and controller expose every verb, including `DELETE /all`. Close what you mean to close with `[Access(remove: ...)]`
(per action), an `EntityAccess<T>` (per row), `[Mcp(AllowMutations = false)]` (MCP mutations) or
`Koan:Web:Authorization:DefaultDecision=Forbid` (the whole host). The posture a host resolves to is the runtime fact
`koan.web.authorization.default` at `/.well-known/Koan/facts`.

Referencing `Koan.Web.Extensions` adds the RBAC and named-policy rungs on top. Call this where the application has
policy to state:

```csharp
services.AddKoanAuthorization(configureCapabilities: caps => { /* mapped below */ });
```

`AddCapabilityAuthorization(...)` states the same options, so the capability controllers enforce whichever of the two
declared the policy.

## Capability gates (audit)

Explicit audit controllers (`EntityAuditController<T>`) are gated with `[RequireCapability]`, which routes through `IAuthorize`.
Configure who may do what with the WEB-0047 resolution (Entity → Defaults → DefaultBehavior). `DefaultBehavior` is
`Deny`: an action with no policy answers 403 and names what to map, from the moment the controller is declared
(WEB-0083). `CapabilityDefaultBehavior.Allow` opens unmapped actions to any signed-in caller, and is the application's
explicit choice. For state-transition and approval workflows, declare `Lifecycle.States(...)` with per-verb `access:` gates
on `EntityController<T>` (`POST {id}/{verb}`), which authorizes through the shared entity `[Access]` / `EntityAccess<T>` gate.

```csharp
services.AddKoanAuthorization(configureCapabilities: caps =>
{
    caps.Defaults.Audit.Snapshot = "can-snapshot";                    // map an audit action to an ASP.NET policy
    caps.Entities[typeof(Article).FullName!] = new CapabilityPolicy     // per-entity override, keyed by the full type name
    {
        Audit = { List = "is-auditor" }
    };
});
```

`"can-snapshot"` / `"is-editor"` are ordinary ASP.NET authorization policies (`AddAuthorization(o => o.AddPolicy(...))`).
The `PolicyAuthorizationProvider` evaluates them through `IAuthorizationService` — so your existing policies,
requirements, and handlers keep working unchanged.

## Authorize directly

```csharp
public class ReportController(IAuthorize authorize) : ControllerBase
{
    public async Task<IActionResult> Export()
    {
        var decision = await authorize.Authorize(new AuthorizeRequest
        {
            Subject = User,                    // or omit to use WorkloadIdentity.Current
            Action = "report.export",
            RequiredRoles = new[] { "analyst" },
        });
        return decision is AuthorizeDecision.Allow ? Ok() : Forbid();
    }
}
```

The `RbacAuthorizationProvider` decides this one (a role requirement is present): `Allow` if the subject holds
`analyst`, `Forbid` if authenticated but lacking it, `Challenge` if unauthenticated. With no `RequiredRoles`
and no mapped policy, every provider defers and `AuthorizeOptions.DefaultDecision` applies (default `Allow`;
set `Koan:Web:Authorization:DefaultDecision=Forbid` for a deny-by-default posture).

## Add a provider (PDP / ReBAC / custom)

Authorization is extended by implementing `IAuthorizationProvider` — return a decision, or `null` to defer:

```csharp
public class CerbosAuthorizationProvider : IAuthorizationProvider
{
    public int Order => 200; // after the RBAC floor and named policies

    public async Task<AuthorizeDecision?> Evaluate(AuthorizeRequest request, CancellationToken ct = default)
    {
        var allowed = await _cerbos.CheckAsync(request.Subject, request.Action, request.Resource, ct);
        return allowed ? AuthorizeDecision.Allowed() : AuthorizeDecision.Forbidden("cerbos denied");
    }
}

// register as another rung
services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthorizationProvider, CerbosAuthorizationProvider>());
```

## Notes

- **One vocabulary.** Cookie and bearer principals, capability gates, and direct calls all yield an
  `AuthorizeDecision` — no per-mechanism result shapes.
- **Channel-agnostic by contract.** `AuthorizeRequest` carries a `ClaimsPrincipal` (not an `HttpContext`), so
  the same call authorizes in HTTP, the message bus, and jobs.
- **Coarse in the token, fine at the resource.** Carry broad roles in the credential; resolve fine-grained,
  revocable decisions here (SEC-0001 §8).
