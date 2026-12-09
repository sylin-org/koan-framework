---
type: GUIDE
domain: data
title: "Entity access and streaming"
audience: [developers]
status: current
last_updated: 2026-12-08
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-08
  status: verified
  scope: docs/guides/data/entity-access-and-streaming.md
---

# Entity access and streaming

Koan gives one Entity three ways to leave the store, and they are not interchangeable: materialize the
set, iterate it, or ask for a numbered page. Choosing among them is choosing how much memory the call
may take and how consistent the result has to be, so the shape you write is the shape you meant.

Three properties decide most of it.

- **Streaming cost follows what the store does.** A stream in identity order reads in batches. Where the store
  seeks, orders and takes each batch itself, each batch costs the same however deep the read is; where it cannot,
  Koan does that work over a fuller read, and the `koan.data.read.plan` fact says which happened.
- **Order is completed for you.** Koan appends the Entity identifier as a tie-breaker, so equal keys keep one
  order. Ordering by the identifier yourself is the identity order, not a second key.
- **A stream in identity order holds still under concurrent writes.** Each batch continues after the last identity
  read, so a row present for the whole read is returned exactly once. A stream ordered by your own key is one read,
  so it reflects the source as that read found it and does not drift. An explicit numbered page still drifts when rows
  are inserted or deleted; a keyset page does not.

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

Koan reads one batch, checks the store's report of what it did, and yields the batch before reading the next.
Consumer pace controls later reads; cancellation and early disposal prevent them. Streams do not request totals.

`batchSize` bounds the candidates Koan reads per store call where the store takes a batch. It does not describe
opaque driver buffers or make the operation snapshot-consistent. Every store streams: what a store cannot do, Koan
finishes, and the runtime fact says which side did the work.

### How a store is streamed

| The store | What happens |
|---|---|
| compares the identity, orders and pages (the SQL stores, MongoDB) | it seeks, orders and takes each batch; Koan applies any filter it cannot, continues after the last row the store returned, and stops on the store's short batch |
| compares and orders the identity but does not page | each read returns every row after the seek; Koan takes the batch |
| cannot compare the identity, or does not order it (CouchDB's Mango orders nothing) | Koan judges the seek and the order itself; each batch reads the candidates whole |
| holds every row in memory (InMemory) | it seeks, orders and takes in memory; the fact records the read as materialised |

The seek and the order are always judged by the same side: a store that compares strings by its collation while
Koan ordered ordinally would skip or repeat rows. A stream ordered by anything other than the identity is read once
and ordered by Koan before the first row is yielded, so `batchSize` does not bound that read.

A stream refuses with `QueryStreamRejectedException` (Entity, provider, stable reason, corrective action) only for
invalid input or a store that misreports what it did: an oversized page, a batch holding the row it continued from,
a report the validator rejects, a store that stops ordering mid-stream, or a sort key naming a whole object. A
variant Entity streams through its root, Koan keeping the variant's rows that match its filter.

A sort key whose type is a portable scalar -- an enum, or `bool`, `byte`, `sbyte`, `short`, `ushort`,
`int`, `long`, `decimal`, `double`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` -- compares
the same way on every backend, because the shared adapter matrix proves that value and null-order
contract.

Any other key still streams, stably and completely. What it does not carry is agreement *across*
backends: a string orders by collation, a nullable column by the null placement the provider declares. Koan does not
refuse such an order. A stream in it continues by seek in the store's batches, through the null block by that declared
placement; a provider that declares no placement has Koan judge the order, and an order on a collection or aggregate
term, which has no value a seek continues from, is read once in the store's order. The read plan's fact says which
side judged the order and why a read was not continued in batches.

Koan separately adds the exact Entity identifier after validating caller ordering. A `string`, `Guid`,
`int` or `long` key is an opaque provider-stable tie-break in the store's own order of that key (text by
collation, a native column or BSON value by its type), not a CLR or cross-provider collation promise.
An Entity keyed by any other type streams by one read that Koan orders. A differently cased business member does not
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
once whatever is inserted or removed ahead of it, each page costs the same, and nothing is counted. The store compares and orders
where it can; where it cannot, Koan judges the page over the candidates, and `ByName.Required()` refuses that read with
`NotSupportedException` instead (DATA-0170, amended 2026-12-09). A member that can hold null keeps its null rows: they
form one block where the judge places null, and a key on a null row continues within that block or past it. A key that
leaves the server travels sealed: `SealedCursor.Seal` and `Open` in Koan.Web, and a `[Declared]` controller's collection does this
for you (DATA-0170).

## Consistency boundary

A stream whose order leads with the Entity identifier (`AllStream()`, `QueryStream(predicate)`, or `-Id`)
continues each batch after the last identity it read (DATA-0151). A row present for the whole read is returned
exactly once, whatever another writer inserts or deletes; a row inserted behind the read is not returned, and one
deleted ahead of it is not. Removing each row as it is streamed visits every row. No page number bounds the read.
It is still not a snapshot: a row updated during the read is returned as it was when its batch was read.

Where the store bounds each batch, each costs the same however deep the read is. Where Koan judges the seek, each
batch reads every candidate and Koan seeks past the last row it returned, orders and batches them: the same guarantee,
at a cost that grows with the set and with the number of batches. A stream
ordered by a caller's own key is one read: it sees the source as that read found it. Use an application-owned
watermark/snapshot design when the business operation requires more.

How the stream was read appears as the read plan's fact, `koan.data.read.plan` on subject
`read:{Entity}:stream:{order}`, in the shared facts envelope (`/.well-known/Koan/facts` and `koan://facts`) after the
first read: `store-judged` when the store bounded every batch, `koan-judged` with the reason and its correction
otherwise, or the refusal. A variant Entity streams through its root, Koan keeping the variant's rows.

## Guidance

- Use `AllStream`/`QueryStream` for consumer-paced processing; read the stream fact to see whether the store
  bounded each batch.
- Treat a rejection as a faulty adapter or invalid input, not a missing capability.
- Use page endpoints for APIs to control latency and memory.
- Reserve `All()` for small sets or one-off maintenance scripts.
- Use `QueryWithCount` only when the consumer needs a total; ordinary list queries do not ask for one.

## Related

- Decision: [DATA-0107](../../decisions/DATA-0107-provider-bounded-entity-streams.md)
- Reference: Data pillar index; Web pagination attribute
