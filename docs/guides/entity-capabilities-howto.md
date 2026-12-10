---
type: GUIDE
domain: data
title: "Entity Capabilities How-To"
audience: [developers, architects]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  status: not-yet-tested
  scope: docs/guides/entity-capabilities-howto.md
related_guides:
  - ai-vector-howto.md
  - canon-capabilities-howto.md
  - patch-capabilities-howto.md
---

# Koan Entity Capabilities: Your Complete Guide

This guide walks you through Koan's data layer, from your first `todo.Save()` to production-scale multi-provider applications with streaming, transactions, and batch operations. Think of it as a conversation with a colleague who's been down this path before—we'll start simple and build your confidence as we go.

Each section follows a gentle rhythm: **Concepts** (what is this?), **Recipe** (how do I set it up?), **Sample** (show me the code), and **Usage Scenarios** (when would I use this?). By the end, you'll know how to choose the right patterns for your needs.

**Related Guides:**
- Need semantic search? → [AI & Vector How-To](ai-vector-howto.md)
- Multi-source data deduplication? → [Canon Capabilities](canon-capabilities-howto.md)
- Partial entity updates? → [Patch Capabilities](patch-capabilities-howto.md)

---

## 0. Prerequisites

Before we dive in, let's get your environment ready. Don't worry—Koan is designed to work with sensible defaults, so you can skip configuration and come back to it later.

**Add the Koan baseline packages:**

```xml
<PackageReference Include="Sylin.Koan.Core" />
<PackageReference Include="Sylin.Koan.Data.Core" />
<PackageReference Include="Sylin.Koan.Data.Abstractions" />
```

**Pick at least one data adapter** (SQLite is great for getting started):

```xml
<PackageReference Include="Sylin.Koan.Data.Connector.Sqlite" />
```

**Optional:** Configure your default data source in `appsettings.json`. Koan works without this—it'll use in-memory storage—but when you're ready for persistence:

```json
{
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
}
```

**Boot the runtime** in `Program.cs`:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();  // That's it—Koan handles the rest
var app = builder.Build();
await app.RunAsync();
```

Everything below builds on this foundation. Let's go!

---

## 1. Foundations: Your First Entity

**Concepts**

Think of `Entity` (or `Entity<TKey>` for non-string keys) as your data model with superpowers. It gives you:
- Auto-generated GUID v7 IDs (time-ordered, no collisions)
- Instance methods for lifecycle (`Save`, `Remove`)
- Static helpers for querying (`Get`, `All`, `Query`, `Count`)
- Provider-agnostic persistence (works with SQLite, Postgres, MongoDB, and more)

Everything routes through your configured data source—no manual repository plumbing.

**Recipe**

You've already got the packages from Prerequisites. No additional setup needed!

**Sample**

Let's create a simple todo entity and save it:

```csharp
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Completed { get; set; }
    public DateTimeOffset? DueDate { get; set; }
}

// Create and save a todo
var todo = new Todo
{
    Title = "Learn Koan Entity patterns",
    DueDate = DateTimeOffset.UtcNow.AddDays(7)
};
await todo.Save();  // That's it! Auto-persisted to your configured adapter

// Fetch it back
var fetched = await Todo.Get(todo.Id);
Console.WriteLine($"Found: {fetched?.Title}");

// Update it
fetched!.Completed = true;
await fetched.Save();  // Same method for create and update

// Remove it when done
await fetched.Remove();
```

**Why this works:** Koan tracks whether an entity is new or existing, automatically choosing insert vs update behind the scenes.

**Custom Keys**

Most of the time, GUID v7 IDs are perfect—they're time-ordered and distributed-safe. But if you need custom keys (like auto-increment integers or composite keys):

```csharp
public class Product : Entity<int>
{
    public override int Id { get; set; }  // You control the ID
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
}

// You assign the ID explicitly
var product = new Product
{
    Id = 42,
    Name = "Widget",
    Price = 19.99m
};
await product.Save();
```

**Sharing Shape Across Entities**

First decide whether the types are one searchable family or merely reuse the same properties. That
decision controls whether Koan gives them one physical set or separate sets.

**Use one Entity root when every variant belongs in the same table or collection.** Put every field
that must participate in portable filtering, sorting, counting, paging, indexes, or persistence
policy on the root. Then inherit each variant directly from that root:

```csharp
public class Media : Entity
{
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
}

public class Anime : Media
{
    public int? Episodes { get; set; }
}

public class Manga : Media
{
    public int? Volumes { get; set; }
    public int? Chapters { get; set; }
}
```

You declare only those three application types—no persistence attribute, converter, or provider
option is required.

Use the variant for typed point access and writes:

```csharp
var saved = await new Anime
{
    Kind = "Anime",
    Title = "Cowboy Bebop",
    Episodes = 26
}.Save(ct);

Anime? anime = await Anime.Get(saved.Id, ct);
```

`Anime.Get` returns `Anime?`, including `Episodes`. Loading the same identifier through
`Media.Get` returns `Media?`, whose runtime object is still `Anime`.

Use the root for operations over the complete family:

```csharp
var animeRows = await Media.Query(item => item.Kind == "Anime", ct);
var firstPage = await Media.Page(1, 25, ct);
var everything = await Media.All(ct);
```

Anime, Manga, and plain Media records share the Media repository, table, or collection. Root filters,
sorts, counts, and pages therefore execute once and retain the selected adapter's normal pushdown
behavior. Derived-only members such as `Episodes` are persisted payload; move a member to `Media`
when it needs portable set-wide query or policy semantics. Record-local write stamps and field
transforms follow the runtime record type, so leaf timestamp/classification members are not skipped.

Koan stores a reserved `__koan_type` hint for every record in a known family, including a plain root
record. It never infers a CLR type from `Kind`, a property name, or the presence of `Episodes`. This
matters when adopting polymorphic roots over existing data:

- A discriminator-free row loaded through `Media` materializes as `Media`.
- `Anime.Get(id)` can use its explicit target to load a known discriminator-free Anime row when the adapter
  materializes that row on demand. Eager file stores require a migration/backfill because they hydrate before the
  point-read target exists.
- A mixed root query cannot safely classify old discriminator-free derived JSON. Migrate or backfill
  those rows before relying on variant identity in root reads.

**Use a shared base when the types need separate physical sets.** Mark a non-entity abstract base class
with `[Abstract]` or have each root inherit directly from `Entity`:

```csharp
public abstract class CatalogEntity : Entity
{
    public string? Shared { get; set; }
}

public class Package : Entity
{
    public string? Shared { get; set; }
}

public class Mirror : Entity
{
    public string? Shared { get; set; }
    public string? Extra { get; set; }
}
```

`Package` and `Mirror` are independent Entity roots with separate repositories, tables or collections,
queries, and identifiers. Inherit from `Media` when variants belong in `Media`'s shared set; inherit
directly from `Entity` when each type owns an independent set.

Entity property names must also be unique without relying on case. A model with inherited `Id` and a
second property named `id`, for example, has no portable identity across JSON and providers with
different case-sensitivity rules. Koan rejects that model on first use, before opening a repository,
and names the properties to rename. Normal PascalCase properties still accept unambiguous camelCase or
mixed-case filter input.

**Usage Scenarios**

- **Web APIs:** `Entity` eliminates boilerplate. No manual repositories, no hand-written CRUD.
- **Background jobs:** Save entities directly in job handlers—Koan manages connections and transactions.
- **Multi-provider apps:** Same `todo.Save()` code works whether you're using SQLite locally or Postgres in production.

---

## 2. Batch Retrieval: Avoiding the N+1 Trap

**Concepts**

Here's a common mistake: loading related entities one-by-one in a loop. It's called the N+1 problem, and it kills performance. Koan's batch retrieval fetches multiple entities in a single query—preserving order and handling missing IDs gracefully.

**When you need this:** Loading playlist items, fetching related records, validating a list of IDs.

**Recipe**

No new packages needed. Batch retrieval is built into `Entity`.

**Sample**

```csharp
// ❌ The N+1 anti-pattern (don't do this!)
var todos = new List<Todo?>();
foreach (var id in collectionIds)  // 100 IDs = 100 database queries!
{
    todos.Add(await Todo.Get(id, ct));
}

// ✅ Efficient batch retrieval (1 database query!)
var ids = new[] { id1, id2, id3, id4, id5 };
var todos = await Todo.Get(ids, ct);
// Result: [Todo?, Todo?, null, Todo?, Todo?]
// Third ID wasn't found—Koan returns null in that position

// Filter out missing items if needed
var foundTodos = todos.Where(t => t != null).Select(t => t!).ToList();
```

**Order matters:** Batch Get returns results in the same order as your input IDs. This is perfect for paginated collections where order is meaningful.

**Performance Benefits**

```
Single Get: 1 query, ~2ms
Batch Get (100 IDs): 1 query with IN clause, ~5ms
Loop of 100 Gets: 100 queries, ~200ms+

