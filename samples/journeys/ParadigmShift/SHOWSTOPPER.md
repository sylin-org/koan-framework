# ParadigmShift in 60 seconds

A recording script for the [ParadigmShift](README.md) showcase: one `Order` Entity adopts a table another system
owns, serves it to people and agents, and moves to a document store live without a code change. Every command
below targets the sample as committed. The HTTP and MCP steps are proven by `Koan.Samples.ParadigmShift.Tests`; the
browser steps (Studio sign-in and the live `watch()` table) are manual, so rehearse them once before recording.

## Before you press record

Terminal 1 (fresh data every take):

```powershell
cd samples/journeys/ParadigmShift
Remove-Item -Recurse -Force .koan -ErrorAction SilentlyContinue
.\start.bat
```

Terminal 2:

```powershell
$api = 'http://localhost:5095'
$mcp = @{ Uri = "$api/mcp"; Method = 'Post'; ContentType = 'application/json'; Headers = @{ Accept = 'application/json, text/event-stream' } }
```

Browser:

- Tab A: open `http://localhost:5095/_koan` and sign in once on the local test identity page (Development only).
  Then open `http://localhost:5095/_koan/studio/schema?entity=Order` in the same tab.
- Tab B: open `http://localhost:5095/_koan/client.mjs`, open DevTools, and paste:

```js
const { koan } = await import('/_koan/client.mjs');
const orders = koan.orders.watch();
orders.subscribe(s => console.table(s.items.map(o => ({ id: o.id, customer: o.customer, status: o.status }))));
```

Editor: `Domain/Order.cs` open.

## The take

**0:00 — "This table isn't ours."** Show `Domain/Order.cs`. Point at `[Storage(Name = "legacy_orders", Layout = StorageLayout.Columns)]`,
the `[Column]` names, `[Stored(True = "Y", False = "N")]`, `[Stored(Format = "yyyyMMdd")]`, and the one-letter
`[StoredValue]` codes. If `sqlite3` is installed, show the raw rows:

```powershell
sqlite3 .koan/legacy-orders.db "select * from legacy_orders"
```

**0:10 — Koan explains the binding.** Tab A (Studio schema): point at `"layout": "columns"`, `status_cd` bound to
`Status`, `rush_flag` bound to `Rush`. Nothing was migrated; no row was read to produce this.

**0:20 — People get an API.** Terminal 2:

```powershell
irm $api/api/orders | ft id, customer, rush, orderedOn, status
irm -Method Post $api/api/orders/SO-1001/approve | select id, status
irm -Method Post $api/api/orders/SO-1003/approve
```

Point at: decoded dates and flags, no `email` anywhere (`[Pii]`), `SO-1001` is now `Approved`, and the shipped
`SO-1003` is refused with `409` by the state machine. Tab B's table updates on its own.

**0:30 — Agents get the same rules.** Terminal 2:

```powershell
(irm @mcp -Body '{"jsonrpc":"2.0","id":1,"method":"tools/list"}').result.tools.name
irm @mcp -Body '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"order_approve","arguments":{"id":"SO-1002"}}}'
```

Point at: `order_approve`, `order_ship`, `order_cancel` came from `Lifecycle.States`; the agent's write appears in
Tab B, and its result has no email either.

**0:40 — Change the paradigm.** Terminal 2:

```powershell
(irm $api/api/cutover).canRun
(irm -Method Post $api/api/cutover).active.source
```

Point at: `True`, then `Next`. Every row was copied into a document store, verified, and made the default route,
while the app kept running.

**0:50 — Nothing else changed.** Terminal 2, the same verbs:

```powershell
irm -Method Post $api/api/orders/SO-1001/ship | select id, status
irm @mcp -Body '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"order_ship","arguments":{"id":"SO-1002"}}}'
```

Refresh Tab A: `"layout": "document"`. If `sqlite3` is installed, show where the orders live now:

```powershell
sqlite3 .koan/orders-next.db "pragma table_info(legacy_orders)"
```

Two columns, `Id` and `Json`. Close on `Domain/Order.cs`: the file did not change.

## Notes for the voice-over

- Act 1 needs no migration because the Default source is `StorageLifecycle: External`: Koan issues no DDL there.
- `[Pii(Wire = WirePolicy.Redact)]` keeps `email` off REST, the client, the change stream, and MCP results while it
  stays in storage.
- The move is the Cutover package's own `Plan()` and `Run()`; `Web/CutoverController.cs` only exposes them in
  Development.
- Keyword search is not in this demo: `[Searchable]` needs an index, and Koan never alters a table it does not own.
