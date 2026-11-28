---
type: RECIPE
recipe: control-who-can-do-what
title: "Control who can do what"
domain: identity
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-08-27
  status: passed
  scope: cold-executed by an external agent on the SQLite path against published packages (Web 1.0.20, Web.Auth 1.0.11, Connector.Test 1.0.10) — anonymous 401 / forbidden 403 / allowed 200 negative-path matrix through the governed EntityController projection
gets_you: "One rule about who may read or change a thing, enforced everywhere that thing is exposed."
works_if: "People can already sign in, or will be able to before this ships."
costs: "Adds no service. Adds a decision you must make per operation, which is the work."
ingredients:
  - "one | HTTP conventions and EntityController | Sylin.Koan.Web"
  - "one | authentication and authorization | Sylin.Koan.Web.Auth"
  - "one | durable rows the rules protect - without a store there is no Entity to govern | any Koan Data connector (e.g. Sylin.Koan.Data.Connector.Sqlite)"
  - "optional | shaping and projection add-ons | Sylin.Koan.Web.Extensions"
  - "optional | live SSE change stream with delete access parity | Sylin.Koan.Web.Sse"
---

# Control who can do what

Authentication says who someone is. This says what they may do — and the point is that one rule
governs every surface, not that HTTP has a filter on it.

## When this is the answer

"Only the author can edit their post." "Support can read, admins can delete." "This endpoint is
internal."

The mistake to head off is **protecting the pipeline instead of the thing**. A rule attached to a
controller is not enforced when the same Entity is reached through an agent tool, a background job, or
a projection. Ask early which surfaces exist now and which are planned: if MCP or Jobs are on the
table, the rule belongs on the Entity or the operation.

Ask two things and then stop:

1. **What is the unit of protection?** Usually the Entity or a named operation on it — rarely a route.
2. **What happens to a denied request?** Refused, or filtered out of the collection so it was never
   visible? Those are different products, and the second is usually what people mean by "they
   shouldn't see other people's things".

If the answer to the second is "filtered", say plainly that a filter is not a per-row check and both
may be needed.

## Assembly

```powershell
dotnet add package Sylin.Koan.Web.Auth
```

Authorization rides on the same package as sign-in; there is no separate one to add. Express the rule
at the operation boundary rather than inside business code, and let every projection inherit it:

- **Entity and operation gates:** `[Access(...)]` and `EntityAccess<T>` enforce uniform row- and
  field-level constraints across REST (including `[Declared]` `[Writes(...)]` actions), `[Mcp]`
  domain-verb tools, `AnalyticsController<T>` / `AnalyticsCatalogController`, pre-Top-K Vector
  search (`Vector<T>.Search`), and `[StreamChanges]` SSE deletes.
- **State-machine gates:** `Lifecycle.States(...)` `access:` parameters (for example
  `.On("approve", ..., access: "is:steward")`) enforce identical permissions on code transitions,
  `POST /api/.../{id}/{verb}`, and MCP `{entity}_{verb}` tools.
- **Field sensitivity:** add `[Privileged]` (plaintext, SQL-queryable, stripped from MCP/SSE/AI) or
  `[Secret]` (`WirePolicy.WriteOnly`, encrypted at rest with `Sylin.Koan.Classification`, never
  echoed or queried on REST) — see [protect sensitive fields](protect-sensitive-fields.md).
- **Test identities:** exercise anonymous, allowed, and forbidden callers across HTTP and MCP with
  `KoanWebTestHost.AsUser("alice", roles: ["steward"], tenantId: "acme")`.

Declare row-level ownership and per-action predicates once with `EntityAccess<T>` — Koan discovers the
class automatically and enforces the same constraint across REST, `[Mcp]` domain verbs, Analytics,
pre-Top-K Vector/Search, and `[StreamChanges]` SSE streams (including deletes):

```csharp
using System.Linq.Expressions;
using Koan.Web.Authorization;
using Koan.Web.Endpoints;

public class OrderAccess : EntityAccess<Order>
{
    protected override Expression<Func<Order, bool>>? Owner => o => o.CustomerId == CurrentUserId;

    public override IAccessFilter<Order> Constrain(IAccessFilter<Order> q, AccessAction action) => action switch
    {
        AccessAction.Create => q.Stamp(o => o.CustomerId, CurrentUserId),
        AccessAction.Update => q.Where(Owner).Stamp(o => o.CustomerId, CurrentUserId),
        _ => q.Where(Owner),
    };
}
```

When an endpoint must expose only explicit actions and admit only specific writable properties, pair
`[Declared]` with `[Writes(...)]` on the controller override:

```csharp
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

[Route("api/orders")]
[Declared]
public class OrdersController : EntityController<Order>
{
    [HttpPost]
    [Writes(nameof(Order.Title), nameof(Order.Notes))]
    public override Task<IActionResult> Upsert(Order model, CancellationToken ct) => base.Upsert(model, ct);
}
```

The Entity being protected needs durable rows — reference one Data connector and configure it:

```powershell
dotnet add package Sylin.Koan.Data.Connector.Sqlite
```

```json
"Koan": {
  "Data": {
    "Sources": {
      "Default": {
        "Adapter": "sqlite",
        "ConnectionString": "Data Source=app.db"
      }
    }
  }
}
```

Without it the host starts and authentication works, but every Entity request fails with
`Koan Data has no provider candidates. Reference a Data connector and call AddKoan().`

Depth: [authorization how-to](../guides/authorization-howto.md) ·
[auth how-to](../guides/auth-howto.md).

## Prove it

1. **Behavior** — anonymous is refused, an allowed identity succeeds, a forbidden identity is refused.
   All three, every time; the third is the one people skip.
2. **Composition** — assert the policy is actually registered and applies, rather than inferring it
   from a passing happy path.
3. **Correction** — a denied request explains itself at the owning boundary instead of failing as a
   generic 500 or, worse, succeeding with filtered-looking data.

Add the negative paths for **every** surface that reaches the same data, not only HTTP.

## Boundaries

- This does not authenticate anyone. Without [sign-in](let-people-sign-in.md) there is no subject.
- It does not isolate customers from one another. That is [tenancy](isolate-tenants.md), and a
  per-user rule is not a substitute.
- Never weaken a policy to make a demonstration or a test pass.

## Interacts with

**Agent surfaces.** An MCP tool over a protected Entity must reach the same rule, or the agent surface
becomes the way around it.

**Tenancy.** Authorization answers "may this person do this". Tenancy answers "whose data is this at
all". Applications that conflate them leak across customers while every permission check passes.