Speedup: 40x faster!
```

**Real-World Example: Paginated Playlist**

```csharp
// Load a playlist page
var playlist = await Playlist.Get(playlistId, ct);
var pageIds = playlist.SongIds
    .Skip((page - 1) * pageSize)
    .Take(pageSize)
    .ToList();

// Single batch query for the entire page
var songs = await Song.Get(pageIds, ct);

// Order is preserved—songs appear in playlist order
return songs.Where(s => s != null).Select(s => s!).ToList();
```

**Partition-aware batches:**

```csharp
// Load archived todos from a specific partition
using (EntityContext.Partition("archive"))
{
    var archivedTodos = await Todo.Get(todoIds, ct);
}
```

**Usage Scenarios**

- **Collection/playlist pagination:** Fetch a page of pre-ordered items efficiently
- **Relationship navigation:** Load all related entities without N+1 queries
- **Bulk validation:** Check which IDs exist before processing
- **API responses:** Hydrate response DTOs with minimal database round-trips

**Pro tip:** If you're fetching items in a loop, ask yourself: "Could I batch this?" The answer is usually yes.

---

## 3. Querying and Pagination

**Concepts**

Koan gives you three ways to query:
1. **LINQ expressions** (`Query(t => t.Completed)`)—type-safe, IntelliSense-friendly
2. **String queries** (`Query("status == 'active'")`)—useful for dynamic filters
3. **Pagination helpers** (`FirstPage()`, `Page(2, 20)`)—built-in page support

Providers that support server-side LINQ (Postgres, MongoDB, SQL Server) execute filters in the database. Others (JSON, InMemory) fall back to client-side evaluation—Koan warns you when this happens.

**Recipe**

Same packages as before. For best performance, use adapters with `IQueryRepository` support (Postgres, MongoDB, SQL Server).

**Sample**

**Basic LINQ and composable `EntityScope<T>` queries:**

Use `Todo.Where(...)` (or `Todo.InPartition(...)`) to build a zero-allocation `EntityScope<T>`. Either `await` the scope directly for a list, or chain `.Select(...)` (`EntityProjectionScope<T, TResult>`), inline scalar aggregates (`.Exists()`, `.Sum(...)`, `.Avg(...)`, `.Min(...)`, `.Max(...)`), `.Sort(...)`, `.Include(...)`, `.Page(...)`, `.FirstPage(...)`, `.Stream(...)`, `.First()`, `.Count`, `.Search(...)`, or multi-key bounded `.Remove()` off the same scope ([DATA-0174](../decisions/DATA-0174-composable-entity-scope-where-and-multi-key-bounded-remove.md)):

```csharp
// Composable scope: await directly or chain terminal verbs
var overdue = await Todo.Where(t =>
    !t.Completed &&
    t.DueDate.HasValue &&
    t.DueDate.Value < DateTimeOffset.UtcNow);

// Field projection (pushes selected columns to SQL/Mongo; refuses [Secret] and enforces FieldAccess)
var titles  = await Todo.Where(t => !t.Completed).Select(t => new { t.Id, t.Title }).ToList(ct);

// Inline scalar aggregates (SQL/Mongo IAggregateRepository pushdown + O(1) streaming fallback)
var anyDue  = await Todo.Where(t => !t.Completed).Exists(ct);

var urgent  = await Todo.Where(t => !t.Completed).Sort("-DueDate").First(ct);
var total   = await Todo.Where(t => !t.Completed).Count.Exact(ct);
var page    = await Todo.Where(t => !t.Completed).InPartition("work").Sort("-DueDate").Page(1, 25, ct);
var purged  = await Todo.Where(t => t.Completed && t.DueDate < cutoff).Remove(ct);

// Provider-bounded streaming off the same scope
await foreach (var item in Todo.Where(t => !t.Completed).Sort("Title").Stream(batchSize: 250, ct))
{
    await ProcessTodo(item, ct);
}

// String-based query (useful for user-built filters)
var readings = await SensorReading.Query("temperature > 25 AND location == 'warehouse'", ct);
```

`.Where(...).Remove()` runs in bounded semantic pages across `string`, `Guid`, `int`, and `long` keys (honoring `Lifecycle` remove hooks, `[SoftDelete]`, and `[Parent<T>(OnDelete = ...)]` rules) without loading the matching set into RAM.

### Progressive Search (`[Searchable]`)

Mark an entity class or specific `string` properties with `[Searchable]` (`Weight`, `CaseSensitive`, `Language`) and query via `Entity.Search(...)`, `Entity.SearchScored(...)`, or `Entity.Where(...).Search(...)` ([DATA-0175](../decisions/DATA-0175-searchable-attribute-and-progressive-composable-entity-search.md)):

```csharp
[Searchable]
public class Article : Entity
{
    [Searchable(Weight = 2.0)]
    public string Title { get; set; } = "";

    public string Summary { get; set; } = "";

    [Searchable(CaseSensitive = true)]
    public string Code { get; set; } = "";
}

var matches = await Article.Where(a => a.Published).Search("\"distributed lock\" lease* -deprecated", limit: 20, ct);
var scored  = await Article.Where(a => a.Published).SearchScored("distributed lock", limit: 20, ct);
var status  = await Article.SearchIndex.Status(ct);
// await Article.SearchIndex.Rebuild(ct);
```

Search elects the strongest engine the active topology supports and records `koan.data.search.mode` in runtime facts — **and never blocks writes** on any provider:

1. **`hybrid`** — when `[Embed]` and `Vector<T>.IsAvailable` are active (`Sylin.Koan.Data.AI`), fuses semantic vector similarity (with `Where` filters pushed down before Top-K) and weighted keyword scoring.
2. **`native-fts`** — when the store advertises `DataCaps.Query.Lexical` (`DataCaps.Query.FullText`: SQLite `FTS5`, PostgreSQL `tsvector` + GIN, MySQL/MariaDB `FULLTEXT`, or MongoDB `` `$text` ``), executes ranked full-text search with 12-word `<mark>...</mark>` snippet extraction (`SearchSnippetBuilder`).
3. **`portable-filter`** — on all 14 adapters (`SqlServer`, `InMemory`, `Json`, `Redis`, `Couchbase`, `CouchDb`, `Cockroach`, `Firebird`, `DuckDb`, or entities without native FTS), evaluates `SearchQueryParser` (`"exact phrase"`, `prefix*`, `-excluded`, diacritic folding, plural/prefix stem matching) and ranks via multi-field weighted BM25 (`k1=1.2, b=0.75`) with 12-word `<mark>` highlights.

Any `[Searchable]` or `[Embed]` entity also projects `GET /api/{entities}/search?q=...` on `EntityController<T>` and `{entity}_search` on `[Mcp]`.

**Pagination:**

```csharp
// Get the first page (page 1, 20 items)
var firstPage = await Todo.FirstPage(pageSize: 20, ct);

// Get a specific page
var page3 = await Todo.Page(page: 3, size: 20, ct);

// Combine with filtering
var completed = await Todo.Query(
    t => t.Completed,
    new QueryDefinition { Page = 2, PageSize = 50 },
    ct
);
```

**Pagination with total counts (for UI controls):**

```csharp
var result = await Todo.QueryWithCount(
    t => t.ProjectId == projectId,
    new QueryDefinition { Page = 1, PageSize = 20 }.WithSort<Todo>("-Created"), // "-" prefix = descending
    ct
);

Console.WriteLine($"Showing {result.Items.Count} of {result.TotalCount} todos");
// Output: Showing 20 of 347 todos
```

**Streaming large datasets:**

When a result is too large to materialize as one Entity list, use provider-bounded streaming on a
qualified adapter:

```csharp
// Consumer-paced provider pages on a qualified adapter
await foreach (var reading in SensorReading.QueryStream(
    reading => reading.Timestamp > cutoff,
    batchSize: 500,  // At most 500 Koan-visible candidates per provider page
    ct: ct))
{
    await ProcessReading(reading, ct);
}
```

Every store streams. Each batch is bounded by the store where it seeks, orders and pages the identity (the SQL
stores, MongoDB); elsewhere Koan finishes the work and the `koan.data.read.plan` fact says Koan judged the
read. The batch does not promise snapshot consistency, mutation safety, or opaque-driver memory.

**Usage Scenarios**

- **Web APIs:** Paginate results for list endpoints (`GET /api/todos?page=2&size=20`)
- **Reports:** On a qualified adapter, process large datasets without materializing the complete Entity source
- **Dashboards:** Query with counts for "Showing X of Y" UI controls
- **Admin tools:** Use string queries for user-built dynamic filters

**Pro tip:** If you're rendering a grid or list, you almost always want `QueryWithCount()` for pagination controls.

---

## 4. Counting Strategies: Fast vs Exact

**Concepts**

How many todos do you have? Koan gives you three counting strategies so you can state the accuracy
you need:

- **Exact:** Request an exact result
- **Fast:** Request an adapter-specific fast path; the result may be an estimate
- **Optimized:** Let the adapter choose its optimized count path

Think of it like this: counting jelly beans in a jar—you can count each one (Exact) or estimate from the jar's size (Fast).

**When to use each:**
- Dashboard summaries? **Fast** can fit when an estimate is acceptable and the selected adapter supports it
- Business-critical inventory check? **Exact** is essential
- General use? **Optimized** is the default; verify the selected adapter's behavior for your workload

**Recipe**

No new packages. Count strategies are built into `Entity`.

**Sample**

**Simple counts:**

```csharp
// Default: pass CountStrategy.Optimized to the selected adapter
var total = await Todo.Count;

