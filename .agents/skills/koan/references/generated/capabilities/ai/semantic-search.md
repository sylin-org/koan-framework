---
type: REFERENCE
domain: ai
title: "Semantic search"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/capabilities/ai/semantic-search.md - [Embed], provider-derived vector dimensions, Entity.Ai, pre-Top-K EntityAccess<T> pushdown, [Searchable], and [AllowClassifiedAi]
---

# Semantic search

Index entities by what they *mean* and query them by intent - "something quick before the game"
finds the right chores without a keyword in common. (For progressive keyword and hybrid search without requiring an external vector store, use `[Searchable]` and `Entity.Search(...)` / `Entity.Where(...).Search(...)` from
`Sylin.Koan.Data.Core`.)

## You need

| Piece | Package | Note |
|---|---|---|
| `[Embed]` (or `[Embedding]`) and save-time indexing | `Sylin.Koan.Data.AI` (**not assessed**) | nothing else brings it in; also activates Tier 1 `hybrid` for `Entity.Search` |
| One embedding AI connector | `Sylin.Koan.AI.Connector.Onnx` (portable in-process), `Sylin.Koan.AI.Connector.Ollama` (local model server), `Sylin.Koan.AI.Connector.OpenAI`, or `Sylin.Koan.AI.Connector.Gemini` | produces embeddings; without it, first save throws "No source found with capability 'Embedding'" |
| One vector store connector | `Sylin.Koan.Data.Vector.Connector.SqliteVec` (durable local), `Sylin.Koan.Data.Vector.Connector.InMemory` (ephemeral), or an external vector connector | stores vectors; without it, first save throws "No vector adapter is available" |

Verified against: `Sylin.Koan.Data.AI`, `Sylin.Koan.Data.Vector.Connector.SqliteVec`,
`Sylin.Koan.AI.Connector.Onnx`, and `Sylin.Koan.AI.Connector.Ollama` on the Koan 2.0 release line.

> **Discovery fails soft at boot, hard at first save.** If the model runtime is unreachable during
> startup, composition logs a warning and continues; the wall appears at your first Entity save as
> "No AI sources available". When in doubt — slow host, IPv6-only resolution, container networking —
> set `Koan:Ai:Ollama:Endpoints` explicitly and keep serving the same embedding model.

## The constraint box

> **One model, everywhere.** The same embedding model and its dimensions must serve both the
> stored vectors and every query. When `[Embed]` omits `Dimensions`, Koan derives the vector width
> automatically from `Koan:Ai:Embed:Dimensions`, the elected embedding adapter (such as `onnx` at
> 384), or a single startup width probe. Mixing models between indexing and search invalidates
> results silently. Pick from the table, then stay with it until you are ready to re-index.
>
> A *dimension* mismatch on a durable store is caught loudly at first write — SqliteVec validates
> the space shape and refuses with the expected dimensions and metric. The silent case is the
> nastier one: a different model with the **same width**. Switching models means re-indexing, always.

## Choose by scale

| Scale | Variant | What it means |
|---|---|---|
| Portable offline bundle | [embedding/portable](embedding/portable.md) | in-process ONNX; model and vocabulary sidecars ride with the app; air-gap friendly |
| Local with a model server | Ollama connector | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/Ollama/README.md) - Koan discovers a local Ollama automatically, but discovery has a short readiness timeout: if the service answers slowly, configure the endpoint explicitly (`Koan:Ai:Ollama:Endpoints`, per the README) and keep the served embedding model consistent |
| Hosted / remote | OpenAI or Gemini connector | [OpenAI](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/OpenAI/README.md) · [Gemini](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/Gemini/README.md) — activates when `OPENAI_API_KEY` or `GEMINI_API_KEY` (or `Koan:Ai:{Provider}:ApiKey`) is configured; keep the embedding model consistent across indexing and queries |

## Do not, at this level

- Do not mix embedding models or dimensions between the indexing path and the query path - the
  index invalidates silently.
- Do not add vector-space wiring lambdas "to be safe" - `[Embed]` attribute composition with
  provider-derived dimensions is the supported path; use explicit `Dimensions` only when an offline
  probe cannot run.
- Do not hand-write embedding pipelines beside `Ai.Embed`.

## The type-scoped shortcut: `Entity.Ai`

For applications that just want semantic search over one Entity kind, the four-step dance —
embed the query, `Vector<T>.Search`, fan out `Get`, map results — collapses into the type
gateway. `Sylin.Koan.Data.AI` delivers `YourEntity.Ai.*` to every Entity kind:

```csharp
using Koan.Core;                       // AddKoan()
using Koan.Data.Core;                  // Save/Query extensions
using Koan.Data.Core.Model;            // Entity
using Koan.Data.AI;                    // the gateway lives here
using Koan.Data.AI.Attributes;         // [Embed] / [Embedding]

[Embed("{Name}: {Description}")]
public class Produce : Entity
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
}

// Save as usual - [Embed] indexes it automatically.
await new Produce { Name = "Cherry tomatoes", Description = "sweet, quick" }.Save(ct);

// Search by meaning - embeds the query, finds nearest vectors, loads the entities.
var produce = await Produce.Ai.Search("something quick before the game", s => s.Top(10));

// With similarity scores attached:
var scored = await Produce.Ai.SearchScored("something quick", s => s.Top(10).Threshold(0.7));
// scored[i].Entity / scored[i].Similarity

// Embed one instance through the kind's declared model + source:
var vector = await Produce.Ai.Embed(produce);

// Entities similar to one instance (excludes itself by default) - the instance verb:
var similar = await produce.Similar(limit: 10);
```

The declaration lambda carries `Top`, `Threshold`, and `Partition`; omit it for the defaults
(top 10, no threshold).

The gateway is bound to the same `[Embed]` declaration as indexing — model, source, and
provider-derived dimensions route automatically, so the one-model constraint above is enforced by
construction. `Search` is convention-first (works without the attribute); `[Embed]` remains the
authority for save-time indexing.

When `Sylin.Koan.Web` is present, `EntityController<T>` also automatically exposes `GET /api/.../search?q=...&topK=10`
(pushing `[Access]` and `EntityAccess<T>` row constraints into vector search prior to Top-K so
authorized matches are never starved by other owners' results), and when `Sylin.Koan.Mcp` is present,
`[Mcp]` Entities automatically project `{entity}_semantic_search` and `{entity}_search` for agents.
`[Privileged]` / `[Classified]` members are excluded from embeddings and vector metadata by default
(`KOAN012`; opt in with `[AllowClassifiedAi]`, except `[Secret]` which is forbidden unconditionally).

## Leaves

- **Progressive search:** [progressive Entity search](../data/search.md) — `[Searchable]` and `Where(...).Search(...)` across hybrid, FTS, and portable filter tiers

- **Pasteable build:** [search-by-meaning](../../recipes/search-by-meaning.md) - install, attribute,
  query endpoint, provider limits
- **Runnable exemplar:** GardenCoop chapter 2 - entity with
  [Embed/Embedding](https://github.com/sylin-org/koan-framework/blob/main/samples/journeys/GardenCoop/02-LocalDiscovery/Models/Produce.cs),
  [search controller](https://github.com/sylin-org/koan-framework/blob/main/samples/journeys/GardenCoop/02-LocalDiscovery/Controllers/GardenControllers.cs),
  [search page](https://github.com/sylin-org/koan-framework/blob/main/samples/journeys/GardenCoop/02-LocalDiscovery/wwwroot/index.html)
- **Deep contract:** [AI and vector search how-to](../../guides/ai-vector-howto.md)
