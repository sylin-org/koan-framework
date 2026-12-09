---
type: REFERENCE
domain: data
title: "Persist and query business state"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-08-06
  status: verified
  scope: Entity grammar, provider choice, query cost, relationships, lifecycle, and correction paths
---

# Persist and query business state

Use Koan Data when an application needs to store, find, relate, page, or process business objects.
Application code works with its own Entity types; the referenced connector owns the physical store,
its schema, and its own registration. The ordinary application path carries no persistence plumbing
at all.

## Smallest useful result

Add the application bundle and one durable provider:

```powershell
dotnet add package Sylin.Koan.App
dotnet add package Sylin.Koan.Data.Connector.Sqlite
```

Keep the normal Koan bootstrap:

```csharp
using Koan.Core;   // AddKoan()

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();

var app = builder.Build();
await app.RunAsync();
```

Then model and use business state directly:

```csharp
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Done { get; set; }
}

var todo = await new Todo { Title = "Ship one useful thing" }.Save(ct);
var same = await Todo.Get(todo.Id, ct);
var open = await Todo.Query(item => !item.Done, ct);
await todo.Remove(ct);
```

Referencing SQLite makes the connector available. `AddKoan()` discovers it, elects it, creates the
default local schema on first use, and exposes the same Entity operations to application code,
generated REST controllers, and generated MCP tools.

When an application must let an operator choose among its referenced connectors before activation,
use the [installed-provider setup surface](provider-setup.md) to list provider-owned fields and test
candidate settings without changing the active source.

## The application vocabulary