// Explicit exact count (guaranteed accuracy)
var exact = await Todo.Count.Exact(ct);

// Explicit adapter-specific fast path; the result may be an estimate
var fast = await Todo.Count.Fast(ct);

// Filtered count
var completed = await Todo.Count.Where(t => t.Completed, ct: ct);

// Filtered with explicit strategy
var urgent = await Todo.Count.Where(
    t => t.Priority > 3,
    CountStrategy.Fast,
    ct: ct
);

// Count a specific partition
var archivedCount = await Todo.Count.Partition("archive", ct: ct);
```

Count cost, accuracy, and optimization are adapter-specific. Benchmark the elected adapter and
dataset rather than relying on cross-provider timings.

**When to use each strategy:**

```csharp
// ✅ Pagination UI (fast is fine)
var totalPages = (await Todo.Count.Fast(ct) + pageSize - 1) / pageSize;

// ✅ Dashboard summary (estimates OK)
var stats = new
{
    Total = await Todo.Count.Fast(ct),
    Completed = await Todo.Count.Where(t => t.Completed, CountStrategy.Fast, ct: ct),
    Pending = await Todo.Count.Where(t => !t.Completed, CountStrategy.Fast, ct: ct)
};

// ✅ Business logic (exact required!)
var exactInventory = await Product.Count.Where(
    p => p.InStock && p.WarehouseId == warehouseId,
    CountStrategy.Exact,
    ct: ct
);
if (exactInventory < reorderThreshold)
    await TriggerRestock(ct);
```

**Usage Scenarios**

- **Dashboards:** Use Fast for real-time stats that refresh every few seconds
- **Pagination:** Fast counts power "page 1 of 42" without blocking
- **Critical operations:** Exact counts for financial reconciliation, inventory
- **Default case:** Use Optimized—let Koan choose Fast when safe, Exact when necessary

**Pro tip:** If you're showing approximate totals to users ("~1.2M results"), Fast is perfect. Save Exact for when accuracy truly matters.

---

## 5. Batch Operations and Lifecycle Hooks

**Concepts**

You've learned to save single entities. But what about bulk imports? Product catalogs? Historical migrations? That's where batch operations shine.

Koan also gives you **lifecycle hooks**—think of them as middleware for your entities. Want to validate titles before save? Auto-format fields after load? Prevent accidental ID changes? Hooks handle it declaratively.

**Recipe**

Dependencies already covered. Lifecycle is part of `Koan.Data.Core`.

**Sample**

**Bulk saves:**

```csharp
// Seed 1,000 todos in one batch
var todos = Enumerable.Range(1, 1000)
    .Select(i => new Todo
    {
        Title = $"Task {i}",
        Completed = i % 5 == 0  // Every 5th is completed
    })
    .ToList();

await todos.Save(ct);  // Single bulk insert—much faster than 1000 individual saves
```

**Batch operations (add/update/delete):**

```csharp
// Combine multiple operations in one transaction
await Todo.Batch()
    .Add(new Todo { Title = "New task" })
    .Update(existingId, todo => todo.Completed = true)
    .Delete(oldId)
    .SaveAsync(ct);
```

**Field hygiene, validation, uniqueness, and lifecycle policy:**

`Koan.Data.Core` executes `[Trim]`, `[Lowercase]`, and `[Uppercase]` in place before validation and encryption (`DATA-0173`), keeping `[Cacheable]` L2 caching enabled without any extra hygiene package. `[IgnoreStorage]` and `[NotMapped]` are excluded from JSON document persistence as well as relational columns. `[Unique]` (`UniqueValueConflictException` → `409 Conflict` `unique-value` across REST, Commands, and MCP), standard `ValidationAttribute` subclasses, `IValidatableObject`, and `Lifecycle.Rule(...)` all aggregate into multi-field `Reason.Invalid` errors:

```csharp
public class Customer : Entity, IConfiguredEntity
{
    [Trim, Required]
    public string Name { get; set; } = "";

    [Trim, Lowercase, EmailAddress, Unique]
    public string Email { get; set; } = "";

    public decimal CreditLimit { get; set; }

    [IgnoreStorage]
    public string Initials => Name.Length > 0 ? Name[..1] : "?";

    public static void Configure() => Lifecycle
        .Rule(c => c.CreditLimit, c => c.CreditLimit >= 0, "Credit limit cannot be negative.");
}
```

**Relationships, delete behaviors, and universal TTL (`[Parent<T>]`, `[Ttl]`, `[ExpiresAfter]`):**

Declare parent edges with `[Parent<TParent>(OnDelete = ...)]` (`Restrict`, `Cascade`, `SetNull`, or `None`) across any `TKey` combination (`string`, `Guid`, `int`, `long` — [DATA-0176](../decisions/DATA-0176-generic-parent-delete-behaviors-cross-key-edges-and-universal-ttl.md)). Expand selectively in code via `.Include(...)` (`Todo.Where(...).Include(t => t.Project).Relatives(ct)`) or over HTTP via `?with=project,tags`.

Declare portable time-to-live expiration with `[Ttl]` and `[ExpiresAfter]` — enforced consistently across SQLite, Postgres, SQL Server, MongoDB, Redis, and `InMemory` via `TtlWriteStamp`, `TtlReadFilterContributor` (deterministic under `EntityContext.Clock` / `FakeTimeProvider`), and `TtlPurgeService`:

```csharp
public class Session : Entity
{
    [Parent<Customer>(OnDelete = DeleteBehavior.Cascade)]
    public int CustomerId { get; set; }

    [Ttl, ExpiresAfter("24h")]
    public DateTimeOffset ExpiresAt { get; set; }
}
```

`DeleteBehavior.Restrict` refuses parent deletion with `has-children` (`409 Conflict` over HTTP); `KOAN015` prevents `DeleteBehavior.SetNull` on non-nullable foreign keys at compile time.

**Field sensitivity (`[Privileged]`, `[Pii]`/`[Phi]`/`[Pci]`, `[Secret]`):**

Root internal-only fields with `[Privileged]` (plaintext and SQL-indexable, stripped from MCP, SSE, AI, Vector, and Canon), encrypted personal/regulated fields with `[Pii]`/`[Phi]`/`[Pci]` (authorized REST callers only), or encrypted write-only credentials with `[Secret]` (`WirePolicy.WriteOnly`: accepted on write, never echoed on any wire — [SEC-0041](../decisions/SEC-0041-privileged-field-policy-hierarchy-and-wire-redaction.md)).

**Zero-ceremony schema evolution (`[RenamedFrom]` and `TEntity.Schema.Backfill`):**

When renaming a property without breaking reads on existing rows, decorate the property with `[RenamedFrom("OldName")]` (checked at compile time by `KOAN016` for empty or conflicting aliases). Reads automatically fall back to legacy names, `await Todo.Schema.Backfill(batchSize: 500, ct)` migrates stored rows in batches, and `koan.data.schema.aliases`, `koan.data.schema.drift`, and `koan.data.schema.backfill` publish schema state in runtime facts.

**Declarative state machines (`Lifecycle.States`) and transactional-outbox bridges:**

Declare an entity's state transitions, guards, per-verb `access:` gates, state-entry `stamp` actions, and commit-safe `.Emits(...)` / `.EmitsOnRemove(...)` / `.Enqueue<TJob>(...)` bridges inside `Configure()` ([DATA-0178](../decisions/DATA-0178-declarative-entity-state-machine-auto-rest-mcp-verbs-and-commit-safe-bridges.md)). Inside an active durable DB transaction (`EntityContext.Atomic` / `Hold`), `.Emits`, `.EmitsOnRemove`, and `.Enqueue<TJob>` enlist `KoanOutboxEntry` rows in the same transaction (`OutboxOptions` `Koan:Data:Outbox`, flushed via `IKoanOutboxProcessor.FlushPending`) instead of relying only on in-memory callbacks:

```csharp
public class Ticket : Entity, IConfiguredEntity
{
    public TicketStatus Status { get; set; } = TicketStatus.Open;
    public string? Resolution { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }

    public static void Configure() => Lifecycle.States(t => t.Status, s => s
        .Initial(TicketStatus.Open)
        .On("triage", from: TicketStatus.Open, to: TicketStatus.Triaged)
            .Enqueue(ctx => new TriageTicketJob { TicketId = ctx.Current.Id })
        .On("resolve", from: [TicketStatus.Open, TicketStatus.Triaged], to: TicketStatus.Resolved,
            access: "is:agent",
            guard: t => !string.IsNullOrWhiteSpace(t.Resolution),
            stamp: t => t.ResolvedAt = EntityContext.Clock.GetUtcNow())
            .Emits(ctx => new TicketResolved(ctx.Current.Id, ctx.Prior!.Status))
        .On("reopen", from: TicketStatus.Resolved, to: TicketStatus.Open));
}

