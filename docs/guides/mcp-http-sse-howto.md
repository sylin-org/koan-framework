---
type: GUIDE
domain: mcp
title: "MCP over HTTP"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: verified
  scope: Streamable HTTP source contract, security posture, and focused integration evidence
related_guides:
  - entity-capabilities-howto.md
  - authorization-howto.md
  - oauth-server-howto.md
---

# MCP over HTTP

Use this surface when an MCP client has to reach the application across a network. When a local client
owns the server process and no HTTP boundary is involved, STDIO is the simpler answer and stays the
default.

What it needs is small: a Koan Web application, a reference to `Koan.Mcp`, at least one `[Mcp]`
(`Entity`, domain verb, or `AiPlaybook`/`AiAgent`) or `[McpTool]` surface, and `Koan:Mcp:EnableStreamableHttpTransport=true`. What it gives back is one
Streamable HTTP endpoint -- `/mcp` unless you move it -- carrying the tools and resources *that
caller* may use.

A working exchange looks like this: the client initializes, discovers only the tools its identity can
invoke, calls them through `POST /mcp`, and can read the same runtime facts an operator sees. Each
request stands alone: there is no session, and each is answered as the caller its own credential names.
Everything that goes wrong does so nameably -- a rejected protocol version, content negotiation the
endpoint cannot satisfy, a tool that is not available, or a caller the gate denies.

## Shortest supported path

MCP is a supported extension, and the repository verifies this path from source and from the packaged
candidate alike.

Reference Koan MCP and Web in the application closure, then expose business data or workflows:

```csharp
using Koan.Data.Core.Model;
using Koan.Mcp;

[Mcp(
    "A product in the public catalog",
    Name = "product",
    AllowMutations = false)]
public class Product : Entity
{
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
    public bool IsDiscontinued { get; set; }
}
```

Keep the normal Koan bootstrap:

```csharp
using Koan.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();
```

Enable the network transport:

```json
{
  "Koan": {
    "Mcp": {
      "EnableStreamableHttpTransport": true,
      "Exposure": "Tools"
    }
  }
}
```

The package reference is the registration: `AddKoan()` maps the protocol routes and owns the host
handle. Application code declares entities and leaves the wiring to the module.

## Streamable HTTP sequence

One base route, and every request on its own (SEC-0039):

| Request | Required intent | Result |
|---|---|---|
| `POST /mcp` with `initialize` | Negotiate the protocol version | `200` with one JSON object; no session id |
| `POST /mcp` with a request | Send `tools/list`, `tools/call`, `resources/*`, or `ping` | `200` with one JSON-RPC response object |
| `POST /mcp` with a notification | Send a message with no JSON-RPC id | `202` with no body |
| `GET /mcp` | Anything but a browser | `405`, `Allow: POST`: there is no stream to open |
| `DELETE /mcp` | Anything | `405`: there is no session to end |

For `POST`, send `Accept: application/json, text/event-stream`. The first request carries the
protocol version in `initialize.params`; later requests send `MCP-Protocol-Version`. A `Mcp-Session-Id`
a client still sends means nothing.

```bash
curl -i -X POST http://localhost:5000/mcp \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"probe","version":"1.0"}}}'
```

Then list tools, in a request of its own:

```bash
curl -X POST http://localhost:5000/mcp \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -H "MCP-Protocol-Version: 2025-06-18" \
  -d '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
```

A normal MCP client performs this negotiation. Application code should not implement JSON-RPC.

## Tool authoring and discovery

`[Mcp]` (and `[McpEntity]`) projects applicable Entity operations through the same endpoint service, `EntityAccess<T>` row constraints (`SEC-0042` — across CRUD, `{entity}_search` / `{entity}_semantic_search`, and `[Mcp]` domain verbs), and `[Privileged]`/`[Secret]` redaction (`SEC-0041`) as REST. Entities with `[Searchable]` project `{entity}_search`, `Lifecycle.States(...)` projects `{entity}_{verb}` transition tools (`DATA-0178`), and `[Command]` + `[Mcp]` records project idempotent command tools (`DATA-0177`). `AllowMutations=false` removes generated mutation tools; it is not authorization.

Use a `[Mcp]` domain-verb method directly on the Entity (or a `Toolset` `[McpTool]` / `[Mcp]` `AiPlaybook` for cross-entity workflows) rather than recreating Entity CRUD:

```csharp
public class ProductTools : Toolset
{
    [McpTool(
        Name = "product_discontinue",
        Description = "Discontinues a product that is no longer sold.",
        IsMutation = true)]
    public async Task<string> Discontinue(string id, CancellationToken ct = default)
    {
        var product = await Product.Get(id, ct);
        if (product is null) return "Product not found.";

        product.IsDiscontinued = true;
        await product.Save(ct);
        return "Product discontinued.";
    }
}
```

Give workflow mutations `IsMutation=true`. Their input schema advertises the reserved
`dry_run: boolean` control. Koan cannot inspect arbitrary imperative effects, so `dry_run=true` does
not execute a custom verb; it returns an honest partial rehearsal with
`meta.diagnostics.rehearsable=false`. Generated Entity mutations can run the framework-owned
validation path and return a prospective state delta without committing.

Ordinary Entity property names are valid schema descriptions. Add `[McpDescription]`,
`[Description]`, or `[Display(Description=...)]` when a property needs richer agent guidance; missing
optional prose is not a startup warning.

