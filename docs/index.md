---
type: GUIDE
domain: framework
title: "Koan documentation"
audience: [developers, operators, architects, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: public documentation home and reader paths
---

# Bring an idea

Koan starts with the thing your application is about.

```csharp
public class Todo : Entity
{
    public string Title { get; set; } = "";
}

[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

That is enough for a persisted, queryable API in the Koan web starter. From there, the same `Todo`
can gain composable `Where(...)` / `Select(...)` / aggregate scopes, declarative `Lifecycle.States(...)` transitions, `[RenamedFrom]` schema evolution, `[Unique]`
and `[Ttl]` policies, `[Command]` endpoints, semantic and keyword search (`[Embed]`, `[Searchable]`),
durable work (`JobContext.Step`, `AiPlaybook.RunDurable`), transactional-outbox events, identity, multi-tenancy, `[Privileged]` / `[Pii]` / `[Secret]` field policies
with `EntityAccess<T>` parity, `BlobRef` / `MediaRef` attachments with automatic cleanup, structured
AI workflows (`Understand<T>`, `Verify`, `AiImage`, `AiAgent`, `AiPlaybook`), a zero-build typed client (`/_koan/client.mjs`), Unified Development Studio (`/_koan`), or a governed agent
surface (`[Mcp]`) without turning into a different application at every layer.

## State your need, not package IDs

Say what the application should do — *"search by meaning"*, *"keep customers apart"*, *"bind the
SQL tables we already have"* — and route it through the
[Outcome Quick-Router](reference/capability-map.md#outcome-quick-router-start-here): nine needs, each
with its recipes, a Recommended Default Stack, and the Additional Supported Engines that keep the same
code. The same routing is data in [outcomes.json](reference/outcomes.json) and, in a running
application, the Development Studio's **Capabilities & Needs** tab. Flat SQL tables through the
Columns layout, document stores, vector indexes, and agent surfaces share one Entity grammar —
[see how](getting-started/overview.md).

## Start where you are

- **[Make your first Koan application](getting-started/quickstart.md)** — Go from a single `.cs` file
  or a template to stored data and a working API in 30 seconds.
- **[Bring Koan into an application you already have](getting-started/adopt-existing-app.md)** — Add
  one Entity boundary while your controllers, services, EF models, and deployment stay put.
- **[Run an application with a story](../samples/README.md)** — Tend a garden with agentic Market Day
  AI (`04-MarketDay`), run an AI ops desk (`PulseDesk`), organize a photo vault (`SnapVault`), or
  reconcile customers (`CustomerCanon`).
- **[Let an agent meet your application](reference/agents/index.md)** — Expose the same model, domain
  verbs, playbooks, and access rules through MCP—without building a second agent API.

## Let the idea grow

- [Store and query it](reference/data/index.md), then [give it an HTTP surface](reference/web/index.md).
- [Know who is acting](reference/identity/index.md) and keep tenant boundaries and `[Pii]` fields protected.
- [Run durable work and communicate](reference/work/index.md) without inventing a parallel work model.
- [Add AI, semantic search, playbooks, and agents](reference/ai/index.md), or [work with files and media](reference/state-content/index.md).
- [Turn imperfect arrivals into trusted records](reference/canon/index.md).
- Switch stores, vector engines, or Cloud/CLI/local AI runtimes through `Koan:Providers` without
  rewriting application code.

Add what the application asks for. The domain code should remain the easiest part to recognize.

## Look behind the magic

- [Decide whether Koan fits](architecture/index.md) (including 2025–2026 landscape comparison and NativeAOT).
- [See what works today](reference/what-works.md).
- [Troubleshoot a running application](support/troubleshooting.md).
- [Orient a coding agent](../llms.txt).

> Koan 2.0 is the stable .NET 10 release train. Every active package ships on it.