// Execute a transition in code (atomic hold or CAS retry), or call POST /api/tickets/{id}/resolve
await ticket.Transition("resolve", t => t.Resolution = "Fixed config", ct);
```

Koan automatically enforces `.Initial(...)` and transition guards on every save/patch/batch, projects `POST /api/{entities}/{id}/{verb}` REST routes and `{entity}_{verb}` MCP tools, and dispatches `.Emits` / `.Enqueue` only after commit.

**Lifecycle hooks:**

```csharp
builder.Services.AddKoan(() =>
    Todo.Lifecycle
        .BeforeUpsert(ctx =>
    {
        ctx.Protect(nameof(Todo.Id));
        if (string.IsNullOrWhiteSpace(ctx.Current.Title))
            return ctx.Cancel("Todo must have a title");
        if (ctx.Current.Title.Length > 200)
            return ctx.Cancel("Title too long (max 200 chars)");
        return ctx.Proceed();
    })
        .AfterLoad(ctx =>
        {
            if (ctx.Current.Title != null)
                ctx.Current.Title = ctx.Current.Title.Trim();
        }));
```

**How hooks work:**
1. `AddKoan(...)` owns the plan for this host; no static reset or registrar is required.
2. `ctx.Protect(name)` prevents later handlers from mutating the captured value.
3. `BeforeUpsert` validates before save; `ctx.Cancel(reason)` rejects before persistence.
4. `AfterLoad` formats the materialized application instance without persisting it.

**Usage Scenarios**

- **Bulk imports:** Process CSV files, API responses, or migrations in batches
- **Data validation:** Enforce business rules before persistence
- **Audit trails:** Log changes in `BeforeUpdate` hooks
- **Display formatting:** Auto-trim, capitalize, or format fields after load
- **Protection:** Prevent accidental ID or audit field changes

**Pro tip:** Lifecycle hooks keep business logic close to your data model. No need to remember validation in every controller—define it once in the entity lifecycle.

---

## 6. Bulk Removal: Choosing Your Strategy

**Concepts**

Eventually, you'll need to delete a lot of data—test cleanup, archival, tenant deletion. Koan gives you three strategies:

- **Safe:** Always fires lifecycle hooks (audit trails, cleanup logic)
- **Fast:** Bypasses hooks for 10-250x performance (TRUNCATE, DROP, etc.)
- **Optimized:** Preserves configured remove Lifecycle; otherwise delegates optimization to the provider

Here's the key insight: configured remove Lifecycle makes `Optimized` use the safe per-entity path.
Explicit `Fast` is the only intentional lifecycle bypass.

**Quick decision:**
- Need audit trail or cleanup logic? → **Safe**
- Test cleanup or temp data? → **Optimized** (default)
- Know hooks aren't needed? → **Fast** (explicit)

**Recipe**

Same packages as always. Providers with `DataCaps.Write.FastRemove` (Postgres, SQL Server, MongoDB, SQLite, Redis) support fast strategies.

**Sample**

**Basic removal:**

```csharp
// Default: Optimized (preserves configured remove Lifecycle)
var count = await Todo.RemoveAll(ct);

// Explicit Safe (always fires hooks)
var count = await Todo.RemoveAll(RemoveStrategy.Safe, ct);

// Explicit Fast (maximum performance, no hooks)
var count = await Todo.RemoveAll(RemoveStrategy.Fast, ct);

// Remove from specific partition
var archived = await Todo.RemoveAll(RemoveStrategy.Optimized, "archive", ct);

// Scoped removal via EntityContext
using (EntityContext.Partition("temp-data"))
{
    await Todo.RemoveAll(ct);  // Removes only from temp-data partition
}
```

**Performance comparison (1 million rows):**

| Provider   | Safe       | Fast/Optimized | Implementation              | Speedup |
|------------|------------|----------------|-----------------------------|---------|
| PostgreSQL | ~45 sec    | ~200ms         | `TRUNCATE TABLE`            | 225x    |
| SQL Server | ~38 sec    | ~150ms         | `TRUNCATE TABLE`            | 253x    |
| MongoDB    | ~52 sec    | ~300ms         | Drop + recreate indexes     | 173x    |
| SQLite     | ~25 sec    | ~2 sec         | `DELETE` + `VACUUM`         | 12.5x   |
| Redis      | ~18 sec    | ~800ms         | `UNLINK` (async)            | 22.5x   |

**When to use each:**

```csharp
// ✅ Test cleanup (Optimized is perfect)
[Fact]
public async Task BulkImportTest()
{
    await Todo.RemoveAll(ct);  // Fast cleanup between tests
    var todos = GenerateTestData(1000);
    await todos.Save(ct);
    // ... assertions
}

// ✅ Production tenant deletion (Safe required for audit!)
public async Task DeleteTenant(string tenantId, CancellationToken ct)
{
    using (EntityContext.Partition($"tenant-{tenantId}"))
    {
        // Explicit Safe ensures audit hooks fire
        await Order.RemoveAll(RemoveStrategy.Safe, ct);
        await Customer.RemoveAll(RemoveStrategy.Safe, ct);
        await Invoice.RemoveAll(RemoveStrategy.Safe, ct);
    }
}

// ✅ Known no-audit scenario (Fast for max speed)
public async Task PurgeArchivedLogs(CancellationToken ct)
{
    using (EntityContext.Partition("archive-2023"))
    {
        await Log.RemoveAll(RemoveStrategy.Fast, ct);  // No audit needed
    }
}
```

**Important:** `Fast` explicitly bypasses remove Lifecycle. `Optimized` and `Safe` preserve it when
handlers are configured:

```csharp
builder.Services.AddKoan(() =>
    Order.Lifecycle.BeforeRemove(async ctx =>
        {
            // Log deletion for compliance
            await AuditLog.RecordDeletion(ctx.Current.Id, ctx.Current.CustomerId);
            return ctx.Proceed();
        }));

// ✅ Optimized detects the configured remove Lifecycle and preserves it
await Order.RemoveAll(ct);

// ✅ Safe also guarantees per-entity Lifecycle
await Order.RemoveAll(RemoveStrategy.Safe, ct);

// ⚠️ Fast is an explicit lifecycle bypass
await Order.RemoveAll(RemoveStrategy.Fast, ct);
```

**Usage Scenarios**

- **Test cleanup:** Optimized gives fast resets between tests
- **Production deletion:** Safe ensures audit trails for compliance
- **Archive purging:** Fast for known no-audit scenarios
- **Staging resets:** Optimized for quick environment resets

**Pro tip:** Check `Entity.SupportsFastRemove` to see if your provider supports fast strategies. In-memory and JSON adapters always use Safe (they're already fast).

---

## 7. Context Routing: Partitions, Sources, and Adapters

**Concepts**

So far, everything's been saved to your default data source. But real applications need more:
- **Multi-tenancy:** Isolate tenant data (`tenant-alpha`, `tenant-beta`)
- **Read replicas:** Query analytics sources without touching production
- **Provider mixing:** Cache in Redis, store in Postgres, archive in S3

Koan gives you three routing primitives:
- **Partition:** Logical suffix for multi-tenant isolation (`Todo#tenant-alpha`)
- **Source:** Named configuration pointing to a specific adapter+connection
- **Adapter:** Explicit provider override for one-off scenarios

**Rule:** Use Source XOR Adapter (never both). Partitions work with either.

**Recipe**

Reference adapter packages for each provider you want:
```xml
<PackageReference Include="Sylin.Koan.Data.Connector.Postgres" />
<PackageReference Include="Sylin.Koan.Data.Connector.Mongo" />
<PackageReference Include="Sylin.Koan.Data.Connector.Redis" />
```

Configure sources in `appsettings.json`:

```json
{
  "Koan": {
    "Data": {
      "Sources": {
        "Default": {
          "Adapter": "sqlite",
          "ConnectionString": "Data Source=app.db"
        },
        "Analytics": {
          "Adapter": "postgres",
          "ConnectionString": "Host=analytics-db;Database=reporting"
        },
        "Cache": {
          "Adapter": "redis",
          "ConnectionString": "localhost:6379"
        }
      }
    }
  }
}
```

**Sample**

**Partitions (multi-tenancy):**

```csharp
// Save to tenant-specific partition
using (EntityContext.Partition("tenant-alpha"))
{
    await new Todo { Title = "Alpha's todo" }.Save(ct);
}

using (EntityContext.Partition("tenant-beta"))
{
    await new Todo { Title = "Beta's todo" }.Save(ct);
}

// Query tenant data
using (EntityContext.Partition("tenant-alpha"))
{
    var alphaTodos = await Todo.All(ct);  // Only sees alpha's data
}
```

