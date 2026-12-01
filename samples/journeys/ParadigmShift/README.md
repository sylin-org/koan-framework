# ParadigmShift — one Entity, a legacy table, then a document store

An old order-entry system owns a flat SQLite table called `legacy_orders`. Its columns are `snake_case`, its flags
are `'Y'`/`'N'`, its dates are `yyyyMMdd` text, and its status is a one-letter code. ParadigmShift adopts that table
in place, serves it as a governed REST API, an OpenAPI 3.1 document, a live JavaScript client, a Development Studio,
and MCP tools for agents, then moves every row into a Koan document store while the same requests keep working.
The application code does not change between those steps.

```powershell
dotnet run --project samples/journeys/ParadigmShift
```

On Windows, `samples\journeys\ParadigmShift\start.bat` does the same from any directory. The app listens on
<http://localhost:5095> in Development. A 60-second recorded walkthrough is in [SHOWSTOPPER.md](SHOWSTOPPER.md), and
every request below is in [requests.http](requests.http).

## The whole application

Read it in this order:

1. [`Domain/Order.cs`](Domain/Order.cs) — the one Entity: `[Storage(Name = "legacy_orders", Layout = StorageLayout.Columns)]`,
   `[Column]` names, `[Stored]` encodings, `[Pii]`, `Lifecycle.States`, `[Mcp]`, and `[StreamChanges]`.
2. [`Web/OrdersController.cs`](Web/OrdersController.cs) — `public class OrdersController : EntityController<Order>;`
3. [`Program.cs`](Program.cs) — the four-line host ending in `await app.RunAsync();`.
4. [`Web/CutoverController.cs`](Web/CutoverController.cs) — Act 3 as two Development-only endpoints over
   `Data.Source("Next").PromoteToDefault()`'s own `Plan` and `Run`.

[`Legacy/`](Legacy/LegacyOrderSystem.cs) is not part of the application. It simulates the other system: raw SQL that
creates and fills `legacy_orders` the first time the database has no such table. Its module starts before Koan's data
module, so the table is already there when Koan first binds `Order`, and it resolves a relative `Data Source` against
the content root, as Koan's SQLite connector does. Delete it when you point the Default source at a real legacy
database.

There is no repository, DTO, mapping profile, migration, schema script, MCP handler, or SSE hub.

## Act 1 — adopt the table where it is

```csharp
// Abridged from Domain/Order.cs
[Storage(Name = "legacy_orders", Layout = StorageLayout.Columns)]
public class Order : Entity, IConfiguredEntity
{
    [Column("cust_name")] public string Customer { get; set; } = "";
    [Column("cust_email"), Pii(Wire = WirePolicy.Redact)] public string? Email { get; set; }
    public long AmountCents { get; set; }                                              // amount_cents
    [Column("rush_flag"), Stored(True = "Y", False = "N")] public bool Rush { get; set; }
    [Column("order_date"), Stored(Format = "yyyyMMdd")] public DateOnly OrderedOn { get; set; }
    [Column("status_cd"), Stored(EnumForm = StoredEnumForm.Code)] public OrderStatus Status { get; set; }
}
```

- `Id` binds the table's primary key `order_no`; `AmountCents` finds `amount_cents` by the snake-case fold.
- `[Stored]` declares how the old system encodes values. Reads decode them and writes store them back in the old
  form, so the other system still reads its own table. `OrderStatus` members carry `[StoredValue("N")]`, `"A"`, `"S"`,
  and `"X"`.
- The Default source is `StorageLifecycle: External`: Koan issues no DDL against the legacy database.
- `Order.Schema.Investigate()` reports the binding from catalog metadata alone: `Layout = columns`,
  `Paradigm = RelationalFlatColumns`, and one bound native column per property. In the browser, open
  `http://localhost:5095/_koan/studio/schema?entity=Order` after signing in to Studio.
- Encoded columns still query in the database: `Order.Query(o => o.Rush == true)` pushes the `'Y'` comparison down.

Keyword search is intentionally absent. `[Searchable]` needs an index Koan would have to create, and a Columns table
is never altered (`koan.data.columns.lexical-unsupported`). A document store can carry `[Searchable]` after the
cutover, but adding it is a code change, which this showcase does not make.

## Act 2 — project it everywhere