| Need | Use | Cost signal |
|---|---|---|
| One known Entity | `Todo.Get(id, ct)` | Keyed lookup |
| A filtered, sorted, or partitioned scope | `Todo.Where(...).Sort("-dueAt").InPartition("inbox")` (`EntityScope<T>`) | Composes `Where`, `InPartition`, `Sort`, `Include`, `Select` (`EntityProjectionScope<T, TResult>`), `Exists`, `Sum`/`Avg`/`Min`/`Max`, `Relatives`, `Page`, `FirstPage`, `Stream`, `First`, `Count`, `Search`, `SearchScored`, and `Remove` without allocating until awaited |
| One UI or API page | `Todo.FirstPage(size, ct)` or `Todo.Page(number, size, ct)` | Caller supplies the bound |
| A list a reader continues, page after page | `Todo.Page(Keyset<Todo>.By(o => o.OrderByDescending(t => t.DueAt)), after, size, ct)` → `Items`, `Next` | One range of the order per page; nothing counted; Koan judges it where the store cannot, refused then only when `.Required()` ([DATA-0170](../../decisions/DATA-0170-a-list-continues-from-one-sealed-keyset-cursor.md)) |
| A large sequential workload | `Todo.AllStream(...)`, `Todo.QueryStream(...)`, or `Todo.Where(...).Stream(...)` | Only on a provider that proves bounded paging |
| Create or update | `entity.Save(ct)` | One logical write |
| Create without replacing an existing identity | `entity.Insert(ct: ct)` | Qualified native insertion; conflict leaves the stored row unchanged |
| Replace the revision the caller observed | `entity.ReplaceIf(stored => stored.Revision == expected, ct: ct)` | Qualified native conditional replacement; never creates a missing row |
| Read-modify-write under contention | `Todo.Mutate(id, m => m.Inc(t => t.Count), ct)` | Hold or `[Version]` CAS retry loop; no write when nothing changed (`SetIfDifferent`, `When`) |
| Create on first touch, then mutate | `Todo.MutateOrInsert(id, id => new Todo { Id = id }, m => m.Inc(t => t.Count), ct)` | Hold, or conflict-aware insert plus `[Version]` CAS retry ([DATA-0185](../../decisions/DATA-0185-version-fenced-moves-subpartitions-and-exact-bootstrap-import.md)) |
| Load pre-computed rows exactly as given | `Todo.Import(rows, ct)` | One bulk upsert that keeps `[State]`, timestamps, and `[Version]` as supplied; validation, transforms, and read-only storage still apply |
| Value counts for a filter sidebar | `Todo.FacetCounts(baseFilter, dimensions, selections, ct)` | Materializes every matching row and counts in memory; see [facet counts](#count-facet-values) |
| Delete one, a key set, or a scope | `entity.Remove(ct)`, `Todo.Remove(ids, ct)`, or `Todo.Where(...).Remove(ct)` | Bounded multi-key removal across `string`/`Guid`/`int`/`long` keys (`DATA-0174`) |
| A finite batch | `Todo.UpsertMany(items, ct)` or `Todo.Batch()...` | Atomicity depends on the provider capability; `[Version]` advances natively on initial inserts and runs CAS verification on updates |
| The rows whose declared text holds these words, ranked | `Post.Search("copper lantern", limit: 20, ct: ct)` or `Post.Where(...).Search(...)` | Progressive 3-tier search (`hybrid` / `native-fts` / `portable-filter`); writes never blocked |

Use `Entity<TKey>` solely for explicit/non-string key types (for example `Entity<int>` or
`Entity<Guid>`); plain `Entity` defaults to an automatic GUID v7 string key. The lower-level
`Data<TEntity, TKey>` facade, direct provider instructions, and raw access are expert escape hatches,
not an application architecture requirement.

### Composable `EntityScope<T>`

`Entity.Where(...)`, `Entity.InPartition(...)`, `Entity.Sort(...)`, and `Entity.Include(...)` return a
value-type `EntityScope<T>` builder that accumulates predicates (LINQ expressions, JSON filter strings,
or `Filter`), sort specifications (`.Sort("-createdAt,id")` or `.Sort(s => s.Descending(x => x.CreatedAt))`),
partition scope, and relationship edges before terminating in `.ToList(ct)`, `.WithCount(...)`,
`.First(ct)`, `.Page(...)`, `.FirstPage(size, ct)`, `.Stream(batchSize?, ct)`, `.Count` (`.Exact`, `.Fast`,
`.Optimized`), `.Select<TResult>(expr)` (`EntityProjectionScope<T, TResult>`: awaitable, `.ToList`, `.First`,
`.Page`, `.FirstPage`, `.Stream`; refuses `[Secret]` & enforces `FieldAccess`; pushes column projections to
SQL/Mongo), inline scalar aggregates `.Exists(ct)` / `.Sum(...)` / `.Avg(...)` / `.Min(...)` / `.Max(...)`
(SQL/Mongo `IAggregateRepository` pushdown + O(1) streaming fallback), `.Relatives(...)`, `.Search(...)`,
`.SearchScored(...)`, or bounded `.Remove(ct)`
([DATA-0174](../../decisions/DATA-0174-composable-entity-scope-where-and-multi-key-bounded-remove.md)).

### Filter on a dictionary (metabag) key

A string-keyed dictionary or JSON member filters by key with the same vocabulary
([DATA-0187](../../decisions/DATA-0187-dictionary-path-filters-columns-diagnostics-and-partial-batch-completion.md)):
`Node.Where(n => n.Meta["tier"] == "gold")`, `Filter.PathEq("Meta.tier", "gold")`,
`Filter.Path("Specs.vram", FilterOperator.Lte, 16.0)`, or the JSON filter `{"Meta.tier":"gold"}`. Keys are
case-sensitive. SQLite, DuckDB, PostgreSQL, CockroachDB, MySQL, SQL Server, and MongoDB push the path down on
the default document layout (SQLite is the proven one); a `StorageLayout.Columns` Entity and Firebird do not.
A key may hold quotes, backslashes, punctuation or non-ASCII text; relational stores escape it. A key holding a
control character is refused on a relational store (`NotSupportedException`); see DATA-0187.

### Hygiene, uniqueness, validation, and storage exclusions

- **Field hygiene (`[Trim]`, `[Lowercase]`, `[Uppercase]`):** Built into `Sylin.Koan.Data.Core` via
  `HygieneWriteStamp` (`IWriteStamp`), normalizing string values on write without disabling L2 caching
  ([DATA-0173](../../decisions/DATA-0173-core-hygiene-stamps-unique-refusals-and-unified-validation.md)).
- **Uniqueness (`[Unique]`):** Duplicate values throw `UniqueValueConflictException` (`unique-value`,
  mapped to HTTP `409 Conflict`).
- **Validation (`ValidationAttribute`, `IValidatableObject`, `Lifecycle.Rule`):** Evaluated uniformly on
  every persistence path (`Save`, `Insert`, `ReplaceIf`, `UpsertMany`, `Batch`) with member-aware errors.
- **Transient fields (`[IgnoreStorage]` / `[NotMapped]`):** Excluded from persistence across relational,
  document, and JSON stores alike, and kept residual by `FilterSplitter`.
- **Soft delete (`[SoftDelete]`) and concurrency (`[Version]`):** `DeleteIf` and `Batch().Delete(...)`
  honor `[SoftDelete]` (routing through the soft-delete override and ANDing the active read scope on
  conditional deletes), while `UpsertMany` and `Batch` enforce `[Version]` CAS on updates.

## Preserve representation and write intent

Managed Entity documents preserve enum names as strings, including declared aliases and supported
flags combinations. Queries use the same representation; unsupported native ordering refuses rather
than sorting the names as if they were numeric values. Typed restoration preserves collection
contents and private stored state without granting an HTTP caller permission to write those members.

Use `Insert` for create-only intent and `ReplaceIf` for a captured destination revision. Unsupported
provider or scope combinations refuse instead of falling back to a read followed by an unguarded
save. These operations protect the destination identity; they do not make a separate source read
atomic with its write. See the [Data contract](../../../src/Koan.Data.Core/README.md) for receipts,
supported providers, deferred route restoration, and completion-failure limits, and the
[PATCH guide](../../guides/patch-capabilities-howto.md) for partial HTTP updates.

## Search declared text

Mark the string properties whose words should be found with `[Searchable(Weight, CaseSensitive, Language)]`
(or `[Searchable]` on the class), then query with `Entity.Search(...)`, `Entity.SearchScored(...)`, or
scope first with `EntityScope<T>` (`Entity.Where(...).Search(...)`). `KOAN001` warns at compile time if
`[Searchable]` or `[Index]` is combined with `[Classified]`, `[IgnoreStorage]`, or `[NotMapped]`.

```csharp
public class Post : Entity
{
    [Searchable(Weight = 2.0, CaseSensitive = false)] public string Title { get; set; } = "";
    [Searchable(Language = "english")] public string Body { get; set; } = "";
    public string TangentId { get; set; } = "";
}

var posts = await Post.Search("copper lantern", limit: 20, ct: ct);                        // ranked entities
var hits = await Post.SearchScored("copper lantern", limit: 20, minScore: 0.2, ct: ct);    // EntitySearchHit<Post> (Entity, Score, Snippet)
var scoped = await Post.Where(p => tangents.Contains(p.TangentId)).Search("copper", limit: 20, ct: ct);
```

`Data.Search` routes progressively across three tiers ([DATA-0175](../../decisions/DATA-0175-searchable-attribute-and-progressive-composable-entity-search.md))
and records the chosen tier in the `koan.data.search.mode` diagnostic fact:

1. **`hybrid`** — when `Sylin.Koan.Data.AI` and an `IEntityHybridSearchProvider` are active for the Entity, fuses semantic and full-text ranking.
2. **`native-fts`** — when explicit `[Searchable]` properties sit on a store advertising `DataCaps.Query.Lexical` (`"query.lexical"`, alias `DataCaps.Query.FullText`: SQLite `FTS5`, PostgreSQL `tsvector` with a GIN index, MySQL/MariaDB `FULLTEXT`, or MongoDB `` `$text` ``), pushes supported filters to the store before ranking and paging.
3. **`portable-filter`** — across every other queryable store (or Entities without explicit `[Searchable]` markers, scanning public string properties), evaluates `SearchQueryParser` (`"exact phrase"`, `prefix*`, `-excluded`, diacritic folding, plural/prefix stem matching) and ranks via multi-field weighted BM25 (`k1=1.2, b=0.75`) with 12-word `<mark>...</mark>` `SearchSnippetBuilder` highlights across all 14 adapters without failing writes.

Inspect index readiness or rebuild existing rows with `await Post.SearchIndex.Status(ct)` and `await Post.SearchIndex.Rebuild(ct)`.

Unlike store-coupled index assertions, writes are never blocked on connectors without native FTS, and `EntityScope<T>` (`Post.Where(...)`, `.Sort(...)`, `.InPartition(...)`, `.Include(...)`) composes filtering, paging, counting, streaming, and search from one fluent expression. When `Sylin.Koan.Web` is active, `EntityController<T>` exposes `GET /api/.../search?q=...` and `Sylin.Koan.Mcp` projects `{entity}_search` automatically. For pure meaning-based retrieval, see [semantic search](../../capabilities/ai/semantic-search.md).

## Hold a transaction or atomic commit across a scope

`await EntityContext.Hold("name", ct)` holds one native transaction from the start of its scope on a route that declares
`write.heldTransaction` (SQLite) and refuses elsewhere: reads see the scope's writes, a write acts when it is issued, and
any other writer waits, in another process too, for at most the store's busy timeout. See
[DATA-0166](../../decisions/DATA-0166-a-scope-can-hold-a-native-transaction-from-its-start.md).
`Data<T, TKey>.Hold("name", ct)` holds the route the entity is stored on, whatever the ambient context names, and answers null where
that route cannot hold, so the caller runs without one; an entity write, a role change and an audit append hold this way
([WEB-0086](../../decisions/WEB-0086-an-entity-write-commits-as-one-and-refuses-like-a-command.md)).

When multiple entity types on one source must commit or roll back together without holding an interactive
connection across reads, use `await EntityContext.Atomic(async token => { ... }, ct)`. It opens a deferred
commit scope backed by `DataCaps.Write.AtomicCommit` (`write.atomicCommit`) and fails closed when the
selected provider does not support atomic multi-entity commit ([DATA-0177](../../decisions/DATA-0177-entity-context-atomic-portable-commands-auto-command-endpoints-and-mutate.md)).

## Send a write as a value

`await new Reply(...).Send(ct)` runs an `ICommand<TResult>` in a hold of its own, in the sender's flow, taking its turn with other writers, and
answers with an `Outcome<TResult>`: `Done`, `Refused` with a `Reason` that declares its kind, or `Failed`, which says what landed. `Sequence.Of<T>(column)`
numbers a uniquely indexed column with no gap in what commits. See
[DATA-0167](../../decisions/DATA-0167-an-application-sends-a-write-as-a-value.md).

When a command coordinates writes across multiple stores or sources (where no single-store hold exists),
implement `IPortableCommand<TResult>` and dispatch it with `await command.SendPortable(ct)`
([DATA-0177](../../decisions/DATA-0177-entity-context-atomic-portable-commands-auto-command-endpoints-and-mutate.md)).
Both `ICommand<TResult>` and `IPortableCommand<TResult>` can be projected directly as HTTP endpoints and MCP
tools with `[Command("POST /api/...")]`.

`await Event.Log.Head(ct)` is the highest number that has committed, with none missing below it, raised by each hold of this host before its sender is
answered; `await Event.Log.WaitPast(seen, bound, ct)` waits for it to pass `seen` for at most `bound`, and at its bound reads the store, so another
process's commit reaches it within one bound. A command reads the time from `EntityContext.Clock`: the clock `Send(clock, ct)` names, otherwise the host's
`TimeProvider`. See [DATA-0169](../../decisions/DATA-0169-a-sequence-has-a-committed-head-and-a-hold-runs-by-one-clock.md).

## Keep a polymorphic family in one set

Declare one `Entity` root when several runtime shapes must share one searchable table or collection.
Put shared searchable and policy-bearing fields on the root, then derive each variant directly:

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

Use the variant for typed point operations and the root for set operations:

```csharp
await new Anime { Kind = "Anime", Title = "Cowboy Bebop", Episodes = 26 }.Save(ct);

Anime? anime = await Anime.Get(id, ct);
Media? media = await Media.Get(id, ct); // runtime type is Anime for that row

var animePage = await Media.Query(item => item.Kind == "Anime", ct);
var page = await Media.Page(1, 25, ct);
```

`Anime`, `Manga`, and `Media` resolve to the Media repository, so root filtering, sorting, counting,
and paging keep the connector's normal provider pushdown. Derived-only fields remain stored with the
record; put fields on `Media` when they need portable set-wide query, index, segmentation, lifecycle,
or set-policy semantics. Record-local write stamps and field transforms still follow the record's
runtime type.

Koan writes its reserved `__koan_type` hint on every record in the family, including plain `Media`.
That hint is what lets a root query hand back an `Anime` for an anime row, which is why `Kind` above
stays ordinary business data rather than a discriminator the application has to maintain.

Derive separate `Entity` classes directly instead when the types only reuse properties and should
own independent tables or collections.

## Choose a provider by business need

Reference only the connectors the application can actually use. The
[product surface](../product-surface.md) is the authority for current maturity; each connector README
owns its setup and backend-specific limits.

| Need | Connector | Important boundary |
|---|---|---|
| Durable local or single-node state | `Sylin.Koan.Data.Connector.Sqlite` | The simplest durable application path |
| Process-local tests or ephemeral work | `Sylin.Koan.Data.Connector.InMemory` | Non-durable; not a production persistence claim |
| File-backed, zero-infrastructure state | JSON provider included by the application bundle | Limited concurrency; not the durable foundation path |
| PostgreSQL | `Sylin.Koan.Data.Connector.Postgres` | External service and provider-owned schema/operations apply |
| MySQL or MariaDB | `Sylin.Koan.Data.Connector.MySql` | MySQL 8.4 or MariaDB 11.8 LTS; database and operational policy remain external |
| SQL Server | `Sylin.Koan.Data.Connector.SqlServer` | External service and provider-owned schema/operations apply |
| MongoDB | `Sylin.Koan.Data.Connector.Mongo` | Document-store query and consistency limits apply |
| Couchbase | `Sylin.Koan.Data.Connector.Couchbase` | Bucket, query-service, and consistency limits apply |
| CouchDB (document store) | `Sylin.Koan.Data.Connector.CouchDb` | Mango query, index, and MVCC consistency limits apply |
| Firebird | `Sylin.Koan.Data.Connector.Firebird` | Scalar pushdown via shadow columns; collection filters ride the framework floor |
| CockroachDB | `Sylin.Koan.Data.Connector.Cockroach` | Cockroach-specific routing and schema policy apply |
| Redis-backed keyed state | `Sylin.Koan.Data.Connector.Redis` | Queries may scan; Entity streams reject |

**Zero configuration is the default posture, not a luxury.** Every networked provider in the
table discovers a conventional local endpoint and resolves sensible development credentials —
start the server, reference the package, and run. Credential resolution layers most-specific-first:
your configuration keys, then the server image's own environment convention, then the documented
development default. Databases, buckets, and collections are created on first use under managed
lifecycle.

Search and vector stores solve different needs. Start from the [AI pillar](../ai/index.md) for
embedding/vector retrieval and from each search connector's package documentation for indexed search.
Same syntax does not imply backend parity: query, transaction, ordering, and consistency semantics
differ by connector even where the Entity vocabulary does not.

## Pin important routing

When more than one connector is referenced, make durability intent explicit on the Entity:

```csharp
[DataAdapter("sqlite")]
public class Approval : Entity
{
    public string Subject { get; set; } = "";
}
```

Or choose the application default in configuration:

```json
{
  "Koan": {
    "Data": {
      "Sources": {
        "Default": {
          "Adapter": "sqlite",
          "ConnectionString": "Data Source=./data/app.db"
        }
      }
    }
  }
}
```

Explicit intent fails loudly. If the selected adapter is not referenced, Koan reports
`adapter-unavailable`, lists the available choices, and names the package or configuration correction.
It does not silently move the Entity to another store.

## Promote a verified default across databases

Reference `Sylin.Koan.Data.Cutover` when a single-host application must move its active default database to a new empty
SQLite, MongoDB, or PostgreSQL source without changing application Entity calls. Configure the target as a distinct Managed +
ReadWrite source, prove that external writers are absent or paused, then inspect the complete plan before running:

```csharp
using Koan.Data.Core;
using Koan.Data.Cutover;

var transition = Data.Source("Mongo").PromoteToDefault();
var plan = await transition.Plan(ct);
if (!plan.CanRun) return;

var receipt = await transition.Run(ct);
```

The first supported provider set is SQLite, MongoDB, and PostgreSQL, including verified moves between unlike stores.
The envelope remains string-keyed default-routed Entity roots and one host. The operation
fails closed for a nonempty target, unexplained source containers, managed or segmented slices, stored transforms,
custom filters, mappings, provider drift, incomplete inventory, or unproven writer ownership. It copies in bounded pages,
matches target records by exact identity, proves canonical logical readback and cardinality, durably activates one route pointer, invalidates retained default handles, and never rolls back
automatically. Follow the [verified default-route cutover how-to](../../guides/data/default-route-cutover.md) for the
operator sequence; the [package companion](../../../src/Koan.Data.Cutover/README.md) owns installation and package-specific limits.

## Temporal precision differs by store

A `DateTimeOffset` or `DateTime` comes back from a round trip only as precisely as the store keeps it, so the same
instant can read back differently from two stores:

| Where the value lives | Kept to | Source |
|---|---|---|
| MongoDB | 1 millisecond, as a UTC `BsonDateTime` | `src/Connectors/Data/Mongo/Runtime/MongoBsonDocumentCodec.cs` |
| SQLite, PostgreSQL, or MySQL with the default `StorageLayout.Document` | 100 ns ticks, as UTC ISO-8601 text with seven fractional digits inside the stored document | `src/Koan.Data.Core/Semantics/ComparableScalarEncoding.cs` |
| JSON provider | 100 ns ticks, as System.Text.Json round-trip text | `src/Koan.Data.Core/Polymorphism/EntityJsonSerialization.cs` |
| A native PostgreSQL `timestamp` / `timestamptz` or MySQL `datetime(6)` column, such as a `StorageLayout.Columns` table | 1 microsecond, the column type's own precision | `src/Koan.Data.Relational.Npgsql/Runtime/NpgsqlDdl.cs`, `src/Connectors/Data/MySql/MySqlProvider.Ddl.cs` |

MongoDB keeps `BsonDateTime` deliberately: native `[Ttl]` expiry (`expireAfterSeconds`) works only on a BSON date,
and date range queries compare it natively. The consequence is that a value hashed, fingerprinted, or compared for equality after a round trip
through MongoDB can differ from the same value read from SQLite or the JSON provider by its sub-millisecond digits.
Normalize temporal values to whole milliseconds before comparing or fingerprinting them across stores. Verified
default-route cutover already refuses to activate a target that loses sub-millisecond digits instead of truncating
them silently.

## Relationships stay in the model

Declare a direct edge with `[Parent<TParent>]` (or `[Parent(typeof(TParent))]`), including across
different `TKey` types (for example a `Guid`-keyed child referencing a `string`- or `int`-keyed
parent), and optionally declare referential delete behavior (`OnDelete`)
([DATA-0176](../../decisions/DATA-0176-generic-parent-delete-behaviors-cross-key-edges-and-universal-ttl.md)):

```csharp
using Koan.Data.Abstractions.Annotations; // DeleteBehavior
using Koan.Data.Core.Model;               // Entity
using Koan.Data.Core.Relationships;       // Parent<T>, GetParent, GetChildren
using Koan.Data.Core;                     // Save

public class Order : Entity<Guid>
{
    [Parent<Customer>(OnDelete = DeleteBehavior.Restrict)]
    public string CustomerId { get; set; } = "";
}

var customer = await order.GetParent<Customer>(ct);
var orders = await customer.GetChildren<Order>(ct);
var selective = await Order.Where(o => o.CustomerId == customer.Id).Include(o => o.CustomerId).Relatives(ct);
```

- `DeleteBehavior.Restrict` refuses parent deletion with `Refusal` (`has-children` / HTTP `409 Conflict`)
  when any child references that parent.
- `DeleteBehavior.Cascade` deletes dependent children after the parent delete.
- `DeleteBehavior.SetNull` clears the foreign-key property on children (`KOAN015` warns at compile time if
  declared on a non-nullable value type).
- Selective `?with=customer,items` on HTTP reads and `.Include(...)` on `EntityScope<T>` expand only the
  requested relationship edges rather than loading every edge.

Koan rejects an unbounded scan-backed relationship unless the call explicitly supplies a finite
candidate/result budget. Direct-edge navigation is not recursive graph traversal or snapshot
isolation.

## Universal TTL retention (`[Ttl]` and `[ExpiresAfter]`)

Expire transient records across every Data connector — whether or not the store declares native
`DataCaps.Retention.TtlIndex` — using `[Ttl]` and `[ExpiresAfter]`:

```csharp
[ExpiresAfter("24h")]
public class InviteToken : Entity
{
    [Ttl]
    public DateTimeOffset? ExpiresAt { get; set; }
}
```

- `TtlWriteStamp` (`IWriteStamp`) automatically stamps the `[Ttl]` property from `[ExpiresAfter]`
  (`seconds` or compact duration string like `"30s"`, `"15m"`, `"24h"`, `"7d"`) using `EntityContext.Clock`.
- `TtlReadFilterContributor` (`IReadFilterContributor`) filters out expired rows uniformly on every query
  and keyed read.
- `TtlPurgeService` periodically deletes expired rows on stores that do not natively expire them.
- `KOAN014` warns at compile time if `[Ttl]` is applied to a property whose type is not `DateTimeOffset`,
  `DateTimeOffset?`, `DateTime`, or `DateTime?`.

## Compile-time entity shapes, schema evolution, and analyzers

`RegistrySourceGenerator` emits each discovered `IEntity` type's member table through `EntityDescriptor.Register<TEntity, TKey>`
so `EntityDescriptor` and `EntityOperations<T>` initialize without runtime reflection under NativeAOT,
paired with Roslyn analyzers `KOAN001`–`KOAN016` (plus module/contribution diagnostics `KOAN0002`–`KOAN0006`).
When renaming a persisted property, decorate the new property with `[RenamedFrom("OldName")]` so reads
automatically fall back to legacy names (checked at compile time by `KOAN016`), migrate stored rows in
batches with `await Todo.Schema.Backfill(batchSize: 500, ct)`, and inspect `koan.data.schema.aliases`,
`koan.data.schema.drift`, and `koan.data.schema.backfill` in runtime facts.
See [NativeAOT deployment boundary](../operations/native-aot.md) for the complete diagnostic table.

## Add write policy only when the business needs it

The parameterless `AddKoan()` remains complete. Compose host-owned persistence rules only for a real
business invariant:

```csharp
builder.Services.AddKoan(() =>
    Product.Lifecycle.BeforeUpsert(context =>
        context.Current.Price < 0
            ? context.Cancel("Price cannot be negative.", "product.price")
            : context.Proceed()));
```

Lifecycle policy applies at the common Entity/Data boundary, so ordinary Entity calls and generated
protocol surfaces have the same persistence meaning. See [Entity lifecycle](entity-lifecycle.md) for
phases, prior values, protected fields, bulk behavior, transactions, and deliberate bypasses.

## Count facet values

`TEntity.FacetCounts(baseFilter, dimensions, activeSelections, ct)` (also `Data<TEntity, TKey>.FacetCounts`) answers
group → value → count for a filter sidebar. Each group is counted with every *other* group's selection applied and
its own left out, so the selected group keeps showing its alternatives. Declare groups with
`FacetDimension<TEntity>.ForField(path)`, `.Single(selector)`, or `.Many(selector, hierarchicalDotRollups: true)`
(`"area.audio.tts"` also counts `"area"` and `"area.audio"`); give a group an `ActiveFilter` for a multi-value
selection, since `activeSelections` holds one value per group.

The constraint filters run in the store when every selection lowers to a field filter. Otherwise everything runs in
memory over one query. In both cases every matching row is materialized and counted in memory, with no record
bound, so keep it for bounded sets with low-cardinality groups. Read counts with `TryGetValue`: on the pushed-down
path a value with no rows has no entry. `BitsetFacetIndex.Build(items, b => ...)` gives the same leave-one-out
engine over a list already in memory, with buckets, exclusions, and AND/OR modes
([DATA-0186](../../decisions/DATA-0186-disjunctive-facet-counts-and-ordinal-string-range-filters.md)).

## Query and streaming honesty

A shared vocabulary does not hide physical cost:

- Prefer an explicit page when a request result can grow, and a keyset page (`Keyset<T>`) when a reader continues it: a numbered
  page repeats or skips a row when another writer changes the rows before it, and a keyset page does not.
- Use `All()` only when fully materializing the visible set is intentional.
- For consumer-paced store reads, use Entity streams with a connector that advertises provider-bounded paging.
  InMemory streams order the eligible set before yielding.
- Treat a capability rejection as a design correction, not a reason to add a silent full-set fallback.
- Inspect `Data<TEntity, string>.Capabilities` before relying on optional bulk, transaction, filter,
  or isolation behavior.

The [Entity access and streaming guide](../../guides/data/entity-access-and-streaming.md) owns the
qualified-provider matrix, ordering floor, cancellation behavior, offset-paging consistency limits,
and corrective exception.

## Verify the application contract

`Sylin.Koan.Testing` can exercise the same host and Entity surface used by the application:

```csharp
public class TodoConformance : EntityConformanceSpecs<Todo>
{
    protected override Todo NewValid() => new() { Title = "A valid example" };
}
```

Capability-specific batteries skip when their prerequisite is absent. A skip means the test did not
produce evidence; it is not provider certification. External connectors still require reachable
services and provider-specific tests for the guarantees the application relies on.

## Inspect and correct

- Read startup's Data election and composition summary first.
- Use `/health/ready` for participating dependency readiness and `/health/live` for process liveness.
- Read `/.well-known/Koan/facts` or `koan://facts` for the same redacted runtime decisions.
- Review `koan.lock.json` for referenced-module drift; runtime facts add the connector actually elected.
- If an available connector is unused, it remains non-critical and must not open a connection merely
  because its package was referenced.

[Adapter diagnostics and readiness](adapter-diagnostics.md) owns the operator and connector-author
contract for availability, participation, health, route identity, and redaction.

## Add only the semantics you need

- `Sylin.Koan.Data.SoftDelete` keeps ordinary `Remove()` grammar while adding explicit recycle-bin,
  restore, and purge behavior for opted-in Entities.

The package owns its complete API and limitations in its README and technical companion.

## Continue by task

- [Entity lifecycle](entity-lifecycle.md) — enforce persistence invariants.
- [Entity access and streaming](../../guides/data/entity-access-and-streaming.md) — process large sets
- [Entity analytics](../../guides/data/entity-analytics.md) — declared, named aggregation questions with materialized projections and an agent surface
- [DuckDB engine](../../guides/data/duckdb-engine.md) — the embedded analytical engine behind materialized projections
  without disguising provider cost.
- [Adapter diagnostics and readiness](adapter-diagnostics.md) — operate or author a connector.
- [Testing your app](../../guides/testing-your-app.md) — prove the application-facing contract.
- [`FirstUse`](../../../samples/FirstUse/README.md) — run the smallest durable application path.

## Deliberate limits

Koan Data does not promise universal provider parity, cross-provider transactions, recursive graph
loading, production migration policy, backup/SLO/security posture, or snapshot-safe streaming. Those
guarantees belong to a selected provider, another capability pillar, or the application and must be
stated and tested there.