**Sources (read replicas, analytics):**

```csharp
// Write to production
await new Todo { Title = "Production todo" }.Save(ct);

// Read from analytics replica
using (EntityContext.Source("Analytics"))
{
    var stats = new
    {
        Total = await Todo.Count.Fast(ct),
        Completed = await Todo.Count.Where(t => t.Completed, ct: ct)
    };
}

// Cache frequently accessed data
using (EntityContext.Source("Cache"))
{
    var popularProducts = await Product.Query(
        p => p.ViewCount > 10000,
        ct
    );
}
```

**Adapters (one-off provider overrides):**

```csharp
// Usually you'd use Sources, but adapters work for quick tests
using (EntityContext.Adapter("mongo"))
{
    var mongoTodos = await Todo.All(ct);  // Fetches from MongoDB
}
```

**Nesting contexts:**

```csharp
// Combine routing primitives
using (EntityContext.Source("Analytics"))
using (EntityContext.Partition("cold-archive"))
{
    // Reads from Analytics source, cold-archive partition
    var archivedTodos = await Todo.All(ct);
}
```

**Usage Scenarios**

- **Multi-tenant SaaS:** Isolate customer data via partitions
- **Analytics:** Route read-heavy queries to dedicated replicas
- **Caching:** Store hot data in Redis, cold data in Postgres
- **Testing:** Switch to in-memory adapters for integration tests

**Pro tip:** Partitions are lightweight and fast. Use them generously for tenant isolation, feature flags, or A/B test cohorts.

---

## 8. Transaction Coordination

**Concepts**

Sometimes you need to collect several operations, validate the complete intended set, and dispatch them
from one explicit commit point—creating a project with initial tasks, synchronizing two stores, or
importing a batch of related records.

Koan's ambient transaction support is a deferred coordinator. Operations are tracked in memory and executed
on commit, in the order the application issued them, each under the context it was issued in (tenant, data
axes, source, adapter, partition). When every tracked operation targets one route whose provider declares
`write.atomicCommit` (SQLite does), the commit is one native transaction: the operations land together or
not at all, across entity types, and a failure reports `DataCommitOutcome.NotCommitted` with nothing durable.
On any other shape — two routes, a provider without the token — the commit is sequential
dispatch, not a native or distributed transaction: a later failure can leave the successfully completed
prefix durable, and `TransactionException.CompletedOperationCount` says how long it is, cancellation included
(DATA-0158). A failure before the first operation is dispatched reports `NotCommitted`: on the atomic shape a store
that cannot be provisioned (a `NotSupportedException` from the store included) or a native transaction that cannot
begin, on either shape a route that cannot be resolved. On the sequential shape a store is provisioned inside the first
operation, so a store that cannot be provisioned there reports `Unknown` with no completed operation. `Unknown` is
reserved for a failure of the native commit itself or of sequential dispatch, where some work may have landed
(DATA-0161).

Inside the scope, single and collection `Save`/`Remove` (`items.Save()`, `items.Remove()`, `Todo.Remove(ids)`,
`SaveReplacing`) defer until `Commit`. Every other write refuses before it writes, because it cannot wait:
`DeleteAll`, `RemoveAll` (every strategy), `Patch`, `Batch().Save()`, instructions, `Insert`, outcome verbs,
conditional writes, and `Copy`/`Move`/`Mirror`. Run those outside the transaction (DATA-0131).

**Key features:**
- Explicit commit point, with optional auto-commit on dispose
- Named transactions for telemetry correlation
- One native transaction across entity types on a route that commits atomically; required on demand
- Can sequence work across different adapters without claiming atomicity

**Recipe**

Transaction support composes with `Koan.Data.Core`, so there is nothing to register. Settings bind
from `Koan:Data:Transactions`:

```json
{
  "Koan": {
    "Data": {
      "Transactions": {
        "HoldLimit": "00:00:20",
        "MaxTrackedOperations": 10000,
        "AutoCommitOnDispose": false
      }
    }
  }
}
```

**Sample**

**Disposing does not commit by default.** Before commit starts, pending work persists only on an explicit
`Commit`: an exception escaping the block causes scope disposal to discard the undispatched operations.
Once commit starts, however, completed operations cannot be rolled back by this coordinator.

```csharp
using (EntityContext.Transaction("create-project"))
{
    var project = new Project { Name = "My Project" };
    await project.Save(ct);

    var task1 = new Task { ProjectId = project.Id, Title = "Setup" };
    var task2 = new Task { ProjectId = project.Id, Title = "Configure" };

    await task1.Save(ct);
    await task2.Save(ct);

    await EntityContext.Commit(ct);   // without this, the block discards all three
}
```

Set `AutoCommitOnDispose` to `true` where disposing the scope should dispatch its tracked work. It is off
by default so the application must name the commit point. `Dispose` cannot tell how the block exited, so
auto-commit also dispatches when an exception leaves the block; call `Commit` explicitly where an exception
must discard the work. A failed auto-commit throws its `TransactionException` from `Dispose`. This option
changes when dispatch begins; it does not add atomicity.

**Discarding pending work after a validation failure:**

```csharp
using (EntityContext.Transaction("batch-import"))
{
    var imported = new List<Product>();

    foreach (var item in importData)
    {
        var product = new Product { Name = item.Name, Price = item.Price };
        await product.Save(ct);
        imported.Add(product);
    }

    var duplicates = imported.GroupBy(p => p.Name).Where(g => g.Count() > 1);
    if (duplicates.Any())
    {
        await EntityContext.Rollback(ct);
        throw new InvalidOperationException("Duplicate product names detected");
    }

    await EntityContext.Commit(ct);
}
```

**Requiring one native transaction:**

A writer that must commit several entity types per command, or nothing, asks for the guarantee. The scope
then refuses, with the correction, the first operation that cannot join one native transaction — a second
route, a provider that does not declare `write.atomicCommit`, a vector save — before anything is held:

```csharp
using (EntityContext.Transaction("writer", TransactionGuarantee.Atomic))
{
    await order.Save(ct);
    await line.Save(ct);
    await EntityContext.Commit(ct);   // BEGIN IMMEDIATE … COMMIT on the one SQLite route, or nothing
}
```

On a route that cannot give it, the first `Save` throws `NotSupportedException`: "Transaction 'writer'
requires an atomic commit (TransactionGuarantee.Atomic), but route 'Default' on provider 'json' cannot
commit atomically: the provider does not declare 'write.atomicCommit'. Route the scope to a provider that
does (SQLite declares it), or use TransactionGuarantee.Coordinated, which dispatches sequentially and can
leave a durable prefix." `EntityContext.CurrentTransaction.Capabilities` carries `TxCaps.Local` for such a
scope and not for a coordinated one.

**Holding the transaction from the start of the scope:**

A deferred scope cannot read its own writes, and a read inside it can be overtaken before it commits. A scope that decides
from what it reads holds the transaction from its start instead
([DATA-0166](../decisions/DATA-0166-a-scope-can-hold-a-native-transaction-from-its-start.md)):

```csharp
using (await EntityContext.Hold("reply", ct))
{
    var topic = await Topic.Get(topicId, ct);       // no other writer can change this now
    var result = await new Post { TopicId = topicId, Sequence = topic!.Posts + 1 }.SaveWithOutcome(ct);
    topic.Posts++;
    await topic.Save(ct);
    await EntityContext.Commit(ct);
}
```

| Inside a deferred scope | Inside a hold |
|---|---|
| Save and Remove wait for `Commit` | every write acts when it is issued |
| a read sees committed state | a read sees the scope's own writes |
| `SaveWithOutcome`, `Insert`, conditional writes, batches, instructions refuse | they run inside it, and a receipt reports `NotCommitted` until `Commit` |
| a lifecycle handler and a unique index act at `Commit` | they act at the save, and the scope can go on after a conflict |
| other writers are kept out only while `Commit` runs | other writers wait from the start of the scope, in another process too |
| a role, member or overwrite change refuses | it joins, and its cache invalidation and after-events wait for the commit ([SEC-0036](../decisions/SEC-0036-a-role-change-joins-a-hold.md)) |

Awaiting `Hold` waits at most the store's busy timeout behind other writers, then throws `TransactionException` with
`NotCommitted`; nothing was written, so the command can be tried again. Every other writer of the store waits while
a hold lasts, so do no slow work inside one. Past `Koan:Data:Transactions:HoldLimit` (20 seconds) it rolls back, and every
later operation and the commit report `NotCommitted`. Await `Hold` in the method that uses the scope, because an ambient
context does not survive an async method's return. Name another route with `EntityContext.Source` before `Hold`. A route
that cannot hold a transaction refuses, naming `write.heldTransaction`, rather than quietly deferring.

**Atomic scopes, portable commands, `[Command]` endpoints, and typed `Entity.Mutate`:**

