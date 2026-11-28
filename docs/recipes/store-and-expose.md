---
type: RECIPE
recipe: store-and-expose
title: "Store my things and expose them over HTTP"
domain: data
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-08-24
  status: passed
  scope: docs/recipes/store-and-expose.md - cold-executed on the SQLite path (template scaffold,
    save/query over HTTP, restart survival, election evidence, adapter-refusal correction)
gets_you: "A persisted, queryable HTTP API over a model you wrote, with no plumbing in between."
works_if: "Always. This is where most applications start."
costs: "Nothing to operate on the embedded path. A server-backed store adds a process to run."
ingredients:
  - "one | web application bundle | Sylin.Koan.App"
  - "one | entity store, user's choice | Sylin.Koan.Data.Connector.Sqlite, Sylin.Koan.Data.Connector.Json, Sylin.Koan.Data.Connector.InMemory, Sylin.Koan.Data.Connector.Mongo, Sylin.Koan.Data.Connector.Postgres, Sylin.Koan.Data.Connector.MySql, Sylin.Koan.Data.Connector.SqlServer, Sylin.Koan.Data.Connector.Firebird, Sylin.Koan.Data.Connector.Couchbase, Sylin.Koan.Data.Connector.CouchDb, Sylin.Koan.Data.Connector.Cockroach, Sylin.Koan.Data.Connector.Redis"
  - "optional | recoverable deletion | Sylin.Koan.Data.SoftDelete"
  - "optional | move the store later, verifiably | Sylin.Koan.Data.Cutover"
---

# Store my things and expose them over HTTP

An `Entity` and an `EntityController<T>`. The store is elected from the package reference.

## Choosing the store

Pick exactly one unless the application genuinely owns more than one. The axes that actually
discriminate — match these against what the developer described, not against a feature matrix:

| Axis | What to listen for |
|---|---|
| **Process to operate** | "I don't want to run anything" → embedded (SQLite). "We already run Postgres" → use it. |
| **Container available** | Docker or Compose in the conversation makes a server-backed store cheap; without it, it is a new operational burden. |
| **Shape of the data** | Nested, varying documents lean document-store; relational reporting leans SQL. |
| **Scale and topology** | Single node covers far more than people expect. Clustering is a real cost — do not pay it speculatively. |
| **Existing investment** | The store their team already operates usually beats the theoretically better one. |
| **Residency and licensing** | Where data may live, and what the organization is permitted to run. |

Two honest defaults: **SQLite** when nothing in the conversation demands otherwise, and **whatever
they already run** when they already run something. JSON and InMemory are for exploring — say plainly
that InMemory disappears on restart.

Moving the store later is real work but a supported path, so an early choice is not a trap.

## Assembly

```powershell
dotnet new install Sylin.Koan.Templates
dotnet new koan-web -o TodoApi      # or koan-agent, koan-semsearch, koan-console
```

The template is the whole host. Otherwise:

```powershell
dotnet add package Sylin.Koan.App
dotnet add package Sylin.Koan.Data.Connector.Sqlite
```

```csharp
using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;      // Entity
using Koan.Web.Controllers;      // EntityController<T>
using Microsoft.AspNetCore.Mvc;  // Route

public class Todo : Entity
{
    [Required, MaxLength(140)]
    public string Title { get; set; } = "";
    public bool Done { get; set; }
    [Version]
    public long Version { get; set; }
}

[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

Or run the [.NET 10 single-file quickstart](../../samples/quickstart/README.md) with `dotnet run samples/quickstart/app.cs` — no `.csproj` required.

No `DbContext`, repository, schema script, or endpoint mapping. A server-backed store needs its
endpoint and credentials configured under `Koan:Data:Sources` (and can be selected via
`Koan:Providers:Data`); an embedded one needs nothing.

### Write hygiene, uniqueness, validation & transient fields

Declare normalization, uniqueness, transient fields, and cross-field rules directly on the `Entity`:

```csharp
using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

public class Member : Entity, IConfiguredEntity, IValidatableObject
{
    [Trim, Lowercase, Unique, Required, EmailAddress]
    public string Email { get; set; } = "";

    [Trim, Uppercase]
    public string Region { get; set; } = "";

    [IgnoreStorage] // or [NotMapped]: omitted from JSON/SQL persistence, still returned over HTTP
    public string DisplayLabel => $"{Email} ({Region})";

