---
type: GUIDE
domain: data
title: "Entity access and streaming"
audience: [developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: verified
  scope: docs/guides/data/entity-access-and-streaming.md
---

# Entity access and streaming

Koan gives one Entity three ways to leave the store, and they are not interchangeable: materialize the
set, iterate it, or ask for a numbered page. Choosing among them is choosing how much memory the call
may take and how consistent the result has to be, so the shape you write is the shape you meant.

Three properties decide most of it.

- **Streaming cost follows the provider.** Providers that advertise bounded paging read one page at
  a time. InMemory scans and orders the eligible set before yielding.
- **Order is completed for you.** Koan validates the portable order you asked for and appends the
  Entity identifier as a provider-stable tie-breaker, so pages do not shuffle between reads. Ordering
  by that identifier yourself is not portable.
- **A provider-bounded stream in identity order holds still under concurrent writes.** Each page continues after the
  last identity read, so a row present for the whole read is returned exactly once. A stream ordered
  by your own key, and an explicit numbered page, still drift when rows are inserted or deleted; a keyset page does not.

Pass a `CancellationToken` to every one of them.

## Composable `EntityScope<T>` (`Where` and `InPartition`)

Rather than memorizing dozens of flat static overloads, narrow an entity set once with `Product.Where(...)` or `Product.InPartition(...)` to obtain a zero-allocation `EntityScope<Product>` ([DATA-0174](../../decisions/DATA-0174-composable-entity-scope-where-and-multi-key-bounded-remove.md)):

```csharp
// Await directly for a list, or chain any terminal verb:
var ready     = await Product.Where(p => p.Ready).Sort(s => s.OrderBy(p => p.Name));
var first     = await Product.Where(p => p.Ready).Sort("-CreatedAt").First(ct);
var count     = await Product.Where(p => p.Ready).InPartition("catalog").Count.Exact(ct);
var page      = await Product.Where(p => p.Ready).Sort("Name").Page(2, 50, ct);
var withEdges = await Product.Where(p => p.Ready).Include(p => p.Category).Relatives(ct);

// Field projection via EntityProjectionScope<T, TResult> (pushes columns to SQL/Mongo; enforces FieldAccess & refuses [Secret]):
var summaries = await Product.Where(p => p.Ready).Select(p => new { p.Id, p.Name, p.Price }).ToList(ct);

// Inline scalar aggregates (SQL/Mongo IAggregateRepository pushdown + O(1) streaming fallback):
var anyReady  = await Product.Where(p => p.Ready).Exists(ct);
var avgPrice  = await Product.Where(p => p.Ready).Avg(p => p.Price, ct);
var maxPrice  = await Product.Where(p => p.Ready).Max(p => p.Price, ct);

// Bounded semantic removal across string, Guid, int, and long keys:
var deleted   = await Product.Where(p => p.Discontinued).InPartition("staging").Remove(ct);

// Provider-bounded async streaming off the same scope:
await foreach (var product in Product.Where(p => p.Ready).Sort("Name").Stream(batchSize: 250, ct))
{
    await Process(product, ct);
}
```

`.Where(...).Remove()` deletes in bounded pages across `string`, `Guid`, `int`, and `long` keys while honoring `Lifecycle` remove hooks, `[SoftDelete]`, and `[Parent<T>(OnDelete = ...)]` rules.

## Materialize everything (explicit)

```csharp
var all = await Product.All(ct); // full set; avoid for very large tables

var ready = await Product.Query(
    product => product.Ready,
    QueryDefinition.All
        .WithSort<Product>(sort => sort.OrderBy(product => product.Name))
        .WithPagination(page: 1, pageSize: 100),
    ct);
```

List-returning `All` and `Query` preserve a null count strategy, including when the definition carries
sort or pagination. The adapter receives the requested rows without an implicit total-count request.
Use `QueryWithCount` when the caller actually needs a total, and select `Exact`, `Fast`, or `Optimized`
explicitly when the distinction matters:

```csharp
var page = await Product.QueryWithCount(
    product => product.Ready,
    QueryDefinition.All
        .WithPagination(page: 1, pageSize: 100)
        .WithCountStrategy(CountStrategy.Exact),
    ct);
```

## Async iteration

```csharp
await foreach (var product in Product.AllStream(batchSize: 500, ct: ct))
{
    await Process(product, ct);
}

await foreach (var ready in Product.QueryStream(
    product => product.Ready,
    batchSize: 250,
    ct: ct))
{
    await Process(ready, ct);
}
```

On a provider-bounded path, Koan requests one candidate page, validates the adapter's execution report, then yields it
before requesting another. Consumer pace controls later requests; cancellation and early disposal
prevent later pages. Streams do not request totals.

`batchSize` bounds the candidate list visible to Koan. It does not describe opaque driver buffers or
make the complete operation snapshot-consistent. A residual predicate can run pointwise over each
bounded candidate page; the provider must still own the page bound and complete total order.

### Qualified adapters

| Stream behavior | Adapters |
|---|---|
| Provider-bounded pages (identity seek, or numbered under a caller's order) | SQLite, PostgreSQL, SQL Server, CockroachDB, MongoDB, Couchbase |
| Complete scan with framework ordering before the first yield | InMemory |
| Reject before query/yield | JSON, Redis |

Unsupported execution throws `QueryStreamRejectedException` with the Entity, provider, stable reason,
and corrective action. InMemory reports its materialized execution strategy as a runtime fact. Its unordered scan
must finish before an ordered result can be returned, so `batchSize` does not bound that eligible set.

A sort key whose type is a portable scalar -- an enum, or `bool`, `byte`, `sbyte`, `short`, `ushort`,
`int`, `long`, `decimal`, `double`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` -- compares
the same way on every backend, because the shared adapter matrix proves that value and null-order
contract.

Any other key still streams, stably and completely, on the store it runs against. What it does not
carry is agreement *across* backends: a string orders by collation, a nullable column by the
provider's null placement. Koan records that as a runtime fact naming the keys involved rather than
refusing the query -- an application that needs cross-backend agreement can see which keys to avoid,
and one that does not gets the order it actually asked for.

Koan separately adds the exact Entity identifier after validating caller ordering. A `string`, `Guid`,
`int` or `long` key is an opaque provider-stable tie-break in the store's own order of that key (text by
collation, a native column or BSON value by its type), not a CLR or cross-provider collation promise.
On provider-bounded paths, an Entity keyed by any other type rejects before I/O. A differently cased business member does not
replace the identifier. Avoid CLR persistence models whose members differ only by
case, such as `Id` and `id`; their storage names are not portable across the qualified adapters.

## Explicit numbered paging

```csharp
const int pageSize = 100;
for (var pageNumber = 1; ; pageNumber++)
{
    var items = await Product.Page(pageNumber, pageSize, "Id", ct);
    foreach (var product in items) await Process(product, ct);
    if (items.Count < pageSize) break;
}
```

`Page` returns one materialized list and is useful for UI/request boundaries. Adapter fallback rules
still apply to ordinary paging; do not infer the stronger stream capability from this API.

## Continue a list from its last page

```csharp
static readonly Keyset<Product> ByName = Keyset<Product>.By(order => order.OrderBy(product => product.Name));

var page = await Product.Page(ByName, after, 50, product => product.Listed, ct);
// page.Items: at most 50, by name, the identity breaking ties; page.Next: where the next page starts, null on the last
```

Each page is one range of the order after the last row the page before held, so a row present for the whole reading is read
once whatever is inserted or removed ahead of it, each page costs the same, and nothing is counted. The store compares and orders;
a provider that cannot is refused with `NotSupportedException`. A nullable member keeps the list to rows where it is set. A key that
leaves the server travels sealed: `SealedCursor.Seal` and `Open` in Koan.Web, and a `[Declared]` controller's collection does this
for you (DATA-0170).

## Consistency boundary

A stream whose order leads with the Entity identifier (`AllStream()`, `QueryStream(predicate)`, or an
explicit `Id`/`-Id` order) continues each page after the last identity it read, compared by the store
(DATA-0151). A row present for the whole read is returned exactly once, whatever another writer inserts or
deletes; a row inserted behind the read is not returned, and one deleted ahead of it is not. Removing each
row as it is streamed visits every row. Each page costs the same however deep the read is, and no page
number bounds it. It is still not a snapshot: a row updated during the read is returned as it was when its
page was read.

A stream ordered by a caller's own key still uses numbered offset pages, and concurrent inserts, deletes,
or order-key changes can cause skips or duplicates there. The provider contract represents
`Skip`/`OFFSET` as `Int32`, so Koan rejects such a page before provider I/O when
`(pageNumber - 1) * pageSize` exceeds `Int32.MaxValue`. Use an application-owned watermark/snapshot
design when the business operation requires more.

The selected or rejected execution appears as `koan.data.stream.execution` in the shared facts
envelope (`/.well-known/Koan/facts` and `koan://facts`) after the first enumeration attempt.

## Guidance

- Use `AllStream`/`QueryStream` for consumer-paced processing on a qualified adapter.
- Treat a rejection as a capability mismatch; choose a qualified adapter or materialize explicitly.
- Use page endpoints for APIs to control latency and memory.
- Reserve `All()` for small sets or one-off maintenance scripts.
- Use `QueryWithCount` only when the consumer needs a total; ordinary list queries do not ask for one.

## Related

- Decision: [DATA-0107](../../decisions/DATA-0107-provider-bounded-entity-streams.md)
- Reference: Data pillar index; Web pagination attribute