Use `EntityContext.Atomic` ([DATA-0177](../decisions/DATA-0177-entity-context-atomic-portable-commands-auto-command-endpoints-and-mutate.md)) when a multi-step block should open a native `Hold` on capable stores (SQLite, Postgres) and fall back cleanly to a coordinated deferred `Transaction` on non-hold stores (`MongoDB`, `Redis`, `InMemory`), auto-committing on return and rolling back on refusal or exception:

```csharp
await EntityContext.Atomic(async token =>
{
    var topic = await Topic.Get(topicId, token);
    topic!.Posts++;
    await topic.Save(token);
    await new Post { TopicId = topicId, Body = "hi" }.Save(token);
}, ct: ct);
```

For reusable write operations:
- Implement `IPortableCommand<TResult>` (or call `cmd.SendPortable(ct)`) when the command must work across both held-transaction stores and non-held stores (whereas plain `ICommand<T>.Send(ct)` keeps its strict `write.heldTransaction` requirement).
- Decorate an `ICommand<TResult>` record with `[Command("POST /api/orders/{OrderId}/refund")]` (and optionally `[Access(...)]` / `[Mcp("...")]`) to auto-project a REST endpoint (with `Idempotency-Key` replay protection) and MCP tool with zero controller boilerplate.
- Use `Entity.Mutate(id, m => ...)` (`Set`, `Inc`, `Append`, `RemoveItem`) for race-safe counter/collection updates using native `Hold` or bounded `[Version]` CAS retries:

```csharp
await Post.Mutate(postId, m => m.Inc(p => p.Views, 1).Append(p => p.Tags, "featured"), ct);

// Create the row on first touch instead of a Get + Insert + Mutate retry loop; SetIfDifferent and When write
// nothing when the row already holds the value (DATA-0185):
await PostStats.MutateOrInsert(postId, id => new PostStats { Id = id }, m => m.Inc(s => s.Views), ct);
await Post.Mutate(postId, m => m.SetIfDifferent(p => p.Title, "Launch notes"), ct);
```

`[SoftDelete]` is also enforced in `DeleteIf` (`ConditionalDelete`), and `[Version]` optimistic concurrency tokens are enforced and advanced uniformly across `UpsertMany` and `Batch().Save()`.

**Sending a write as a value:**

A command is a hold with an answer behind it, in the sender's own flow
([DATA-0167](../decisions/DATA-0167-an-application-sends-a-write-as-a-value.md)):

```csharp
public sealed record Reply(string TopicId, string Body) : ICommand<Post>
{
    public static readonly Reason NoTopic = Reason.Absent("No Topic has this Id.");

    public async Task<Outcome<Post>> Run(CancellationToken ct)
    {
        if (await Post.Get(TopicId, ct) is not { } topic) return new Outcome<Post>.Refused(NoTopic);
        var post = await new Post { ParentId = topic.Id, Body = Body }.Save(ct);
        await new Event { Seq = await Event.Log.Next(ct), PostId = post.Id }.Save(ct);
        return new Outcome<Post>.Done(post);
    }
}

switch (await new Reply(topicId, "hi").Send(ct))
{
    case Outcome<Post>.Done { Result: var post }: ...
    case Outcome<Post>.Failed { Landed: DataCommitOutcome.Unknown }: ...
}
```

| Outcome | Means |
|---|---|
| `Done(result)` | it committed |
| `Refused(reason)` | it was refused, and the reason says what kind of refusal it is |
| `Failed` | what only `Send` says, with `Landed` and `Cause`. `NotDispatched`: it never ran. `NotCommitted`: nothing landed. `Unknown`: the native commit itself failed |

| A reason | Means |
|---|---|
| `Reason.Invalid(text)` | a value the sender gave cannot be taken |
| `Reason.Invalid(field, text)` | the same, about one wire field, which a route's `this.Answer` carries under `errors` |
| `Reason.Absent(text)` | what it acts on is not there, for this sender |
| `Reason.Gated(text)` | this sender may not, or not now |
| `Reason.Gated(word, text)` | the same, with a stable word a client branches on; a route's `this.Answer` carries it as the problem's `word` |
| `Reason.Conflict(text)` | it disagrees with what is there |
| `Reason.Conflict(word, text)` | the same, with a word that tells it from another conflict |

Declare a reason's kind once, where the reason is defined. Code below the command that has no `Outcome<T>` to return throws `new Refusal(reason)`. `Send`'s token ends the wait and the command, and the outcome
says which: nothing cuts a commit short. Whoever asks for a write sends it, in their own flow, and a read sends none. A number comes from `Sequence.Of<Event>(e => e.Seq)`,
over a column carrying `[Index(Unique = true)]`, and has no gap in what commits, across processes too. Work that must follow the commit registers
`EntityContext.UncommittedScope.AfterCommit` inside the command, and a fact other code acts on is an Entity event.

A command runs in its sender's partition, source and tenant, and commands take turns in arrival order, with every other hold of the store. A sender waits at most the busy
timeout and is then told `NotDispatched`, so raise `Koan:Data:Sqlite:BusyTimeout` if a burst that long is normal. A route with no holds is refused at the send, and so is a
send inside a transaction scope. A command does no network, since every other writer waits while it runs. `Commit` and `Rollback` refuse inside it. Make the tables it writes
exist at boot, as for any hold. A sequence refuses an entity a read scope such as soft delete hides rows of.

A reader follows what has committed through the sequence's head
([DATA-0169](../decisions/DATA-0169-a-sequence-has-a-committed-head-and-a-hold-runs-by-one-clock.md)):

```csharp
var seen = await Event.Log.Head(ct);                                    // before a page reads, so it never runs ahead of what committed
seen = await Event.Log.WaitPast(seen, TimeSpan.FromSeconds(25), ct);    // a live stream's loop: a commit here wakes it, the bound bounds it
```

Each hold that commits raises the head before its sender is answered. Another process's commit reaches a waiting reader at the wait's bound, when the wait reads
the store once; a head nobody waits on learns of none. Both refuse inside a hold, where `Highest` is the read, and wherever the column is read from anything but
the entity's default store: a source, an adapter, a partition, a container a name particle names, or an entity with an equality field such as a tenant's.

A command reads the time from `EntityContext.Clock`, the clock its hold runs by, and carries no time of its own: a test or a seed names one for a send with
`await new Reply(topicId, "hi").Send(clock, ct)`, and every other send runs by the host's registered `TimeProvider`, or the system's. Outside a hold the accessor is
the host's. The `[Timestamp]` stamp stays on the system clock.

**Cross-adapter coordination:**

```csharp
using (EntityContext.Transaction("sync-cache-and-db"))
{
    await userData.Save(ct);

    using (EntityContext.Source("Cache"))
    {
        await userCache.Save(ct);
    }

    await EntityContext.Commit(ct);
}
```

**Checking transaction status:**

```csharp
if (EntityContext.InTransaction && EntityContext.CurrentTransaction is { } transaction)
{
    logger.LogInformation(
        "Transaction tracking {Count} operations",
        transaction.TrackedOperationCount);
}
```

**Usage Scenarios**

- **Multi-step creation:** Projects with initial tasks, orders with line items
- **Pre-commit validation:** Inspect the intended set, then discard it before any dispatch
- **Cross-adapter sync:** Sequence primary + backup writes with explicit recovery for partial completion
- **Batch imports:** Defer dispatch until application validation is complete

**Important notes:**

⚠️ **Atomic on one route only:** on one route whose provider declares `write.atomicCommit`, the commit is one
native transaction and a failure leaves nothing durable. Across routes or providers, Koan provides sequential
deferred execution with error reporting, not a distributed transaction: if operation A completes and
operation B fails, A remains durable, and `Rollback` can discard only work that has not yet been dispatched.
`TransactionGuarantee.Atomic` turns the first shape into a requirement and refuses the second.

⚠️ **Need atomic writes for one Entity root elsewhere?** On a provider that advertises native atomic batch
support, use `Entity.Batch().Save(new BatchOptions(RequireAtomic: true))`.

⚠️ **No nested transactions:** Attempting to nest throws `InvalidOperationException`.

⚠️ **Non-deferrable operations refuse inside a transaction:** `DeleteAll()`, `RemoveAll()`, `Patch`, batches,
instructions and transfers throw `NotSupportedException` or `InvalidOperationException` before writing.

⚠️ **Memory tracking:** For huge batches (10,000+ ops), break into smaller transactions to avoid memory pressure.

**Pro tip:** Use the ambient coordinator for deferred sequencing and pre-commit validation. If the business
invariant requires all-or-nothing durability, choose a qualified atomic batch or redesign the invariant
as one aggregate until a native multi-Entity transaction seam is available.

---

## 9. Advanced Transfers: Copy, Move, Mirror

**Concepts**

Moving data between partitions, sources, or adapters is common: archiving old records, hydrating analytics databases, migrating tenants. Hand-written loops are error-prone and verbose.

Koan's transfer DSL provides declarative copy, move, and mirror operations:
- **Copy:** Duplicate entities to another context
- **Move:** Copy bounded pages, then delete only identities whose destination batch returned an exact receipt
- **Mirror:** Make one side authoritative (`Push`, `Pull`: the replica's rows the authoritative side no longer
  selects are deleted, within the predicate), or reconcile both sides (`Bidirectional`: each side receives what only
  the other holds, overlaps follow the conflict policy, and nothing is deleted, so a row removed on one side returns)

