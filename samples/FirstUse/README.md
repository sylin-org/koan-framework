# Koan First Use

This is Koan's executable first-use contract (~35 lines of C#): one business entity, one controller, one bootstrap call, SQLite persistence, optimistic concurrency (`ETag` / `If-Match`), live SSE change streaming, runtime explanation, and a governed MCP projection over the same surface.

Read the application in this order:

1. [`Domain/Approval.cs`](Domain/Approval.cs) — the business model (`Entity` + `[Required, MaxLength(200)]` validation, `[Mcp]`, `[Access]`, `[StreamChanges]`, and `[Version]`).
2. [`Web/ApprovalsController.cs`](Web/ApprovalsController.cs) — the 1-line governed HTTP surface.
3. [`Program.cs`](Program.cs) — `[assembly: KoanApp(...)]` and the 4-line host bootstrap.

That is the meaningful application. The project and settings express infrastructure intent; there are no application repositories, database registrations, schema scripts, MCP tool handlers, SSE hubs, or health plumbing to maintain.

```powershell
dotnet run --project samples/FirstUse
```

Then create, update with optimistic concurrency (`ETag` / `If-Match`), stream live changes, and inspect facts:

```powershell
# 1. Create an approval (returns ETag header)
$created = Invoke-WebRequest -Method Post -Uri http://localhost:5000/api/approvals `
  -ContentType application/json -Body '{"subject":"Approve supplier invoice"}'
$etag = $created.Headers.ETag
$approval = $created.Content | ConvertFrom-Json

# 2. List and filter approvals
Invoke-RestMethod http://localhost:5000/api/approvals
$filter = [uri]::EscapeDataString('{"subject":"Approve supplier invoice"}')
Invoke-RestMethod "http://localhost:5000/api/approvals?filter=$filter"

# 3. Optimistic concurrency via [Version] + ETag / If-Match (reusing a stale ETag returns 412)
Invoke-RestMethod -Method Put -Uri "http://localhost:5000/api/approvals/$($approval.id)" `
  -Headers @{ 'If-Match' = $etag } `
  -ContentType application/json `
  -Body "{`"id`":`"$($approval.id)`",`"subject`":`"Approve supplier invoice`",`"state`":`"Approved`"}"

# 4. Subscribe to live SSE changes ([StreamChanges] + Sylin.Koan.Web.Sse)
curl.exe -N http://localhost:5000/api/approvals/stream

# 5. Inspect redacted runtime composition facts
Invoke-RestMethod http://localhost:5000/.well-known/Koan/facts
```

The filtered read is the REST query contract: `filter` contains URL-encoded JSON. `q` is not a filter and is refused with `400` unless application code gives it a meaning. This example is executable against FirstUse's elected SQLite adapter; other adapters advertise and negotiate their own filter execution support.

The exact URL is printed by ASP.NET Core and may differ when a launch profile or `--urls` is used. HTTP MCP is enabled by this sample's `appsettings.json` (`Koan:Mcp:EnableStreamableHttpTransport`) with `Koan:Mcp:RequireAuthentication` left at its default of `false`.

`Approval` declares `[Access(read: Access.Anyone, write: Access.Anyone, remove: "origin:local")]`: anyone who can reach the host can read, create, and update approvals over REST and MCP, and `origin:local` makes delete available over STDIO only, so HTTP callers cannot delete. The sample configures no authentication. `/.well-known/Koan/facts` answers only in Development, because `Koan:Web:ExposeObservabilitySnapshot` is not set.

When it is working well:

- the build refreshes the checked-in `koan.lock.json` without an extra project setting;
- startup identifies the composed modules and elected adapter;
- `POST /api/approvals` emits an `ETag` header and stale `If-Match` updates fail with `412 Precondition Failed`;
- `/api/approvals/stream` streams live `upserted` and `deleted` Server-Sent Events;
- `/.well-known/Koan/facts` explains the same runtime decisions to an operator;
- `koan://facts` gives an MCP client the identical redacted envelope;
- `POST /mcp` (`tools/list`) offers `approval_*` tools its origin is allowed to use, hiding local-only `approval_delete` from HTTP callers;
- a write made through MCP is immediately observable through the REST API and SSE stream.

Repository-owned source and clean-package evidence keep this sample aligned with the current public grammar. The [product surface](../../docs/reference/product-surface.md) remains the separate support and package-availability authority.

This is an executable first-use contract, not a production security template. Koan can supply the supported identity, authorization, token, trust, and tenancy primitives selected by package reference. The application still owns its policy declarations, exposed operations, credentials, HTTPS and network boundary, input validation, backups, and deployment controls. Before exposing any Koan host, follow the [security hardening checklist](../../docs/guides/security-hardening.md).

---

**Working with a coding agent?** [AGENTS.md](../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, the evidence an application produces about itself, and the capability map. If you lifted this sample out of the repository, start from the [agent retrieval map](https://github.com/sylin-org/koan-framework/blob/main/llms.txt).
