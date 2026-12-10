---
type: REFERENCE
domain: mcp
title: "Agent surfaces"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/capabilities/agents.md - route table verified against leaf targets including state-machine verbs, [Command] tools, and EntityAccess<T> parity
---

# Agent surfaces

There is no second agent-specific domain model to drift. MCP projects your application's Entities
(including `Lifecycle.States` verbs, `[Searchable]` / `[Embed]` search, and `[Command]` tools) and
`[Tool]` / `[McpTool]` routes to external clients while enforcing the exact same `[Access]`,
`EntityAccess<T>`, and `[Privileged]` / `[Secret]` redaction rules as HTTP - the agent sees only
what you exposed.

## Route by need

| The request says | Fetch |
|---|---|
| "let Claude (or any MCP client) work with my Entities" | [Entity MCP surface](agents/entity-mcp.md) |
| "what would an agent actually see?" | [Entity MCP surface](agents/entity-mcp.md) - caller-visible operations, then `$koan-explain` |

## Standing constraints

- For declared access, advertisement is enforcement: a caller's tool list contains only what its identity may use.
  A forbidden Entity, operation, or field does not appear at all. An Entity that declares no `[Access]` follows
  `Koan:Web:Authorization:DefaultDecision` (default `Allow`), so its tools are advertised until that is `Forbid`.
- `AllowMutations = false` removes mutation tools; it is a projection switch, not an
  authorization system - `[Access]` remains the authority.

## Do not, at this level

- Do not hand-write tool manifests, JSON schemas, or dispatch handlers beside the projection.
- Do not build a mirrored "agent DTO" model - attributes shape what the same model shows.

For the one-screen maturity view, see
[Agent surfaces in the capability map](../reference/capability-map.md#agent-surfaces).