Use `[McpIgnore]` for fields that must not cross the agent surface. Directional input/output
exclusion is supported. This is a static type-level projection, not a per-caller data policy; use
Entity access declarations and constraints for caller-specific authority.

## Inspect the running surface

- `tools/list` is the authoritative caller-visible tool catalog.
- `koan://self` introduces the usable Entity and custom-workflow surface.
- `koan://entities` describes Entity tools only; it may be empty in a custom-tool-only application.
- `koan://facts` returns the same versioned, redacted runtime fact envelope as
  `/.well-known/Koan/facts`.

Advertisement and invocation use the same caller-aware projection. A disabled or unauthorized tool
is absent from discovery and cannot be reached by calling its name directly.

## Security posture

The edge has no authentication of its own (SEC-0039). A caller signs in with its own credential, a person
and an agent alike, and the application's authentication finds it at `/mcp` as on any route; a tool call
carries that credential to the route it reaches. A caller with none is a visitor, whom each tool's gate
judges as each route's does. For a production edge:

1. serve MCP over HTTPS;
2. declare Entity access and custom-tool scopes for business authority: they are the door;
3. keep `Koan:Web:RefuseCrossSiteWrites` on, its default, so a page of another site cannot drive tools with a
   person's cookie; `/mcp` also takes `application/json` alone, which such a page cannot send without a preflight;
4. set `RequireAuthentication` only to close the door to visitors, who are then answered as the
   application's authentication answers anyone signed out;
5. keep the Host guard in mind: the request's `Host` must be one the application is known by (its base URL's
   host, a loopback name, or the host of an `AllowedOrigins` entry). In Production, with no base URL
   named, an unknown host is refused, so name the application's base URL;
6. configure `AllowedOrigins` when browser clients on another origin are permitted;
7. set `MaxConcurrentCalls`, and keep `CallTimeoutSeconds` and `MaxRequestBodyBytes` at a bound you accept;
8. keep operational toolsets disabled unless explicitly needed and grant-gated.

A bearer from Koan's OAuth server is the caller at `/mcp` when Web Auth's resource edge is on
(`Koan:Web:Auth:ResourceServer:Enabled`), for the application's own resource (SEC-0025).

See [OAuth server](oauth-server-howto.md) for token acquisition and
[authorization](authorization-howto.md) for the Entity/tool authority model.

## Configuration reference

| Option | Default | Meaning |
|---|---:|---|
| `EnableStdioTransport` | `true` | Host the local process-owned transport |
| `EnableStreamableHttpTransport` | `false` | Host the primary Streamable HTTP edge |
| `HttpRoute` | `/mcp` | Shared base route for MCP over HTTP |
| `RequireAuthentication` | `false` | Close the door to anyone the application's authentication did not find |
| `EnableCors` | `false` | Enable the MCP CORS policy |
| `AllowedOrigins` | empty | Origins a browser may send besides the application's own base URL. Also the CORS origins when CORS is enabled, and each entry's host counts as a known `Host` |
| `MaxRequestBodyBytes` | `1048576` | Largest POST body; zero or less removes the cap |
| `CallTimeoutSeconds` | `120` | Longest one call may run; zero or less leaves only the client's disconnect as the bound |
| `MaxConcurrentCalls` | `0` | Most calls dispatched at once; zero or less sets no limit. Read once, when the transport is built |

A request is refused when its `Host` is not one the application is known by, or when its `Origin` is
neither the base URL's nor one `AllowedOrigins` names. A request with no `Origin` passes the second check.
Loopback hosts always pass the Host check.

## Failure interpretation

| Observation | Meaning | Action |
|---|---|---|
| `400` after negotiation | Unsupported protocol contract | Send the negotiated `MCP-Protocol-Version` |
| `401` | The credential was refused, or the door is closed to visitors | Sign in as the application asks, or fix the credential |
| `403` or a structured short-circuit | Caller lacks business authority, or the `Host` or `Origin` is not the application's | Correct grants, or name the base URL or `AllowedOrigins`; do not retry unchanged |
| `413` | The POST body is over `MaxRequestBodyBytes` | Send a smaller message |
| `429` with `Retry-After: 1` | `MaxConcurrentCalls` calls are already running | Retry after a pause |
| `504` | The call ran past `CallTimeoutSeconds` | Shorten the work or raise the limit |
| `405` on `GET` or `DELETE /mcp` | There is no stream and no session | POST each request on its own |
| `406` | POST does not accept the supported response media types | Send both JSON and event-stream in `Accept` |
| Tool absent from `tools/list` | Not composed, disabled, or not permitted for this caller | Inspect `koan://self`, `koan://facts`, and access configuration |

## Verified evidence and limits

Run the current real-host Streamable HTTP evidence from a source checkout:

```powershell
dotnet test tests/Suites/Mcp/Koan.Mcp.Streamable.IntegrationTests/Koan.Mcp.Streamable.IntegrationTests.csproj -c Release
```

The suite covers negotiation, content handling, requests that stand alone, authorization and Explorer
coexistence. The broader conformance suite covers tool schema, access projection, resources, dry-run
behavior, and Entity execution.

Current evidence does not certify every reverse proxy, every MCP client, or exactly-once custom-tool
effects. Nothing is kept between requests, so any node can answer any request.

See [AI-0037](../decisions/AI-0037-mcp-streamable-http-transport.md) for the transport decision and
the [MCP module contract](../../src/Koan.Mcp/README.md) for the shortest application-facing summary.