**Recipe**

Latest `Koan.Data.Core` (transfer builders in `Koan.Data.Core.Transfers`). Use
`Koan.Data.Abstractions.Annotations` for `[Timestamp]` conflict resolution.

**Sample**

**Copy (duplicate to another partition):**

```csharp
// Copy completed todos to archive partition
await Todo.Copy(t => t.Completed)
    .To(partition: "archive")
    .Batch(500)
    .Audit(batch => logger.LogInformation("Archived {Count} todos", batch.BatchCount))
    .Run(ct);
```

**Move (transfer then delete):**

```csharp
// Move old todos from hot storage to cold
await Todo.Move()
    .From(partition: "hot")
    .To(adapter: "postgres", partition: "cold")
    .Batch(500)
    .Run(ct);
```

**Mirror (bidirectional sync):**

```csharp
// Keep transactional and reporting databases in sync
await Todo.Mirror(mode: MirrorMode.Bidirectional)
    .To(source: "Analytics")
    .Conflict(MirrorConflict.Latest)
    .Batch(500)
    .Run(ct);

// Push production records to analytics
await Todo.Mirror(mode: MirrorMode.Push)
    .To(source: "Analytics")
    .Run(ct);
```

**Filtered transfer:**

```csharp
// Copy only important todos
await Todo.Copy(todo => todo.Important)
    .To(partition: "priority")
    .Batch(500)
    .Run(ct);
```

**Inspecting results:**

```csharp
var result = await Todo.Move()
    .From(partition: "temp")
    .To(partition: "archive")
    .Run(ct);

logger.LogInformation(
    "Copied {Copied}, Deleted {Deleted}, Warnings: {Warnings}",
    result.CopiedCount,
    result.DeletedCount,
    result.Warnings.Count
);

// Check for conflicts (Mirror overlaps; Move rows changed by another writer while moving)
if (result.HasConflicts)
{
    foreach (var conflict in result.Conflicts)
    {
        logger.LogWarning(
            "Conflict on {Id}: {Reason}",
            conflict.Id,
            conflict.Reason
        );
    }
}
```

On a `[Version]` Entity, add `.GuardVersions()` to a `Move` so a destination row already at an equal or newer
version is not overwritten; a move removes a source row only while it still holds the copied version, and leaves a
concurrently mutated row in place as a conflict. `.DeferOnTransactionCommit()` runs a move started inside an open
transaction after it commits, and not at all on rollback
([DATA-0185](../decisions/DATA-0185-version-fenced-moves-subpartitions-and-exact-bootstrap-import.md)).

**Usage Scenarios**

- **Test data:** Copy production data to staging for realistic tests
- **Archival:** Move old records to cold storage on schedule
- **Analytics:** Mirror transactional data to reporting databases
- **Migrations:** Transfer data between adapters during provider changes

`Batch(...)` is one portable bound: it limits each provider candidate page, each destination mutation,
and each deferred identity-delete batch. An adapter must prove provider-side paging and ordering before
the first source query. A returned destination or delete count must exactly match its admitted batch;
an ambiguous exception is surfaced and never replayed. A string-, Guid-, int- or long-keyed Entity on a bounded
provider streams in identity order, each page continuing after the last identity read, so a row present for the
whole read is copied exactly once while other writers change the source; an Entity with any other key is read with
one materialized query, and the result's `Warnings` say so. `ReadCount`, `CopiedCount` and `DeletedCount` are
64-bit (DATA-0151).

An axis left out of `From()` or `To()` inherits the ambient `EntityContext`; an empty one names its base value:
`source: ""` is the default source and `partition: ""` the base partition. Naming a source or an adapter names the
route, so the other of the two is not inherited: `To(adapter: "mongo")` inside `EntityContext.Source("Preview")`
reaches MongoDB's default store, and `From(source: "", partition: "")` reads the base set under any ambient scope
([DATA-0153](../decisions/DATA-0153-transfer-endpoints-can-name-the-base-set.md)).

An endpoint that names a source the routing authority no longer stands behind is refused before anything is read.
After a cutover, `source: "Default"` reaches the retired store, so a transfer naming it throws; leave the source unset
for the active default. Under a Database-mode axis (database per tenant), naming a source other than the one the scope
routes to would carry rows out of the tenant's database, so it needs `.AcrossDatabaseRoutes()`, and a run that crosses
records a runtime fact ([DATA-0154](../decisions/DATA-0154-a-transfer-endpoint-stays-inside-the-routing-authority.md)).

Endpoints are compared as the physical places they reach, not as written. `From(source: "Default").To()`, a
source name in another letter case, a source that shares the default connection (`ConnectionString: auto` or the
provider-wide connection), a partition spelled in another case (a partition is one name however it is cased, on every store), or a
`To()` that inherits the ambient partition can all be the container the transfer reads. A `Move` or `Mirror` over such
a pair throws before reading anything; a `Copy` writes nothing and reports it in `Warnings`
([DATA-0125](../decisions/DATA-0125-transfer-endpoints-are-compared-as-physical-places.md)). A declared source with
no connection at all is refused on its first operation
([DATA-0126](../decisions/DATA-0126-a-declared-source-owns-its-connection.md)). Two connections spelled differently
(`localhost` and `127.0.0.1`, a path prefix, a link) can still be one store, so a `Move` between two stores of one
provider runs only when the adapter proves them apart from the stores themselves: SQLite by file locks, PostgreSQL by an
advisory lock, MongoDB by the answering process, InMemory by source. Otherwise the `Move` is refused; a `Copy` still
runs ([DATA-0143](../decisions/DATA-0143-a-move-needs-proof-its-endpoints-are-different-stores.md)). First, though,
each store is asked for its marker, a random id Koan keeps in a reserved `__koan_store` table, collection or file
where the source may create tables: SQLite, PostgreSQL, MongoDB, JSON and InMemory read the same marker exactly when
they are one store, which settles a pair the locks cannot, such as a SQLite URI or two JSON directories
([DATA-0148](../decisions/DATA-0148-every-store-holds-a-koan-store-marker.md)).

Move journals confirmed identities in delete-on-close bounded records, so it does not retain the selected
dataset in application memory or mutate an offset-paged source while reading it. Before deleting, it re-reads
each copied row from the source: a row another writer changed after it was copied is kept and listed in
`Conflicts`, and a row already removed is reported in `Warnings` and not counted. Run the Move again to carry a
newer version. A delete that removes fewer rows than asked (another writer got there first) is reported in `Warnings`
and the Move finishes its other batches. A Move is not atomic: the copy completes before the first delete, so a
process that stops in between leaves the rows in both places, and the journal does not survive the process. Running
the Move again is safe, because the destination write is an upsert and only unchanged rows are deleted. Use Jobs and an
application-owned checkpoint when work must survive process failure or resume across runs.

For a `[SoftDelete]` Entity a transfer reads what the caller sees, so soft-deleted rows travel only inside
`WithDeleted()`, and then they arrive soft-deleted. A `Move` removes the rows it moved from the source physically;
`TransferFidelity.Semantic` removes them as `Remove` does and reports the tombstones it left
([DATA-0155](../decisions/DATA-0155-transfers-carry-soft-delete-state-and-a-move-removes-what-it-moved.md)).

A transfer carries rows exactly by default
([DATA-0149](../decisions/DATA-0149-transfers-carry-stored-values-exactly-by-default.md)): each row arrives with the
values it was stored with, `[Timestamp(OnSave = true)]` included, and no Load, Upsert or Remove lifecycle or
registered write stamp runs for the transfer's reads and writes. A row without an identity is still given one.
Tenancy, source policy, storage guards, field transforms, the Move proof and the receipts still apply, and the
transfer reads and writes only inside the caller's tenant and scope. Archiving with `Move` therefore keeps the rows'
last-modified values, and a bidirectional `Mirror` that has converged writes nothing on the next run.

When the destination should see each row as a fresh Save (hooks run, OnSave stamps take the transfer time), ask for it:

```csharp
await Todo.Copy().To(partition: "staging").Fidelity(TransferFidelity.Semantic).Run(ct);
```

**Pro tip:** `.Audit()` reports destination write batches and a final summary. It is observability,
not a checkpoint or resume token.

---

## 10. Streaming Workloads and Integration

**Concepts**

For large datasets or long-running operations, use a qualified Entity stream for an explicit
business operation, or Jobs when the work needs durable execution and retry.

**When to use:**
- **Entity stream:** Apply an application-owned, business-named operation with consumer-paced reads
- **Jobs:** Scheduled nightly transfers, archival, or DR sync

**Recipe**

Add only the pillar package that owns the capability you need:

```bash
dotnet add package Sylin.Koan.AI
dotnet add package Sylin.Koan.Jobs
```

**Sample**

**Embedding lifecycle for ordinary writes:**