| Surface | Try it | What it proves |
|---|---|---|
| REST | `GET /api/orders`, `GET /api/orders/SO-1002` | decoded values; `email` never appears on the wire |
| Transitions | `POST /api/orders/SO-1001/approve` → `200`; `POST /api/orders/SO-1003/approve` → `409` | `Lifecycle.States` guards `status_cd`, and the write lands as `'A'` |
| OpenAPI 3.1 | `GET /openapi/v1.json` | the same operations, documented |
| Live client | `GET /_koan/client.mjs` | `koan.orders.watch()`, kept live by `[StreamChanges]` |
| Studio | `GET /_koan` (Development; sign in once with the local test identity) | entities, transitions, facts, schema investigation |
| MCP | `POST /mcp` with `tools/list`, then `tools/call` `order_approve` | an agent uses the same transition, rules, and redaction |

The local sign-in page comes from `Sylin.Koan.Web.Auth.Connector.Test`, a Development-only identity simulator. The
browser sign-in is a manual step: the spec below stands in for it with a test-only authentication scheme, so it proves
what Studio serves to a signed-in developer, not the sign-in page itself.

## Act 3 — cut over without touching the code

The `Next` source is configured beside `Default` in [`appsettings.json`](appsettings.json): its own SQLite file,
`StorageLifecycle: Managed`, and `Layout: Document`. The source-level layout wins over the Entity's declared
`Columns` layout, so on `Next` the same `Order` is stored as Koan's identity-plus-document row.

```powershell
Invoke-RestMethod http://localhost:5095/api/cutover               # Plan: CanRun = true, no blockers
Invoke-RestMethod -Method Post http://localhost:5095/api/cutover  # Run: copy, verify, activate
```

`Run` copies every row, verifies the copy against the source, and atomically makes `Next` the default route for this
host. After it returns, the same `GET /api/orders`, `POST /api/orders/SO-1001/ship`, and MCP `order_ship` work
against the document store, `koan.orders.watch()` keeps reading the same `/api/orders` endpoint, and
`Order.Schema.Investigate()` reports `Layout = document`.
The legacy table is left exactly as it was at the moment of the move.

The route pointer is written to `.koan/active-route.json`, so a restart keeps serving `Next`. To replay the demo
from the beginning, stop the app and delete the sample's `.koan` folder.

`Koan:Data:Cutover:WriterOwnership = HostExclusiveOrExternallyQuiesced` is an operator's assertion that nothing else
writes either database during the move; in a real migration, stop the old system first. The legacy database
belongs to another system, so the sample also turns the transactional outbox off (`Koan:Data:Outbox:Mode = Disabled`);
nothing in this desk needs transactional side effects.

## How it is proven

`tests/Suites/Samples/Koan.Samples.ParadigmShift.Tests` boots this application body on a test server from empty
temporary SQLite files, the same cold start as a fresh `.koan` folder, and walks all three acts in one fact: the
investigation (primary key `order_no` bound to `Id`, every property bound) and decoded rows, REST redaction, a `200`
and a `409` transition with raw reads of `status_cd`, OpenAPI 3.1, the `client.mjs` `watch()` source, Studio, MCP
`tools/list`, redacted MCP reads, and an MCP transition, then the cutover receipt counting four orders, the same
REST, transition, and MCP calls on the document store, raw reads showing the target table holds four rows in only
`Id` and `Json`, and a legacy file that still holds only `legacy_orders`. The browser steps (Studio sign-in and a
live `watch()` table updating) are manual.

## Go further

- [Adopt and migrate legacy SQL databases](../../../docs/recipes/adopt-and-migrate-legacy-databases.md) — every
  encoding, read-only protection, row converters, and acknowledging unmapped tables and columns.
- [Brownfield columns](../../../docs/capabilities/data/brownfield-columns.md) and the
  [default-route cutover guide](../../../docs/guides/data/default-route-cutover.md).
- [Connect SPA frontends](../../../docs/recipes/connect-spa-frontends.md) — `watch()` in React, Vue, and Svelte.

This is a demonstration, not a production template: the cutover endpoints and Studio exist only in Development, and
the sample enables HTTP MCP without asking callers to authenticate. The [product surface](../../../docs/reference/product-surface.md) remains the
authority for package maturity.

---

**Working with a coding agent?** [AGENTS.md](../../../AGENTS.md) at the repository root orients any agent to Koan's
application grammar, the evidence an application produces about itself, and the capability map.
