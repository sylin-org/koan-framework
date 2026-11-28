---
type: RECIPE
recipe: search-by-meaning
title: "Search by meaning"
domain: ai
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-08-24
  status: passed
  scope: docs/recipes/search-by-meaning.md - cold-executed on the Ollama path against published
    packages: attribute-only save→embed→SqliteVec index, ranked search over HTTP both directions,
    composition via facts, corrective failure on unknown embedding model
gets_you: "Find Entities similar to a phrase, not a keyword."
works_if: "The application has Entity types carrying text worth matching on."
costs: "Local models run offline with no service to operate (ONNX) or a local model server (Ollama); hosted embeddings (OpenAI, Gemini) require an API key."
ingredients:
  - "one | AI runtime | Sylin.Koan.AI"
  - "one-or-more | model runtime, user's choice | Sylin.Koan.AI.Connector.Ollama, Sylin.Koan.AI.Connector.Onnx, Sylin.Koan.AI.Connector.LMStudio, Sylin.Koan.AI.Connector.LlamaCpp, Sylin.Koan.AI.Connector.OpenAI, Sylin.Koan.AI.Connector.Gemini"
  - "one | embedding ownership on the Entity | Sylin.Koan.Data.AI"
  - "one | vector runtime | Sylin.Koan.Data.Vector"
  - "one | vector index, user's choice | Sylin.Koan.Data.Vector.Connector.SqliteVec, Sylin.Koan.Data.Vector.Connector.InMemory, Sylin.Koan.Data.Vector.Connector.PgVector, Sylin.Koan.Data.Vector.Connector.RedisVector, Sylin.Koan.Data.Vector.Connector.MongoAtlasVector, Sylin.Koan.Data.Vector.Connector.Qdrant, Sylin.Koan.Data.Vector.Connector.Weaviate, Sylin.Koan.Data.Vector.Connector.Milvus, Sylin.Koan.Data.Vector.Connector.Chroma"
---

# Search by meaning

A save produces a vector; a query compares vectors. The developer keeps writing `Article`.

## Choosing the pieces

**Do you need semantic embeddings, or keyword search?** If the application only needs ranked
keyword, phrase, or BM25 full-text search without AI models or vector infrastructure, use
[search by keyword](search-by-keyword.md) instead. Pair `[Embed]` with `[Searchable]` here when you
want hybrid lexical + vector search.

**Where the model runs.** Ollama is the usual local answer — no key, nothing leaves the machine, costs RAM
and disk, and someone has to pull the model. ONNX runs in-process, which is the right answer when
"don't make me run another container" is the real constraint; it suits embeddings particularly well.
LM Studio fits a human who wants to swap models by hand. llama.cpp (`llama-server`) serves local
GGUF models over an OpenAI-compatible HTTP endpoint. For hosted frontier embeddings, OpenAI
(`Sylin.Koan.AI.Connector.OpenAI`) and Gemini (`Sylin.Koan.AI.Connector.Gemini`) activate with an API key.

**Where vectors live.** Weigh these against the deployment they described, not against a feature
matrix:

| | Adds a process to run | Survives restart | Fits when |
|---|---|---|---|
| InMemory | no | no | they are still exploring and will say so |
| SqliteVec | no | yes | a real single-node application — the usual answer |
| PgVector | no new process | yes | they already operate Postgres with the `vector` extension |
| RedisVector | no new process | yes | they already operate Redis with Search/vector support; plain Redis is insufficient |
| MongoAtlasVector | no new process | yes | they already operate Atlas with Vector Search; ordinary MongoDB is insufficient |
| Qdrant · Weaviate · Milvus · Chroma | yes | yes | they already operate one; do not introduce a second |
| Elasticsearch · OpenSearch | yes | yes | they already run it; search-engine-backed, so do not promise dedicated-vector behavior |

If they already run a vector service, use it. Adding a second store to an application that has one is
a cost with no matching benefit.

## Assembly

```powershell
dotnet add package Sylin.Koan.AI
dotnet add package Sylin.Koan.AI.Connector.Ollama
dotnet add package Sylin.Koan.Data.AI
dotnet add package Sylin.Koan.Data.Vector.Connector.SqliteVec
```

`Sylin.Koan.Data.AI` is what makes a save produce a vector — nothing else brings it in.

```csharp
using Koan.Data.Abstractions.Annotations; // [Searchable] lives here
using Koan.Data.AI.Attributes;            // [Embed] lives here
using Koan.Data.Core.Model;

[Embed("{Title}. {Body}")]
public class Article : Entity
{
    [Searchable]
    public string Title { get; set; } = "";
    [Searchable]
    public string Body { get; set; } = "";
}
```

To exercise the flow over HTTP, expose the Entity controller with one line — saves trigger
embedding automatically, and `EntityController<Article>` automatically exposes
`GET /api/articles/search?q=...&topK=10` (plus `article_semantic_search` / `article_search` in MCP when `Sylin.Koan.Mcp`
and `[Mcp]` are active). `[Access]` read rules and `EntityAccess<T>` row constraints are pushed
into `Vector<T>.Search` **prior to Top-K** (splitting pushable metadata predicates from residuals)
so authorized hits are never starved by another owner's matches, while `[Privileged]` and `[Secret]`
fields are stripped from Vector metadata and `[Embed]` payloads (`[AllowClassifiedAi]` opts in
non-`WriteOnly` fields at both compile time via `KOAN012` and runtime; `[Secret]` is never embedded).
```csharp
[Route("api/articles")]
public class ArticlesController : EntityController<Article>;
```

### Hybrid search (`[Embed]` + `[Searchable]`)

