---
type: GUIDE
domain: core
title: "State your need, not package IDs"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: outcome routing from a stated need to recipes, default stacks, and the Studio Capabilities & Needs tab
---

# State your need, not package IDs

Koan is organized around what you want the application to do. You say *"let people sign in"*,
*"search by meaning"*, or *"bind the SQL tables we already have"*; Koan answers with a recipe, a
recommended default stack, and the alternatives that keep the same code.

## Three places that answer the same question

- **[Outcome Quick-Router](../reference/capability-map.md#outcome-quick-router-start-here)** — nine
  plain-English needs, each with its recipes, a **Recommended Default Stack**, and the **Additional
  Supported Engines** you can swap in later.
- **[outcomes.json](../reference/outcomes.json)** — the same routing as data, generated from the
  [recipes](../recipes/index.md), for coding agents and tools.
- **Development Studio → Capabilities & Needs** — in a running application with the Studio enabled
  (`GET /_koan`), the modules this host composed, which recipes are already active, partial, or
  available, and the install lines and agent prompt for the next step.

## One Entity grammar across paradigms

The model you write does not decide the paradigm you are locked into:

```csharp
public class Order : Entity
{
    public string Customer { get; set; } = "";
    public decimal Total { get; set; }
}
```

The same `Order` can live in a document store, a relational store, or bind to flat SQL tables you
already own through the Columns layout (CoreOnly-proven on SQLite and DuckDB; see
[adopt and migrate legacy databases](../recipes/adopt-and-migrate-legacy-databases.md)). It can gain
vector search with `[Embed]`, keyword search with `[Searchable]`, and an agent surface with `[Mcp]`
without becoming a different application. Changing the backend changes a package reference,
configuration, and at most the Entity's storage declaration (data moves through verified Cutover);
the guarantees each backend actually offers are negotiated at startup and
reported in facts, so same syntax never pretends to be backend parity.

## Next

- [Build your first Koan application](quickstart.md)
- [Bring Koan into an application you already have](adopt-existing-app.md)
- [Ask a coding agent to do it](agent-prompts.md)