```csharp
[Embed(Async = true)]
public class Recommendation : Entity
{
    public string Content { get; set; } = "";
}

await recommendation.Save(ct); // persistence schedules embedding through Entity Lifecycle
```

**Explicit finite-set backfill:**

```csharp
var stale = await Recommendation.Query(
    recommendation => recommendation.NeedsReindex,
    ct);

var result = await EmbeddingMigrator.ReEmbed(stale, batchSize: 200, ct: ct);
if (!result.Success)
{
    logger.LogWarning(
        "Re-indexed {Succeeded}/{Total} recommendations",
        result.SuccessfulEntities,
        result.TotalEntities);
}
```

`ReEmbed` reports operation outcomes and does not imply collection atomicity or retry. Use
`ReEmbedAll<T>` for an intentional whole-collection model transition.

**Job for nightly archive:**

```csharp
public class ArchiveOldTodosJob
    : Entity, IKoanJob<ArchiveOldTodosJob>
{
    public DateTimeOffset Cutoff { get; init; }

    public static async Task Execute(
        ArchiveOldTodosJob job,
        JobContext context,
        CancellationToken ct)
    {
        await Todo.Move(todo => todo.Completed && todo.CompletedDate < job.Cutoff)
            .From(partition: "active")
            .To(partition: "archive")
            .Run(ct);

        await context.Progress(1, "Archive complete");
    }
}

await new ArchiveOldTodosJob
{
    Cutoff = DateTimeOffset.UtcNow.AddDays(-90)
}.Job.Submit(ct: ct);
```

**Usage Scenarios**

- **AI lifecycle and migration:** Embed ordinary saves automatically; make explicit backfills observable
- **Nightly transfers:** Archive old data, sync replicas
- **Scheduled workflows:** Run transfers from Jobs; checkpoint and resume policy remains application-owned

---

## 11. AI and Vector Extensions

**Concepts**

Index entities by meaning and query them by intent. The `Entity.Ai` gateway — delivered by
`Sylin.Koan.Data.AI` — embeds, searches, and loads over the entity's declared vector space;
vector providers such as Weaviate and Qdrant hold the index. The same `Entity` patterns apply.

**Recipe**

```powershell
dotnet add package Sylin.Koan.Data.AI
dotnet add package Sylin.Koan.Data.Vector.Connector.Weaviate
```

**Sample**

```csharp
using Koan.AI;              // Ai.Embed lives here
using Koan.Data.AI;         // the Entity.Ai gateway and [Embed] live here
using Koan.Data.Vector;     // Vector<T> lives here

public class MediaItem : Entity
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
}

// Store a vector for one entity, computed with the configured embedding model:
var media = await MediaItem.Get(mediaId, ct);
await Vector<MediaItem>.Save(media.Id, await Ai.Embed($"{media.Title}\n\n{media.Description}", ct), ct);

// Semantic search - one call embeds the query, finds the nearest vectors, loads the entities:
var similar = await MediaItem.Ai.Search("underwater footage", s => s.Top(10), ct);
```

**For full AI/Vector guidance:** See [AI & Vector How-To](ai-vector-howto.md)

---

## 12. Troubleshooting

### Symptom: N+1 query performance issues

**Cause:** Loading entities one-by-one in a loop
**Solution:** Use batch retrieval: `await Entity.Get(ids, ct)`
**Prevention:** Code review checklist: "Any loops fetching entities? Can we batch?"

### Symptom: Out of memory during large queries

**Cause:** Loading millions of records with `.All()` or `.Query()`
**Solution:** Stream instead: `AllStream(batchSize: 500, ct)` or `QueryStream()`
**Prevention:** Ask: "Could this dataset grow unbounded?" Then check the `koan.data.read.plan` fact: only
`store-judged` means the store bounded every batch; `koan-judged` names what the store could not do and how to
correct it.

### Symptom: Slow pagination on large tables

**Cause:** Using `Count.Exact()` for every page load
**Solution:** Switch to `Count.Fast()` for pagination UI
**Prevention:** Reserve `Exact` for business-critical counts

### Symptom: RemoveAll() doesn't fire hooks

**Cause:** Default `Optimized` strategy uses `Fast` on capable providers
**Solution:** Use explicit `RemoveStrategy.Safe` when hooks required
**Prevention:** Audit lifecycle hooks—if BeforeRemove does important work, always use Safe

### Symptom: Transaction doesn't rollback across adapters

**Cause:** The ambient scope is a deferred sequential coordinator, not a native or distributed transaction
**Solution:** Inspect the `TransactionException` receipt, then recover the completed prefix idempotently
**Prevention:** Use the coordinator only where partial completion is acceptable; use a qualified atomic batch for one Entity root

### Symptom: "Client evaluation" warnings in logs

**Cause:** Provider doesn't support server-side LINQ for your query
**Solution:** Simplify query or switch to provider with LINQ support (Postgres, Mongo)
**Prevention:** Test queries against production-like data volumes

### Symptom: Partition data leaking between tenants

**Cause:** Forgot to set `EntityContext.Partition()` before query
**Solution:** Use middleware or filters to set partition automatically
**Prevention:** Add integration tests validating partition isolation

### Symptom: Polymorphic Entity hierarchy uses mismatched base types

**Cause:** A variant should inherit directly from the shared root (`Media : Entity`, `Anime : Media`) when sharing one repository, or directly from `Entity` when each type owns a separate set.
**Solution:** Declare the root as `Media : Entity` and the variant as `Anime : Media` (see Section 1, "Sharing Shape Across Entities").
**Prevention:** Inherit from the root for a shared polymorphic set; inherit directly from `Entity` when each type should own a separate set.

---

## Write-If-Changed Upserts

**Concept:** By default, `Upsert` always writes to the store and runs `AfterUpsert`, even when the
incoming data is byte-identical to what is already stored. This is correct for most scenarios. When
Lifecycle consumers perform expensive follow-up work, an unchanged re-crawl can create needless
work. `UpsertIfChanged` compares first and enters the normal Upsert/Lifecycle path only when the model
differs from its stored value.

**Semantics:**
- The current stored application value and caller's model are compared before Lifecycle.
- If they are byte-identical, persistence and all Upsert Lifecycle phases are skipped; the method returns `false`.
- If they differ, the normal canonical `Upsert` runs, including cancellation and all configured handlers.
- If the entity is new (no prior exists), or if the serialization fails for any reason, the write always proceeds (safe fallback).
- The method returns `true` when written, `false` when skipped.

**Recipe:**

```csharp
// opt in -- call instead of Upsert when skipping no-op writes matters
var written = await Article.UpsertIfChanged(article);
if (written)
{
    // downstream events were fired, cache was invalidated, etc.
}

// partition-aware variant
var written = await Article.UpsertIfChanged(article, tenantPartition);
```

**When to use:**
- Crawlers or sync pipelines that re-emit every record even when unchanged.
- Event-driven consumers where `AfterUpsert` triggers expensive fan-out (cache invalidation, notifications, indexing).
- High-frequency polling loops where most updates are no-ops.

**When NOT to use:**
- When `AfterUpsert` must always fire regardless of content (e.g., heartbeat updates, explicit re-triggers).
- When the entity has fields the serializer cannot capture faithfully (custom converters, computed properties set externally). In that case, `Upsert` is the safe default.

**Cost:** `UpsertIfChanged` always loads the prior before deciding whether to enter Lifecycle and write.
This is one extra read per call. On hot paths that almost always write, prefer `Upsert`.

---

## Next Steps

You've learned the fundamentals—from simple saves to capability-qualified streaming and transactions.
Here's where to go next:

**Immediate next actions:**
1. Try batch retrieval in your next API endpoint (replace loops with `Entity.Get(ids)`)
2. Add Fast counts to your dashboard (see the 1000x speedup)
3. On a qualified adapter, stream the Entity source for your next large export

**Explore related capabilities:**
- **Semantic search?** → [AI & Vector How-To](ai-vector-howto.md) (embeddings, hybrid search)
- **Multi-source deduplication?** → [Canon Capabilities](canon-capabilities-howto.md) (aggregation, identity graphs)
- **Partial updates?** → [Patch Capabilities](patch-capabilities-howto.md) (RFC 6902, merge-patch)

**Real-world examples:**
- `samples/journeys/GardenCoop/01-GardenJournal` - sensor binding and watering-reminder automation
- `samples/journeys/GardenCoop/02-LocalDiscovery` - the same application plus local Entity embedding and vector search

**Keep exploring:**
- Combine provider-bounded Entity streams with durable Jobs for large migrations
- Add lifecycle hooks to enforce business rules
- Use context routing for multi-tenant isolation

When in doubt, remember: Koan's entity-first patterns keep your code declarative, provider-agnostic, and ready to scale. Start simple, add complexity only when you need it.

**Streaming validation:** SQLite, PostgreSQL, SQL Server, CockroachDB, MongoDB, and Couchbase qualify;
InMemory, JSON, and Redis fail closed before query or yield.
