---
type: REFERENCE
domain: mcp
title: "Agents"
audience: [developers, operators, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-27
  status: verified
  scope: governed MCP Entity, domain-verb, AI work, tool, resource, and transport entry points
---

# Agent, meet your app.

Your `Todo` already persists. It may already have an HTTP API. Add Koan's MCP package and one
declaration:

```powershell
dotnet add package Sylin.Koan.Mcp
```

```diff
+using Koan.Mcp;
+
+[Mcp("Work the team intends to finish")]
 public class Todo : Entity;
```

**That's it.**

An MCP client can now discover `Todo`, understand its shape, and use the operations available to
that caller.

Same Entity. Same data. Same access rules.

No second domain model. No mirrored service. No handwritten CRUD tools. The ordinary `AddKoan()`
host stays exactly as it is—the package reference brings MCP into the application.

## One idea, every doorway

```csharp
[Mcp("Work the team intends to finish")]
public class Todo : Entity;

[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

A Todo created by an agent is immediately visible through the HTTP API. A Todo created through HTTP
is immediately available to the agent. Both reach the same model and the same application policy.

## Expose domain verbs and AI work

`[Mcp]` works in three places across the same governed pipeline:

1. **On an `Entity` class** — `[Mcp("...")]` (concise alias for `[McpEntity]` defaulting to tool
   exposure) projects Entity CRUD, query, `{entity}_search` (full-text / hybrid search),
   `{entity}_{verb}` state-transition tools (for `Lifecycle.States(...)`), and `[Embed]` semantic
   search tools.
2. **On a domain-verb `Entity` instance method** — mark a business method on an `[Mcp]` entity to
   project a typed tool that loads the target entity by `id`, enforces `[Access]` and
   `EntityAccess<T>` row constraints, runs the method, and returns the updated entity:

```csharp
[Mcp("Garden bed watering reminder", Name = "reminder")]
public class Reminder : Entity
{
    public string Notes { get; set; } = "";

    [Mcp("Acknowledge a watering reminder once the plot has been watered")]
    public Task<Reminder> MarkWatered(string? notes = null, CancellationToken ct = default)
        => Acknowledge(notes ?? "Watered.", ct);
}
```

3. **On an `AiPlaybook<TIn, TOut>`, `AiAgent`, or `AiJudge`** — decorate an `IAiWork` type with
   `[Mcp("...")]` to project it as an MCP tool (for example `harvest_listing_studio`), sharing the
   same schema and `[Access]` gate:

```csharp
[Mcp("Prepare a Market Day harvest listing, grounding check, and poster for a produce item")]
public class HarvestListingStudio : AiPlaybook<Produce, HarvestPackage>
{
    public override Task<HarvestPackage> ExecuteAsync(Produce produce, CancellationToken ct = default)
        => Run(produce, ct);
}
```

## The magic respects your walls

An agent sees only what you deliberately expose and what its identity may use.

| Write this | The agent gets |
|---|---|
| `[Mcp("...")]` (or `[McpEntity]`) on an Entity | Entity CRUD, query, `{entity}_search`, and `{entity}_{verb}` state-transition tools |
| `[Mcp("...")]` on an Entity instance method | One typed domain-verb tool (`{entity}_{method}`, e.g. `reminder_mark_watered`) enforcing `EntityAccess<T>` |
| `[Mcp("...")]` on `AiPlaybook<TIn, TOut>` / `AiAgent` / `AiJudge` | That AI workflow exposed as a typed MCP tool |
| `[Command("POST /api/...")]` with `[Tool]` / `[Mcp]` | One command tool executing `Outcome<T>` with the same input and gate |
| `[Access(...)]` and `EntityAccess<T>` | The same gate, pre-TopK search pushdown, and row boundaries used by other Entity surfaces |
| `[Privileged]` / `[Classified]` / `[Secret]` | Sensitive fields stripped from MCP schemas, outputs, and caller filters automatically |
| `[Tool]` on a controller or action | That route as a tool: one definition, with the same input, gate, refusals and effect |
| `[McpTool]` | One business action with no route |
| `analytics_list_questions` / `analytics_ask` | Declared analytics questions over entities (no free-form SQL) |
| `[McpDescription]` and `[McpIgnore]` | A clearer schema with only the fields you intend |
| `[McpReadOnly]`, `[McpDestructive]`, and `[McpIdempotent]` | Useful behavioral hints on a custom tool |
| `IMcpResourceProvider` | An inspectable `koan://...` resource |

A forbidden Entity, operation, relationship, or field simply does not appear for that caller. Failed
calls preserve the application's access, input, capability, and correlation details so the client
can respond intelligently.

Referencing MCP does **not** expose every Entity or method, invent an authorization policy, or turn
behavioral hints into enforcement. Your application still decides who may do what.

## Start close. Open the network deliberately.

STDIO is the default: ideal when a local client owns the Koan process.

Streamable HTTP is available when an MCP client must reach the application over a network. Enable it
deliberately, then apply the same authentication, authorization, origin, proxy, and TLS decisions you
would to any other application endpoint. MCP does not create those policies for you.

## Let the application introduce itself

An agent does not have to guess what it connected to:

- `koan://self` introduces the application.
- `koan://entities` describes the Entity operations available to this caller.
- `koan://facts` explains what Koan composed, with sensitive values redacted.

## Make the next move

- [Build an agent-native workflow](../../guides/mcp-agent-native-howto.md)
- [Reach Koan over MCP HTTP](../../guides/mcp-http-sse-howto.md)
- [See what works today](../what-works.md)
