---
type: RECIPE
recipe: let-an-agent-use-my-app
title: "Let an outside agent use my application"
domain: mcp
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-08-24
  status: passed
  scope: docs/recipes/let-an-agent-use-my-app.md - cold-executed against published packages
    (Sylin.Koan.Mcp 1.0.12, Streamable HTTP): read-only entity advertised and served through MCP,
    mutation verbs filtered by AllowMutations=false, an [Access(all:"authenticated")] entity hidden
    from an anonymous caller's tools/list AND denied through tools/call (structured shortCircuit)
    while the same rule returns 401 over REST - parity proven on both surfaces
gets_you: "Your Entities exposed as MCP tools and resources, under the rules the rest of the app already has."
works_if: "The application has Entities and operations worth exposing, and a rule about who may use them."
costs: "Local transport adds nothing to operate. Remote transport is a public surface to secure like any API."
ingredients:
  - "one | MCP tools, resources, and transports | Sylin.Koan.Mcp"
  - "optional | human console over the same surface | Sylin.Koan.Mcp.Explorer"
  - "optional | operational tools for the running app | Sylin.Koan.Mcp.Operations"
  - "optional | authorization for the exposed operations | Sylin.Koan.Web.Auth"
---

# Let an outside agent use my application

One declaration turns an Entity into an agent-visible tool. There is no second domain model, no
mirrored service, and no hand-written tool handler.

## When this is the answer

"I want Claude to be able to check our inventory." "Let an assistant file tickets for us." "Expose this
to our internal agent."

The decisive question is **who is on the other end**, and it changes everything downstream:

- **A developer's own tooling on their machine** — a local transport, no public surface, low stakes.
- **A remote agent acting for a signed-in user** — a public surface with authentication, authorization,
  and audit, exactly like any other API. Nothing about MCP makes this lighter.
- **An autonomous agent acting for the business** — decide what it may change before exposing anything.

Then: **read or write?** Read-only exposure is a genuinely small, low-risk step and usually the right
first one. Write access is a security conversation, and the honest framing is "what could this do at
3am with nobody watching".

The rule that keeps this safe is simple to state and easy to skip: **the same authorization, tenant,
and lifecycle rules must govern MCP and HTTP.** If the agent surface reaches data by a different path,
it is a way around every check you wrote.

## Assembly

Scaffold a complete agent-ready starter directly from `Sylin.Koan.Templates` with `dotnet new koan-agent -o AgentDesk`, or add `Sylin.Koan.Mcp` to an existing application:

```powershell
dotnet new install Sylin.Koan.Templates
dotnet new koan-agent -o AgentDesk
```

```powershell
dotnet add package Sylin.Koan.Mcp
```

```csharp
using System.Linq.Expressions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Mcp;
using Koan.Web.Attributes; // [Command]
using Koan.Web.Authorization;
using Koan.Web.Endpoints;

public enum TicketStatus { Open, Resolved }

[Mcp("Support tickets")]
[Searchable] // auto-projects {entity}_search MCP tool
public class Ticket : Entity, IConfiguredEntity
{
    [Searchable(Weight = 2.0)]
    public string Subject { get; set; } = "";
    public string OwnerId { get; set; } = "";
    public TicketStatus Status { get; set; } = TicketStatus.Open;

    public static void Configure() => Lifecycle.States(t => t.Status, s => s
        .Initial(TicketStatus.Open)
        .On("resolve", from: TicketStatus.Open, to: TicketStatus.Resolved, access: "role:agent")); // projects ticket_resolve
}

[Command("POST /api/tickets/{TicketId}/escalate"), Access(write: "authenticated"), Mcp("Escalate a ticket")]
public record EscalateTicket(string TicketId, string Reason) : ICommand<Ticket>
{
    public async Task<Outcome<Ticket>> Run(CancellationToken ct) { /* ... */ throw new NotImplementedException(); }
}

public class TicketAccess : EntityAccess<Ticket>
{
    protected override Expression<Func<Ticket, bool>>? Owner => t => t.OwnerId == CurrentUserId;
    public override IAccessFilter<Ticket> Constrain(IAccessFilter<Ticket> q, AccessAction a)
        => Principal.IsInRole("agent") ? q : q.Where(Owner);
}
```

The same model already exposed over HTTP becomes agent-visible; the governance travels with it.
`[Mcp]` on an `Entity` exposes Entity tools, `[Mcp]` on an instance method projects that domain
verb as `{entity}_{method}`, `Lifecycle.States(...)` transitions automatically project `{entity}_{verb}`
tools, `[Command("POST /api/..."), Mcp("...")]` projects idempotent write commands as MCP tools,
and `AiPlaybook<TIn, TOut>` / `AiAgent` types decorated with `[Mcp]` also project directly (see
[build durable AI workflows](build-durable-ai-workflows.md)).
`koan://facts`, `koan://entities`, and `koan://self` describe the application to whatever connects;
any `[Embed]` Entity gains `{entity}_semantic_search` (`Sylin.Koan.Data.AI`) and any `[Searchable]`
Entity gains `{entity}_search` automatically (see [search by keyword](search-by-keyword.md)).
`[Privileged]` and `[Secret]` fields are stripped from all MCP tool outputs, and `EntityAccess<T>`
row constraints apply equally to domain verbs and pre-Top-K semantic/full-text search.

Two facts that bite when you skip them:

- **`[Access]` actions you do not name are OPEN.** `[Access(read: "authenticated")]` still lets
  anyone write. Name every action or use `all:` — `[Access(all: "authenticated")]`.
- **Streamable HTTP is secure opt-in**: set `Koan:Mcp:EnableStreamableHttpTransport=true`
  (route defaults to `/mcp`). Without it the edge does not exist and clients get a 404.

Depth: [agent-native howto](../guides/mcp-agent-native-howto.md) ·
[MCP over HTTP/SSE](../guides/mcp-http-sse-howto.md).

## Prove it

1. **Behavior** — a client discovers the tools and an allowed read works.
2. **Composition** — assert the exposed toolset is exactly what you intended. The failure mode here is
   exposing more than you meant, which no happy-path test detects.
3. **Correction** — a denied action is denied *through MCP*, not only through HTTP; an unauthenticated
   caller on a remote transport gets nothing; audit evidence exists for actions taken.

Write the negative tests against the agent surface specifically. Passing HTTP tests prove nothing about
this one.

## Boundaries

- Exposure is not authorization. `[Mcp]` says visible, not permitted.
- A local transport is not a security boundary; anything that can run the process can use it.
- Koan does not decide what an autonomous agent *should* do. Bounds are yours.

## Interacts with

**Authorization and tenancy.** Both must reach the agent surface, or it becomes the way around them.

**Human review.** Agent-initiated writes into an explicit draft state with human approval transitions
is the shape most teams want before letting a model publish records directly.
