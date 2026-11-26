---
type: REFERENCE
domain: mcp
title: "Entity MCP surface"
audience: [ai-agents, developers]
status: current
last_updated: 2026-08-24
framework_version: v1.0.0
validation:
  date_last_tested: 2026-08-24
  status: passed
  scope: docs/capabilities/agents/entity-mcp.md - cold-executed against published packages
    (Sylin.Koan.Mcp 1.0.12, Streamable HTTP): anonymous tools/list advertises exactly the read-only
    allowed set (AllowMutations=false filtered mutation verbs; an [Access(all:"authenticated")]
    entity fully hidden), seeded rows returned through tools/call, invoking a filtered verb errors,
    and the SAME rule denies via MCP (structured shortCircuit) and via REST (401)
---

# Entity MCP surface

Make selected Entity operations and business workflows discoverable to an MCP client without
mirroring the model or writing CRUD tool handlers.

## You need

| Piece | Package | Note |
|---|---|---|
| Entity tools, resources, STDIO, and HTTP transport | `Sylin.Koan.Mcp` | `[McpEntity]` opts in one Entity |
| Human inspection console (optional) | `Sylin.Koan.Mcp.Explorer` | shows the caller-visible governed surface |
| Governed Jobs and Cache operations (optional) | `Sylin.Koan.Mcp.Operations` | exact grants, confirmation, and audit for operations |
| Authenticated remote callers (optional) | `Sylin.Koan.Web.Auth` | transport authentication is not business authorization |

## The constraint box

> **The constraint:** MCP and HTTP must reach the same authorization, tenant, filtering, and
> lifecycle rules. Exposure and `AllowMutations = false` are not authorization. Remote HTTP is a
> public surface; STDIO trusts the local process owner and must not be relayed as though it carried
> HTTP identity.

## Choose exposure and reach separately

| Decision | First posture | When to widen |
|---|---|---|
| Read or write | expose read-only operations first | add mutations only after deciding what the agent may do unattended |
| Entity operation or custom workflow | reuse generated Entity operations | mark the action `[Tool]` for a named business action that has a route, and use `[McpTool]` only for one with none |
| Local or remote | STDIO when the client owns the local process | Streamable HTTP only when a network client must connect — it is secure opt-in: `Koan:Mcp:EnableStreamableHttpTransport=true` (default `/mcp`) |
| Human inspection | facts and caller-visible resources first | add Explorer when operators need governed try-it |

Generated tools are named `{Name}_{operation}` (e.g. `article_collection`, `article_get_by_id`), and
`[Embedding]` Entities with `Sylin.Koan.Data.AI` also project `{Name}_semantic_search` automatically.
`AllowMutations = false` filters persisting verbs but keeps `new` — a non-persisting factory for
client-side construction.

## Leaves

- **Build and MCP-specific negative proof:**
  [let an agent use the app](../../recipes/let-an-agent-use-my-app.md)
- **Authoring contract:** [agent-native guide](../../guides/mcp-agent-native-howto.md)
- **Remote transport contract:** [HTTP transport guide](../../guides/mcp-http-sse-howto.md)
- **Package contract:** runtime mechanics and boundaries:
  [MCP README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Mcp/README.md)

`koan://self`, `koan://entities`, and `koan://facts` let the client inspect what this caller can use
and why it composed.
