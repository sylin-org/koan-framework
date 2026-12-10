---
type: REFERENCE
domain: mcp
title: "Entity MCP surface"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/capabilities/agents/entity-mcp.md - [Mcp] on Entities, domain-verb methods, Lifecycle.States verbs, [Command] tools, EntityAccess<T> parity, [Privileged] redaction, and AiPlaybook/AiAgent
---

# Entity MCP surface

Make selected Entity operations, domain-verb Entity instance methods, and declarative AI workflows
discoverable to an MCP client without mirroring the model or writing CRUD tool handlers.

## You need

| Piece | Package | Note |
|---|---|---|
| Entity, domain-verb, and AI-work tools, resources, STDIO, and HTTP transport | `Sylin.Koan.Mcp` | `[Mcp]` opts in an Entity, an Entity instance method (e.g. `MarkWatered`), or an `AiPlaybook` / `AiAgent` |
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
| Read or write | mutations are on by default (`AllowMutations` defaults to `true`); start read-only with `[Mcp(AllowMutations = false)]` | keep mutations, or add `[Mcp]` domain verbs, only after deciding what the agent may do unattended |
| Entity operation, domain verb, or AI work | reuse generated Entity operations (`[Mcp]` on Entity) | add `[Mcp]` on domain-verb Entity instance methods (`reminder_mark_watered`), `[Mcp]` on `AiPlaybook`/`AiAgent` (`harvest_listing_studio`), `[Tool]` on a routed action, or `[McpTool]` for an unrouted action |
| Local or remote | STDIO when the client owns the local process | Streamable HTTP only when a network client must connect — it is secure opt-in: `Koan:Mcp:EnableStreamableHttpTransport=true` (default `/mcp`) |
| Human inspection | facts and caller-visible resources first | add Explorer when operators need governed try-it; it is served in Development only unless `Koan:Mcp:Explorer:Enabled` is set |

Generated Entity tools are named `{Name}_{operation}` (e.g. `article_collection`, `article_get_by_id`),
domain-verb methods on `[Mcp]` Entities project `{Name}_{method}` (e.g. `reminder_mark_watered`),
`Lifecycle.States(...)` transitions project `{Name}_{verb}` automatically when `AllowMutations = true`,
`[Command]` records carrying `[Mcp]` or `[Tool]` project directly as governed tools, `[Searchable]`
Entities project `{Name}_search`, and `[Embed]` Entities with `Sylin.Koan.Data.AI`
also project `{Name}_semantic_search` automatically. Every tool enforces `EntityAccess<T>` row
constraints (including domain-verb `Read` and `Update`/`Delete` checks) and strips `[Privileged]` /
`[Classified]` / `[Secret]` properties (`McpFieldPolicy`).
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