Adding `[Searchable]` on `Title` and `Body` alongside `[Embed]` activates progressive full-text and
hybrid ranking across `hybrid`, `native-fts` (SQLite `FTS5`, PostgreSQL `tsvector`, MySQL/MariaDB
`FULLTEXT`, MongoDB `` `$text` ``), and `portable-filter` (all 14 stores), recording the active tier in
`koan.data.search.mode`:

```csharp
var matches = await Article.Search("copper lantern", limit: 10, ct: ct);
var scored = await Article.SearchScored("\"copper lantern\" -brass", limit: 10, ct: ct);
var scoped = await Article.Where(a => a.Title != "").Search("lantern", limit: 10, ct: ct);

var status = await Article.SearchIndex.Status(ct);
if (!status.IsCurrent)
    await Article.SearchIndex.Rebuild(ct);
```

The template *is* the retrieval contract: it decides what "similar" means. Choose the fields a reader
would match on; leave out identifiers and boilerplate.

For a model with many fields, take everything and subtract instead — and move the work off the save:

```csharp
[Embed(
    Policy = EmbeddingPolicy.AllStrings,
    Async = true,
    Model = "nomic-embed-text",
    Version = 2,
    Exclude = ["EventId", "InferredStyleId"])]
public class PhotoAsset : MediaEntity
{
    public float[]? Embedding { get; set; }   // Koan recognizes float[] as the search vector
}
```

`Async = true` keeps embedding off the request. **`Version` is not decoration:** stored and query
embeddings must occupy the same vector space, so changing the model means bumping the version and
re-embedding. `Exclude` matters more than it looks — identifier fields swept in by `AllStrings` are
noise that quietly degrades every result.

**Set the embedding model explicitly.** Chat and Embed are separate categories, and a chat or vision
model asked to embed fails at the provider. This is the single most common way an otherwise-correct
addition breaks:

```json
{
  "Koan": {
    "Providers": {
      "Ai": "ollama",
      "Vector": "sqlitevec"
    },
    "Ai": {
      "Chat":  { "Model": "qwen2.5vl" },
      "Embed": { "Model": "nomic-embed-text" }
    }
  }
}
```

Each category takes `Source`, `Model`, `Via`, and `Fallback` independently.

If you need a custom response shape (such as a trimmed `Hit` projection) instead of the built-in
`GET /api/articles/search?q=...` endpoint on `ArticlesController`, expose a separate route using the
`Article.Ai` gateway:

```csharp
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/articles/custom-search")]
public class ArticleSearchController : ControllerBase
{
    public record Hit(string Id, string Title, double Score);

    [HttpGet]
    public async Task<ActionResult<IEnumerable<Hit>>> Search(
        [FromQuery] string q,
        [FromQuery] int k = 5,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q))
            return BadRequest("Query parameter 'q' is required.");

        var matches = await Article.Ai.SearchScored(q, s => s.Top(Math.Clamp(k, 1, 20)), ct);
        return Ok(matches.Select(m => new Hit(m.Entity.Id, m.Entity.Title, m.Similarity)));
    }
}
```

`s => s.Top(...)` is a `SemanticSearchQuery` declaration (`Top`, `Threshold`, `Partition`); omit the
lambda to take the defaults (top 10, no threshold). The `Entity.Ai` gateway is proven by
`EntityAiGatewaySpec` and is the concise path for semantic queries; the lower-level `Ai.Embed` +
`Vector<T>.Search` form below stays the right shape when you need the vector execution receipt or
the raw match list:

```csharp
using Koan.AI;           // Ai.Embed lives here
using Koan.Data.Vector;  // Vector<T>.Search lives here
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/articles/raw-search")]
public class ArticleRawSearchController : ControllerBase
{
    public record Hit(string Id, string Title, double Score);

    [HttpGet]
    public async Task<ActionResult<IEnumerable<Hit>>> Search(
        [FromQuery] string q,
        [FromQuery] int k = 5,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q))
            return BadRequest("Query parameter 'q' is required.");

        var queryVector = await Ai.Embed(q, ct);
        var matches = await Vector<Article>.Search(
            queryVector,
            search => search.Top(Math.Clamp(k, 1, 20)),
            ct);
        var articles = await Article.Get(matches.Items.Select(match => match.Id), ct);

        return Ok(matches.Items.Zip(articles)
            .Where(pair => pair.Second is not null)
            .Select(pair => new Hit(
                pair.First.Id,
                pair.Second!.Title,
                pair.First.Similarity)));
    }
}
```

This controller is the same `Ai.Embed` + `Vector<T>.Search` shape used by the compiled
[GardenCoop search controller](https://github.com/sylin-org/koan-framework/blob/main/samples/journeys/GardenCoop/02-LocalDiscovery/Controllers/GardenControllers.cs).

Depth: [AI and vector how-to](../guides/ai-vector-howto.md).

## Prove it

1. **Behavior** — save two Entities with clearly different subjects, search for one, assert it ranks
   first. A known-neighbour assertion survives model changes; a snapshot of generated text does not.
2. **Composition** — assert the intended vector provider actually won, via `/.well-known/Koan/facts`
   or `koan.lock.json`. A passing search proves something replied, not that your composition is the
   one you meant.
3. **Correction** — stop the model runtime, or pass a filter the store cannot lower, and assert the
   failure surfaces rather than returning a misleadingly empty result.

## Boundaries

- Referencing these packages does not acquire a model artifact or provision an index.
- `[Embed]` governs saves from that point on. **Rows already saved are not embedded** — re-embedding
  existing data is separate work.
- Dimensions belong to the model. Changing the embedding model invalidates the existing index.

## Interacts with

**Tenancy.** If this application is multi-tenant, embedding work that runs in the background crosses an
async boundary and must carry the ambient tenant, or it reads nothing and silently indexes nothing.