    public static void Configure()
    {
        Member.Lifecycle.Rule(m => m.Region.Length == 2, "Region must be a 2-letter code.", nameof(Region));
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Email.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
            yield return new ValidationResult("Use a reachable domain.", [nameof(Email)]);
    }
}
```

- **`[Trim]`, `[Lowercase]`, `[Uppercase]`:** `HygieneWriteStamp` normalizes values **in place** on
  the instance before validation and field encryption, keeping the entity L2-cache eligible.
- **`[Unique]`:** enforces uniqueness at the store and translates violations into `409 Conflict`
  (`unique-value` / `UniqueValueConflictException`).
- **`[IgnoreStorage]` / `[NotMapped]`:** excludes computed or transient properties from relational
  columns and JSON document stores without hiding them from HTTP serialization.
- **Unified validation:** `ValidationAttribute`, `IValidatableObject`, and `Lifecycle.Rule(...)`
  aggregate all field errors into one `400` `Problem.Errors` pass across `Save`, `Insert`,
  `ReplaceIf`, `UpsertMany`, and `Batch`.

### Composable `EntityScope<T>`, `.Select` projections & inline scalar aggregates

Chain filters, partitions, sorts, selective edge expansion, paging, keyset cursors, projections, and
scalar aggregates directly from the `Entity` without loading full entities when you only need a
slice or number:

```csharp
using Koan.Data.Core.Querying; // Keyset<T>

// Scoped reads, sorting, partitions, and edge expansion:
var openTodos = await Todo.Where(t => !t.Done)
    .InPartition("work")
    .Sort("-CreatedAt")
    .Include(t => t.CategoryId)
    .FirstPage(20, ct);

var nextTodo = await Todo.Where(t => !t.Done).Sort("CreatedAt").First(ct);
var byOrder = Keyset<Todo>.By(s => s.OrderBy(t => t.CreatedAt));
var keysetPage = await Todo.Where(t => !t.Done).Page(byOrder, after: (KeysetKey?)null, size: 20, ct);

await foreach (var item in Todo.Where(t => !t.Done).Stream(batchSize: 100, ct))
{
    // bounded streaming without loading the whole table
}

// Counts (.Optimized(), .Exact(), .Fast()) and bounded scoped delete:
long exactOpen = await Todo.Where(t => !t.Done).Count.Exact(ct);
long fastTotal = await Todo.Where(t => !t.Done).Count.Fast(ct);
long optimized = await Todo.Where(t => !t.Done).Count.Optimized(ct);
await Todo.Remove(["id-1", "id-2"], ct); // or Todo.Where(t => t.Done).Remove(ct)

// Typed EntityProjectionScope (.ToList, .First, .Page, .Stream) with SQL/Mongo pushdown and [Secret]/FieldAccess enforcement:
var summaries = await Todo.Where(t => !t.Done)
    .Select(t => new { t.Id, t.Title })
    .ToList(ct);
var firstSummary = await Todo.Where(t => !t.Done).Select(t => new { t.Id, t.Title }).First(ct);
var pagedSummary = await Todo.Where(t => !t.Done).Select(t => t.Title).Page(1, 20, ct);

// Inline scalar aggregates across all stores:
bool anyOpen = await Todo.Where(t => !t.Done).Exists(ct);
decimal totalAmount = await Invoice.Where(i => i.Paid).Sum(i => i.Amount, ct);
double avgScore = await Invoice.Where(i => i.Paid).Avg(i => i.Score, ct);
decimal minAmount = await Invoice.Min(i => i.Amount, ct);
decimal maxAmount = await Invoice.Max(i => i.Amount, ct);
```

For concurrency-safe partial updates, use `Todo.Mutate(id, m => m.Set(t => t.Done, true), ct)`.
For schema evolution and TTL expiry see [expire and evolve records](expire-and-evolve-records.md),
for full-text keyword search see [search by keyword](search-by-keyword.md), and for OpenAPI 3.1,
`GET /_koan/client.mjs`, and `Sylin.Koan.Web.Admin` (`GET /_koan`) see
[publish API contracts and clients](publish-api-contracts-and-clients.md).

## Prove it

1. **Behavior** — create, read back, query, and restart the process; assert the data survived.
2. **Composition** — assert the store you intended actually won, via `/.well-known/Koan/facts` or
   `koan.lock.json`. An API that works proves *a* store answered.
3. **Correction** — set `Koan:Data:Sources:Default:Adapter` to an adapter whose connector package
   you did *not* reference (for example `postgres` while only SQLite is referenced) and start the
   app; startup must fail fast with `AdapterResolutionException` naming the config key, the
   remedy, and the available providers — never a silent fallback to the referenced store.

## Boundaries

- This is not a security posture. Authorization, validation, and rate limiting are separate.
- Adding a second store never moves existing data.
- Same syntax across stores does not mean identical behavior; filter, paging, and transaction support
  vary by provider.

## Interacts with

**Tenancy.** Retro-fitting isolation onto a populated store is far more expensive than starting with
it. If more than one customer will ever use this, decide before there is data.
