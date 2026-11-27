---
id: WEB-0092
slug: four-tier-single-generic-entity-controllers-and-governed-mcp-verbs
domain: Web
status: Accepted
date: 2026-11-27
title: Four-tier single-generic entity controllers, unified [StreamChanges] SSE discovery, and governed [Mcp] verbs
amends:
  - ARCH-0092
  - WEB-0087
related:
  - ARCH-0141
  - ARCH-0146
  - DATA-0172
  - SEC-0004
  - WEB-0084
  - WEB-0086
---

# WEB-0092: Four-tier single-generic entity controllers, unified [StreamChanges] SSE discovery, and governed [Mcp] verbs

## Context

Retiring CRTP (`DATA-0172`) and introducing compiled `EntityShape<TEntity>` (`ARCH-0147`) removed the need for two-parameter `EntityReadController<TEntity, TKey>` declarations where controllers only repeated the entity's key type. At the same time, real applications needed:

- progressive REST surface tiers between read-only, single-row writes, bulk operations, and full CRUD;
- automatic `[StreamChanges]` SSE discovery regardless of which controller tier an entity uses;
- one concise `[Mcp]` surface marker covering entities, domain-verb instance methods on entities (such as `[Mcp] MarkWatered`), `AiPlaybook`, and `AiAgent`, governed by the exact same `[Access]` and `[CurrentTenant]` rules as HTTP.

**The business sentence:** pick the controller tier that matches the routes you want, mark domain verbs and AI work with `[Mcp]`, and enforce one access and tenant boundary across HTTP and MCP.

```csharp
[Mcp]
[Access(Read = "member", Write = "gardener")]
public class Plant : Entity
{
    public DateTimeOffset? LastWateredAt { get; set; }

    [Mcp("Record that this plant was watered.")]
    public Task MarkWatered(CancellationToken ct = default)
    {
        LastWateredAt = DateTimeOffset.UtcNow;
        return this.Save(ct);
    }
}

[Route("api/plants")]
public class PlantsController : EntityWriteController<Plant>;
```

## Decision

1. **Retire two-parameter `EntityReadController<TEntity, TKey>` in favor of four single-generic controller tiers.** `Koan.Web.Controllers` exposes a linear inheritance ladder parameterized solely by `TEntity where TEntity : class, IEntity`:
   - `EntityReadController<TEntity>` — Tier 1: read-only surface (`GET ""`, `POST "query"`, `GET "new"`, `GET "{id}"`).
   - `EntityWriteController<TEntity> : EntityReadController<TEntity>` — Tier 2: adds single-entity writes (`POST ""`, `PUT "{id}"`, `PATCH "{id}"`, `DELETE "{id}"`).
   - `EntityBulkController<TEntity> : EntityWriteController<TEntity>` — Tier 3: adds bulk upsert, bulk delete, and batch operations.
   - `EntityController<TEntity> : EntityBulkController<TEntity>` — Tier 4: full entity REST surface.
   Every tier resolves key parsing and identity operations through `EntityShape<TEntity>.Current.TryParseKey` and `IEntityOperations<TEntity>`.
2. **Unify `[StreamChanges]` SSE route discovery across all four tiers.** `StreamChangesEndpointContributor` (`Koan.Web.Sse`) discovers `[StreamChanges]` entities across `EntityReadController<T>`, `EntityWriteController<T>`, `EntityBulkController<T>`, and `EntityController<T>` alike and derives the SSE endpoint route from the controller's route prefix (or the attribute's explicit `Route`).
3. **Replace `[McpEntity]` with unified `[Mcp]` across entities, domain verbs, `AiPlaybook`, and `AiAgent`.** `McpAttribute` (`Koan.Mcp`, inheriting `McpEntityAttribute` during transition and defaulting to `McpExposureMode.Tools`) is the canonical marker for:
   - `Entity` classes (exposing governed entity tools);
   - domain-verb `Entity` instance methods (e.g., `[Mcp] MarkWatered`), discovered on `[Mcp]` entities and dispatched via `EntityShape<TEntity>`;
   - `AiPlaybook<TIn, TOut>` and `AiAgent` work classes (`McpAiWorkRegistry`, `McpAiToolProvider`, `McpAiWorkExecutor`).
4. **Enforce identical `[Access]` and `[CurrentTenant]` governance across HTTP and MCP.** Both REST controller endpoints and `[Mcp]`-projected tools (including domain-verb methods, playbooks, and agents) evaluate the same `[Access]` / `IAuthorize` gate and execute under the caller's `[CurrentTenant]` scope before binding or mutating state.

## What this amends

- **ARCH-0092:** replaces `[McpEntity]` as the primary entity MCP marker with unified `[Mcp]` spanning entities, entity instance domain verbs, `AiPlaybook`, and `AiAgent`.
- **WEB-0087:** applies declared/route governance and `KeyOf` / `EntityShape<TEntity>` key resolution across all four single-generic controller tiers and `[StreamChanges]` endpoints.

## Consequences

- **Positive:** Controllers no longer thread `TKey`; read-only or write-without-bulk entities declare their exact posture in the base class name (`EntityReadController<T>`, `EntityWriteController<T>`, `EntityBulkController<T>`).
- **Positive:** Domain behaviors like `[Mcp] MarkWatered` live once on the entity and project as governed MCP tools without duplicate controller plumbing.
- **Negative / Migration:** Applications deriving from `EntityReadController<TEntity, TKey>` drop the second type argument and rely on `EntityShape<TEntity>` for key parsing.

## Coalescence

- **Owner:** `Koan.Web` (`EntityReadController<TEntity>`, `EntityWriteController<TEntity>`, `EntityBulkController<TEntity>`, `EntityController<TEntity>`), `Koan.Web.Sse` (`StreamChangesEndpointContributor`), and `Koan.Mcp` (`McpAttribute`, `McpAiWorkRegistry`, `McpAiToolProvider`, `McpAiWorkExecutor`).
