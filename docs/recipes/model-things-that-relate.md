---
type: RECIPE
recipe: model-things-that-relate
title: "Model things that belong to other things"
domain: data
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  status: source-verified
  scope: snippets copied from samples/fundamentals/TaskGraph, which compiles and runs
gets_you: "Parent and child Entities that read naturally one at a time, as a set, or as a stream."
works_if: "Anything in the domain belongs to something else — items to a list, posts to an author."
costs: "Nothing to operate. Unbounded child reads are the cost, which is why paging belongs here too."
ingredients:
  - "one | any entity store | Sylin.Koan.Data.Connector.Sqlite, Sylin.Koan.Data.Connector.Postgres, Sylin.Koan.Data.Connector.MySql, Sylin.Koan.Data.Connector.Mongo"
  - "one | HTTP conventions and EntityController | Sylin.Koan.Web"
  - "optional | cache a rarely-changing lookup | Sylin.Koan.Cache"
---

# Model things that belong to other things

A relationship is declared on the child, by type. The Entity vocabulary then reads the same whether you
want one, a page, or a stream.

## When this is the answer

Almost every domain: items belong to a list, a list belongs to a user, a photo belongs to an event.
Reach for it as soon as a second Entity appears.

The decisions worth making deliberately:

- **Which side owns the reference?** The child names its parent. Modelling it the other way — a parent
  holding a list of ids — is the change that makes every query awkward later.
- **Can something have two parents?** Yes, and it is common. When it does, callers must name which
  parent they mean, because the type is what disambiguates.
- **How many children can there be?** This is the question people skip, and it is the one that causes
  the outage. A parent with twenty children and a parent with two hundred thousand want different
  reads — a page, or a stream.
- **Does a lookup change rarely?** Categories, styles, statuses. Those are worth caching; the working
  data usually is not.

## Assembly

```csharp
using Koan.Data.Abstractions.Annotations; // DeleteBehavior
using Koan.Data.Core.Model;               // Entity
using Koan.Data.Core.Relationships;       // [Parent<T>]

public class TodoItem : Entity
{
    [Parent<Todo>(OnDelete = DeleteBehavior.Cascade)]
    public string TodoId { get; set; } = "";
}

public class Todo : Entity
{
    [Parent<User>(OnDelete = DeleteBehavior.Restrict)]
    public string UserId { get; set; } = "";

    [Parent<Category>(OnDelete = DeleteBehavior.SetNull)]
    public int? CategoryId { get; set; }  // cross-TKey edge (Category : Entity<int>); nullable for SetNull
}
```

Two parents on one Entity is fine; naming the type at the call site is what keeps it unambiguous.
Child and parent Entities may use different `Entity<TKey>` key types (for example a `string` `Todo`
referencing an `int` `Category`).

### Navigating parents, children, and delete policies

Navigate edges in either direction in C#, or expand only the edges a caller needs:

```csharp
using Koan.Data.Core.Relationships;

public class Customer : Entity { public string Name { get; set; } = ""; }
public class Order : Entity
{
    [Parent<Customer>(OnDelete = DeleteBehavior.Restrict)]
    public string CustomerId { get; set; } = "";

    [Parent<Category>(OnDelete = DeleteBehavior.SetNull)]
    public int? CategoryId { get; set; }
}

// Single-hop typed parent & child navigation:
Customer? customer = await order.GetParent<Customer>(ct);
IReadOnlyList<Order> orders = await customer!.GetChildren<Order>(ct);

// Selective edge expansion (typed .Include avoids materializing Customer when only Category is needed):
var graphs = await Order.Where(o => o.CategoryId != null)
    .Include(o => o.CategoryId)
    .Relatives(ct);
```

- **`OnDelete` policy on `[Parent<TParent>]`:** choose `DeleteBehavior.None` (default),
  `DeleteBehavior.Restrict` (refuses parent delete with `409 Conflict` `has-children` when children
  exist), `DeleteBehavior.Cascade` (deletes children in the same unit), or `DeleteBehavior.SetNull`
  (clears the foreign key on children; analyzer `KOAN015` warns if the property is not nullable).
- **HTTP edge expansion:** pass `?with=customer,category` on `EntityController<Order>` reads to
  expand only the requested parent edges instead of hydrating every relationship.
- **Record expiry and schema renames:** for `[Ttl]` / `[ExpiresAfter]` and `[RenamedFrom]`
  evolution, see [expire and evolve records](expire-and-evolve-records.md).

Bound the reads at the projection rather than trusting callers:

```csharp
using Koan.Web.Controllers;         // EntityController<T>
using Koan.Web.Attributes;          // Pagination, PaginationMode
using Microsoft.AspNetCore.Mvc;     // Route

[Route("api/categories")]
[Pagination(Mode = PaginationMode.Required, DefaultSize = 10, MaxSize = 200)]
public class CategoryController : EntityController<Category>;
```

`Required` means every list read is paginated, always: omitted parameters take the defaults, and an
oversized page size is clamped to `MaxSize` with the applied bound reported in the `X-Page-Size`
response header. A caller can never request an unbounded read.

And cache what genuinely does not move:

```csharp
using Koan.Cache.Abstractions.Policies;   // Cacheable

[Cacheable(120)]
public class Category : Entity;
```

Depth: [read and stream Entities](../guides/data/entity-access-and-streaming.md) ·
[entity capabilities](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/entity-capabilities-howto.md).

## Prove it

1. **Behavior** — create a parent and children; read with `GetParent<Customer>()`,
   `GetChildren<Order>()`, a page of children, a stream of them, and `GET /api/orders?with=customer,category`,
   asserting only the requested edges expand and the relationship holds in each.
2. **Delete policies** — delete a `Restrict` parent while children exist and assert `409 Conflict`
   (`has-children`); delete a `Cascade` parent and assert children vanish; delete a `SetNull` parent
   and assert child foreign keys become `null` (and that non-nullable `[Parent]` with `SetNull`
   triggers compiler warning `KOAN015`).
3. **Composition** — assert pagination is actually applied: every list read returns a bounded page
   with paging headers, and an oversized page size comes back clamped to `MaxSize` (`X-Page-Size`
   reports the applied bound). An unbounded read that quietly works is the defect.
4. **Correction** — request a child of a parent that does not exist and assert it fails or reports
   empty usefully rather than returning everything.

Test with enough children that a full read would be obviously wrong. Ten rows prove nothing.

## Boundaries

- Relationship delete behavior only runs when `OnDelete` is declared (`Restrict`, `Cascade`, or
  `SetNull`); the default `DeleteBehavior.None` leaves children untouched when a parent is removed.
- Same syntax across stores does not mean the same performance; check the adapter for what it supports.
- Paging is not authorization. A bounded read of data someone may not see is still a leak.

## Interacts with

**Tenancy.** A child must be scoped to the same tenant as its parent. Reaching a child by id without
scoping is the most common way an isolation boundary gets bypassed.

**Cache.** A cached lookup keyed without the tenant serves one customer another's categories, and every
permission check will pass.
