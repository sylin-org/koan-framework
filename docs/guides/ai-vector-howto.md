---
type: GUIDE
domain: ai
title: "AI & Vector Search How-To"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  status: not-yet-tested
  scope: docs/guides/ai-vector-howto.md
related_guides:
  - entity-capabilities-howto.md
  - patch-capabilities-howto.md
  - canon-capabilities-howto.md
  - mcp-http-sse-howto.md
---

# Koan AI & Vector Search – End-to-End How-To

This guide walks through Koan's AI-powered semantic-search surfaces, from a first embedding to hybrid
and personalization patterns. [GardenCoop Chapter 2](../../samples/journeys/GardenCoop/02-LocalDiscovery/)
proves the smallest local embed-save-search path. Standalone
[Usagi Picks](https://github.com/lbotinelly/usagipicks) grows that path into a bounded, explainable personalization
workflow. Neither application claims production-scale recommendation quality; advanced hybrid and tuning recipes
remain compositional patterns.

**Related Guides:**
- [Entity Capabilities](entity-capabilities-howto.md) – Core entity patterns for data access
- [PATCH Operations](patch-capabilities-howto.md) – Partial update patterns for entities
- [Canon Entities](canon-capabilities-howto.md) – Multi-source aggregation and conflict resolution
- [MCP over HTTP+SSE](mcp-http-sse-howto.md) – Expose entities to AI agents

---

## 0. Prerequisites

Reference one embedding provider and one vector provider. Provider packages bring their functional runtimes; do not
manually assemble the abstraction packages.

`Sylin.Koan.Data.AI` owns `[Embed]` (and `[Embedding]`) and the `Entity.Ai` gateway this guide teaches, and nothing else brings it in
transitively — reference it explicitly whenever an Entity save should produce a vector.

```powershell
dotnet add package Sylin.Koan.AI.Connector.Ollama
dotnet add package Sylin.Koan.Data.Vector.Connector.Weaviate
dotnet add package Sylin.Koan.Data.AI
```

Then boot Koan once:

```csharp
builder.Services.AddKoan();
```

Reference is intent. With Ollama and Weaviate on their local default endpoints, no vector-specific startup code is
needed. Select providers via `Koan:Providers` (`Ai`, `Vector`, `Ai.Imagine`) and configure a non-default Weaviate deployment through the provider-owned section:

```json
{
  "Koan": {
    "Providers": {
      "Ai": "ollama",
      "Vector": "weaviate"
    },
    "Data": {
      "Weaviate": {
        "Endpoint": "https://weaviate.example.net",
        "ApiKey": "use-a-secret-provider"
      }
    }
  }
}
```

The adapter derives vector dimension from the first write. Configure the chosen embedding provider according to its
package README (or use a cloud provider like OpenAI/Gemini or a zero-key local subscription CLI `claude`, `codex`, `agy`/`gemini` for chat/understanding), and use the same model for indexing and queries.

---

## 1. Foundations – Generating Embeddings

**Concepts**

- `Ai.Embed(text)` generates vector embeddings from text using the configured AI provider
- `Ai.Understand<T>(...)`, `Verify(...)` (System-1/2 cascade), `AiImage`, `AiAgent` + `InSession`, and `AiPlaybook` provide typed extraction, groundedness checking, media generation, and multi-step tool execution on the same `Ai` facade
- Embeddings are `float[]` arrays representing semantic meaning in high-dimensional space
- Provider-agnostic API - swap models or providers by changing configuration
- Manual embeddings (`vectorizer: "none"`) give you full control

**Recipe**

- Packages listed in prerequisites
- AI provider configured under `Koan:Providers:Ai` and `Koan:Ai` (e.g. `Koan:Providers:Ai.Embed` for the source and `Koan:Ai:Embed:Model` for the model)
- No special entity setup required

**Sample**

```csharp
using Koan.AI;

// Generate embedding from text
var text = "A heartwarming story about friendship and courage";
var embedding = await Ai.Embed(text, ct);

Console.WriteLine($"Generated {embedding.Length}-dimensional vector");
// Output: Generated 384-dimensional vector
```

**Usage scenarios & benefits**

- *GardenCoop Chapter 2* generates embeddings from produce names and descriptions for local semantic search
- *Usagi Picks* embeds a present-tense mood plus a bounded set of strongly rated anime
- Developers can swap embedding models (all-minilm → nomic-embed → OpenAI) by changing config
- Same embedding can be used across multiple vector databases

**Going further – custom models**

```csharp
// Use specific model for domain-specific embeddings
var embedding = await Ai.Embed(
    text,
    new EmbedOptions { Model = "nomic-embed-text:latest" },
    ct
);
```

---

## 2. Vector Storage – Saving Embeddings

**Concepts**

- `Vector<T>.Save()` stores embeddings with entity IDs and optional metadata
- Metadata enables hybrid search and filtering (titles, tags, categories)
- Provider-transparent across the shipped SQLite-vec, PgVector, RedisVector, MongoAtlasVector,
  Weaviate, Qdrant, Milvus, Chroma, Elasticsearch, OpenSearch, and InMemory connectors, subject to
  each connector's advertised capabilities
- Supports bulk operations for efficient batch indexing

**Recipe**

- A vector provider package referenced; configure only when its local/discovered default is not the intended route
- Entity must have string-based ID (GUID v7 recommended)
- Optional metadata dictionary for hybrid search

**Sample**

```csharp
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Data.Vector;

public class Media : Entity
{
    [Searchable]
    public string Title { get; set; } = "";
    [Searchable]
    public string Synopsis { get; set; } = "";
    public string[] Genres { get; set; } = Array.Empty<string>();
}

// Generate embedding
var media = await Media.Get(mediaId);
var embeddingText = $"{media.Title}\n\n{media.Synopsis}\n\nGenres: {string.Join(", ", media.Genres)}";
var embedding = await Ai.Embed(embeddingText, ct);

// Store with metadata
await Vector<Media>.Save(
    id: media.Id,
    embedding: embedding,
    metadata: new Dictionary<string, object>
    {
        ["title"] = media.Title,
        ["searchText"] = media.Title,  // For hybrid search
        ["genres"] = media.Genres
    }
);
```

**Usage scenarios & benefits**

- *GardenCoop Chapter 2* demonstrates Entity indexing for semantic search
- Metadata enables hybrid keyword+semantic search (see section 4)
- The same Vector API can target another shipped connector; verify capability and migration support
  before changing providers

**Batch indexing**

```csharp
var batch = mediaItems.Select(m => (
    Id: m.Id,
    Embedding: GenerateEmbedding(m),
    Metadata: BuildMetadata(m)
));

var count = await Vector<Media>.Save(batch);
Console.WriteLine($"Indexed {count} items");
```

---

## 3. Vector Search – Semantic Similarity

**Concepts**

- `Vector<T>.Search()` finds semantically similar items using the selected provider's configured metric
- Pure vector search excels at conceptual queries ("cute but powerful characters")
- Query embedding compared against all stored embeddings
- Results are ranked by score; interpretation and normalization are provider/metric capabilities

**Recipe**

- Entities indexed with `Vector<T>.Save()` (section 2)
- A configured vector provider (`Vector<T>.IsAvailable`); every vector store serves nearest-neighbour search
- Query text embedded using same model as indexed data

**Sample**

```csharp
// User searches for conceptual match
var query = "heartwarming slice of life anime";
var queryEmbedding = await Ai.Embed(query, ct);

// Semantic search
var results = await Vector<Media>.Search(queryEmbedding, search => search.Top(20));

foreach (var match in results.Items)
{
    var media = await Media.Get(match.Id);
    Console.WriteLine($"{media.Title} - Similarity: {match.Similarity:F2}");
}
```

**Usage scenarios & benefits**

- Users find content based on vague descriptions or moods
- Works across languages - "kawaii" matches "cute" semantically
- No exact keyword matching required - understands synonyms and concepts

**Advanced - capability detection**

```csharp
if (!Vector<Media>.IsAvailable)
{
    throw new InvalidOperationException("Vector search not configured");
}

// FilterSupport states which metadata filter clauses the store pushes down;
// the framework evaluates the rest over widened candidates.
var filterSupport = Vector<Media>.FilterSupport;
```

---

## 3.5 The Type-Scoped Gateway - Entity.Ai

Sections 1-3 are the primitives. When you want the shortcut - search and embed scoped to one
Entity kind, bound to its declared embedding configuration - the gateway collapses the dance:

```csharp
using Koan.Data.AI;

// embed the query, search, load entities - one call:
var media = await Media.Ai.Search("sunset beach", s => s.Top(20));

// with similarity scores:
var scored = await Media.Ai.SearchScored("sunset beach", s => s.Top(20));

// embed one instance through its declared model/source:
var vector = await Media.Ai.Embed(media);

// entities similar to one instance, excluding the source itself - the instance verb:
var similar = await media.Similar(limit: 10);
```

The declaration lambda carries `Top`, `Threshold`, and `Partition`; omit it for the defaults
(top 10, no threshold). Routing honors the kind's `[Embed]` declaration (model + source)
automatically, so queries and indexing stay on the same model by construction. Convention-first:
`Search` works even without the attribute.

For progressive keyword and hybrid search alongside semantic vectors, add `[Searchable]` on string
properties and query `Media.Search("\"slice of life\" anime* -filler", limit: 20, ct: ct)`, `Media.SearchScored("...", limit: 20, ct: ct)`, or `Media.Where(m => m.Published).Search("...", limit: 20, ct: ct)` (`DATA-0175`), with `Media.SearchIndex.Status(ct)` / `Rebuild(ct)` for index lifecycle, `SearchQueryParser` + weighted BM25 + 12-word `<mark>` snippets across all 14 adapters, and native FTS across SQLite `FTS5`, PostgreSQL `tsvector`, MySQL/MariaDB `FULLTEXT`, and MongoDB `` `$text` ``. For crash-resumable multi-step workflows, wrap `AiPlaybook.Step(...)` calls inside `AiPlaybook.RunDurable(runId, ...)` (`PlaybookRunRecord`).

Two security rules govern vector and AI search automatically:
- **Pre-TopK `EntityAccess<T>` filtering ([SEC-0042](../decisions/SEC-0042-cross-surface-entity-access-parity-across-mcp-analytics-vector-and-sse.md)):** pushable `EntityAccess<T>` row filters are pushed into `VectorSearchRequest.Filter` *before* Top-K ranking (with safe over-fetching for residual predicates), so another owner's top vector hits never starve your caller's matches.
- **Field sensitivity ([SEC-0041](../decisions/SEC-0041-privileged-field-policy-hierarchy-and-wire-redaction.md)):** `[Privileged]` and `[Classified]` (`[Pii]`, `[Phi]`, `[Pci]`) properties are excluded from embeddings, vector metadata, and AI prompts by default (`KOAN012`); opt in explicitly with `[AllowClassifiedAi]` where permitted. `[Secret]` fields are unconditionally excluded everywhere.

> Published packages 1.0.13–1.0.23 spell this `Media.AI.Search("sunset beach", limit: 20)` with
> a static `Media.AI.Similar(media)`; from **1.0.24** the `.Ai` spelling and the instance
> `Similar` verb are the delivered surface.

## 4. Hybrid Search – Semantic + Keyword

**Concepts**

- Combines vector similarity (semantic) with BM25 keyword matching (lexical)
- Solves exact title matching for non-English content
- `alpha` parameter controls semantic vs keyword balance (0.0=keyword, 1.0=semantic)
- Provider-native fusion (currently Weaviate and ElasticSearch) for optimal performance
- Needs a store with lexical search; on a store without it the query throws `NotSupportedException` ("does not support lexical or hybrid search") instead of degrading silently

**Recipe**

- A vector provider that serves lexical search (for example Weaviate or ElasticSearch); check the connector's README
- Metadata with `searchText` field indexed during save
- Same embedding as pure vector search

**Sample**

```csharp
// User searches for exact title
var query = "Watashi no Kokoro wa Oji-san de Aru";
var queryEmbedding = await Ai.Embed(query, ct);

// Hybrid search: semantic + keyword
var results = await Vector<Media>.Search(queryEmbedding, search => search
    .Top(10)
    .Text(query)              // enables BM25 keyword matching
    .SemanticWeight(0.5));    // 0.5 = even blend of semantic and keyword
```

**Alpha tuning guide**

```csharp
// Exact title searches - favor keywords
var exactResults = await Vector<Media>.Search(embedding, search => search
    .Top(10)
    .Text("Attack on Titan")
    .SemanticWeight(0.3));    // 70% keyword, 30% semantic

// Conceptual searches - favor semantics
var conceptResults = await Vector<Media>.Search(embedding, search => search
    .Top(10)
    .Text("dark fantasy with magic")
    .SemanticWeight(0.8));    // 80% semantic, 20% keyword

// Balanced - default
var balancedResults = await Vector<Media>.Search(embedding, search => search
    .Top(10)
    .Text(searchQuery)
    .SemanticWeight(0.5));    // 50/50 blend
```

**Usage scenarios & benefits**

- One API can combine exact terms with semantic intent when the selected connector advertises both capabilities
- Single API handles all search types - no separate keyword/semantic endpoints
- Users control balance with UI slider (see section 8)

**Indexing for hybrid search**

```csharp
// Separate embedding text (rich context) from search text (exact matching)
var embeddingText = BuildEmbeddingText(media);  // Title + synopsis + genres
var searchText = BuildSearchText(media);        // Just titles and synonyms

var embedding = await Ai.Embed(embeddingText, ct);

await Vector<Media>.Save(
    id: media.Id,
    embedding: embedding,
    metadata: new Dictionary<string, object>
    {
        ["title"] = media.Title,
        ["searchText"] = searchText,  // Required for hybrid search
        ["genres"] = media.Genres
    }
);

// Helper methods
string BuildEmbeddingText(Media m) =>
    $"{m.Title}\n\n{m.Synopsis}\n\nGenres: {string.Join(", ", m.Genres)}";

string BuildSearchText(Media m)
{
    var titles = new[] { m.Title, m.TitleEnglish, m.TitleRomaji, m.TitleNative }
        .Concat(m.Synonyms ?? [])
        .Where(t => !string.IsNullOrWhiteSpace(t))
        .Distinct();
    return string.Join(" ", titles);
}
```

---

## 5. Personalization – Vector Blending

**Concepts**

- Combine user preference vectors with search intent vectors
- User preference vector learned from historical interactions (ratings, views)
- Blended vector provides personalized semantic search
- Blend weight controls search intent vs user preferences (typically 66/34)

**Recipe**

- User profile entity storing learned preference vector
- Vector blending helper function
- Same hybrid search API as section 4

**Sample**

```csharp
public class UserProfile : Entity
{
    public string UserId { get; set; } = "";
    public float[]? PrefVector { get; set; }  // Learned from interactions
    public Dictionary<string, double> GenreWeights { get; set; } = new();
}

// Get user's learned preferences
var profile = await UserProfile.Get(userId);
var userPrefVector = profile?.PrefVector;

// Generate search intent vector
var searchVector = await Ai.Embed("magic school anime", ct);

// Blend: 66% search intent, 34% user preferences
var blended = BlendVectors(searchVector, userPrefVector, weight: 0.66);

// Personalized hybrid search
var results = await Vector<Media>.Search(blended, search => search
    .Top(50)
    .Text("magic school anime")
    .SemanticWeight(0.5));

// Helper: Blend two vectors with normalization
float[] BlendVectors(float[] vec1, float[] vec2, double weight1)
{
    if (vec1.Length != vec2.Length)
        throw new ArgumentException("Vector dimension mismatch");

    var result = new float[vec1.Length];
    var weight2 = 1.0 - weight1;

    for (int i = 0; i < result.Length; i++)
    {
        result[i] = (float)((weight1 * vec1[i]) + (weight2 * vec2[i]));
    }

    // Normalize to unit length (preserves cosine similarity)
    var magnitude = Math.Sqrt(result.Sum(x => (double)x * x));
    if (magnitude > 1e-8)
    {
        for (int i = 0; i < result.Length; i++)
            result[i] /= (float)magnitude;
    }

    return result;
}
```

**Usage scenarios & benefits**

- Applications can blend explicit search with an application-owned preference vector
- New users get pure search results; returning users get personalized blends
- 66/34 split prioritizes explicit search intent over learned preferences

**Learning user preferences**

```csharp
// Update user preference vector from rating
public async Task UpdateUserPreferences(string userId, string mediaId, int rating)
{
    var media = await Media.Get(mediaId);
    var profile = await UserProfile.Get(userId) ?? new UserProfile { Id = userId };

    // Generate embedding for rated media
    var mediaText = $"{media.Title}\n\n{media.Synopsis}";
    var mediaVector = await Ai.Embed(mediaText);

    const double LEARNING_RATE = 0.3;
    var target = (rating - 1) / 4.0;  // Normalize 1-5 rating to 0-1

    if (profile.PrefVector == null)
    {
        profile.PrefVector = mediaVector;
    }
    else
    {
        // Exponential moving average
        for (int i = 0; i < profile.PrefVector.Length; i++)
        {
            profile.PrefVector[i] = (float)(
                (1 - LEARNING_RATE) * profile.PrefVector[i] +
                LEARNING_RATE * target * mediaVector[i]
            );
        }
    }

    await profile.Save();
}
```

---

## 6. Embedding Caching – Performance Optimization

**Concepts**

- An application-owned cache can avoid repeated AI calls when the normalized content and model match
- Its latency and cost benefit depends on how often the workload repeats identical inputs
- Content-addressable storage - same text always produces same hash
- Model-aware caching - different models have separate cache spaces

**Recipe**

- `EmbeddingCache` below is an **application pattern**, not a framework type; own its policy when measured repetition justifies it
- Storage backend (file system, Redis, database)
- SHA512 content hashing for deterministic keys

**Sample**

```csharp
// Application-owned example: Koan.AI does not ship this cache abstraction.

public class EmbeddingService
{
    private readonly IEmbeddingCache _cache;
    private const string MODEL_ID = "all-minilm:latest";

    // Generate or retrieve cached embedding
    public async Task<float[]> GetEmbedding(string text, CancellationToken ct)
    {
        var contentHash = EmbeddingCache.ComputeContentHash(text);

        // Check cache first
        var cached = await _cache.GetAsync(contentHash, MODEL_ID, "Media", ct);
        if (cached != null)
        {
            return cached.Embedding;
        }

        // Cache miss - generate new embedding
        var embedding = await Ai.Embed(text, ct);

        // Store in cache
        await _cache.SetAsync(contentHash, MODEL_ID, embedding, "Media", ct);

        return embedding;
    }
}
```

**Usage scenarios & benefits**

- Swapping embedding models invalidates only that model's cache (model-aware keys)
- Measure hit rate, latency, storage, and provider cost before deciding whether this app-owned pattern
  is worth operating

**Batch caching pattern**

```csharp
// Process items with cache-aware pipeline
foreach (var media in mediaItems)
{
    var embeddingText = BuildEmbeddingText(media);
    var contentHash = EmbeddingCache.ComputeContentHash(embeddingText);

    var cached = await _cache.GetAsync(contentHash, modelId, typeof(Media).Name, ct);

    if (cached != null)
    {
        // Cache hit - fast path
        await Vector<Media>.Save(media.Id, cached.Embedding, BuildMetadata(media));
        cacheHits++;
    }
    else
    {
        // Cache miss - generate and store
        var embedding = await Ai.Embed(embeddingText, ct);
        await _cache.SetAsync(contentHash, modelId, embedding, typeof(Media).Name, ct);
        await Vector<Media>.Save(media.Id, embedding, BuildMetadata(media));
        cacheMisses++;
    }
}

_logger.LogInformation(
    "Embedding cache: {Hits} hits, {Misses} misses ({HitRate:P1})",
    cacheHits, cacheMisses, (double)cacheHits / (cacheHits + cacheMisses)
);
```

---

## 7. Embedding Lifecycle and Explicit Backfills

**Concepts**

- `[Embed]` makes ordinary Entity saves the shortest path to vector indexing
- `Async = true` defers embedding work without changing the application save operation
- `EmbeddingMigrator.ReEmbed(...)` owns an explicit finite-set rebuild
- `EmbeddingMigrator.ReEmbedAll<T>(...)` owns an intentional whole-collection model transition
- Lifecycle, deferred work, and migration share one vector-only writer; none re-save the domain Entity

**Recipe**

- Add `[Embed]` to the Entity and keep ordinary application code business-focused
- Use the migrator only for operator-initiated backfills or model transitions
- Inspect `MigrationResult`; migration is observable but not atomic and does not retry failures
- Configure deferred throughput and retry once at the host through `EmbeddingWorkerOptions`

There is intentionally no `.Index()` alias or collection `.Embed()` terminal. Ordinary indexing is
already the Entity lifecycle meaning, while explicit rebuilds have different outcomes and belong to
the migration control plane.

**Sample – ordinary writes**

```csharp
using Koan.Core;                       // AddKoan()
using Koan.Data.Core;                  // Save/Query extensions
using Koan.Data.Core.Model;            // Entity
using Koan.Data.AI;                    // the Entity.Ai gateway, lifecycle indexing
using Koan.Data.AI.Attributes;         // [Embed]
[Embed(Async = true, Template = "{Title}\n\n{Description}")]
public class Media : Entity
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
}

await media.Save(ct); // persistence succeeds; embedding is lifecycle-owned and deferred
```

Use synchronous `[Embed]` when the save must wait for indexing. With `Async = true`, inspect the
framework embedding ledger and logs for completion; the initial save is not a claim that the vector
write has completed.

**Sample – explicit subset backfill**

```csharp
var stale = await Media.Query(media => media.NeedsReindex, ct);
var result = await EmbeddingMigrator.ReEmbed(
    stale,
    targetModel: "all-minilm",
    batchSize: 100,
    logger: logger,
    ct: ct);

logger.LogInformation(
    "Indexed {Succeeded}/{Total}; failed={Failed}",
    result.SuccessfulEntities,
    result.TotalEntities,
    result.FailedEntities);
```

`ReEmbed` materializes only the supplied finite set, processes it in batches, and performs vector-only
writes so it does not recursively trigger persistence lifecycle. It reports partial success; it does
not promise collection atomicity, retry, or rollback.

**Usage scenarios & benefits**

- Ordinary imports need only `Save`; the Entity declaration owns embedding intent
- A selected subset can be re-indexed without touching unrelated entities
- A whole-collection model change has a dedicated API that resets mixed-model protection deliberately

**Whole-collection model transition**

```csharp
var result = await EmbeddingMigrator.ReEmbedAll<Media>(
    targetModel: "text-embedding-3-large",
    batchSize: 100,
    logger: logger,
    ct: ct);
```

---

## 8. Production Patterns

**Concepts**

- Re-indexing strategies for model upgrades
- Monitoring and health checks
- User-facing controls (alpha slider)
- Graceful degradation when vector search unavailable

**Recipe**

- All previous sections
- Health check package for monitoring
- Frontend UI for user control

**Sample – Re-indexing with new model**

> **Mixed-space guard.** Vectors from different models aren't comparable, so the framework throws
> `VectorModelMismatchException` if you write a new-model vector into an index still built from the old
> model. Re-index the whole collection through `EmbeddingMigrator.ReEmbedAll<T>(targetModel: …)` — it
> resets the model registry for the by-design transition. A manual loop like the one below must reset
> the registry first (or it trips the guard on the first save).

```csharp
public async Task ReindexWithNewModel(string newModelId, CancellationToken ct)
{
    _logger.LogInformation("Starting re-index with model {Model}", newModelId);

    var total = await Media.Count();
    var processed = 0;
    var errors = 0;

    await foreach (var media in Media.AllStream(batchSize: 100, ct))
    {
        try
        {
            var embeddingText = BuildEmbeddingText(media);
            var contentHash = EmbeddingCache.ComputeContentHash(embeddingText);

            // Check cache for new model
            var cached = await _cache.GetAsync(contentHash, newModelId, "Media", ct);

            float[] embedding;
            if (cached != null)
            {
                embedding = cached.Embedding;
            }
            else
            {
                // Generate with new model
                embedding = await Ai.Embed(
                    embeddingText,
                    new EmbedOptions { Model = newModelId },
                    ct
                );
                await _cache.SetAsync(contentHash, newModelId, embedding, "Media", ct);
            }

            await Vector<Media>.Save(
                id: media.Id,
                embedding: embedding,
                metadata: new { searchText = BuildSearchText(media) }
            );

            processed++;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to re-index {MediaId}", media.Id);
            errors++;
        }

        if (processed % 1000 == 0)
        {
            _logger.LogInformation(
                "Re-index progress: {Processed}/{Total} ({Errors} errors)",
                processed, total, errors
            );
        }
    }

    _logger.LogInformation(
        "Re-index complete: {Processed} processed, {Errors} errors",
        processed, errors
    );
}
```

**Health checks**

```csharp
// Verify vector search availability
services.AddHealthChecks()
    .AddCheck("vector-search", () =>
    {
        if (!Vector<Media>.IsAvailable)
            return HealthCheckResult.Unhealthy("Vector search not configured");

        return HealthCheckResult.Healthy("Vector search operational");
    });
```

**User-facing alpha control**

```html
<!-- Frontend UI for alpha slider -->
<div class="search-controls">
  <input type="text" v-model="query.text" placeholder="Search...">

  <div class="alpha-slider">
    <label>Search Balance:</label>
    <input
      type="range"
      v-model.number="query.alpha"
      min="0"
      max="1"
      step="0.1">

    <div class="alpha-labels">
      <span :class="{ active: query.alpha < 0.35 }">📝 Exact Match</span>
      <span :class="{ active: query.alpha >= 0.35 && query.alpha <= 0.65 }">🔀 Balanced</span>
      <span :class="{ active: query.alpha > 0.65 }">🧠 Semantic</span>
    </div>

    <small>{{ alphaHint }}</small>
  </div>
</div>

<script>
computed: {
  alphaHint() {
    const a = this.query.alpha;
    if (a < 0.3) return "Best for exact titles like 'Attack on Titan'";
    if (a > 0.7) return "Best for concepts like 'heartwarming slice of life'";
    return "Balanced exact + semantic matching";
  }
}
</script>
```

**Graceful degradation**

```csharp
public async Task<List<Media>> Search(string query, double alpha, int topK)
{
    if (Vector<Media>.IsAvailable)
    {
        try
        {
            var embedding = await Ai.Embed(query);
            var results = await Vector<Media>.Search(embedding, search => search
                .Top(topK)
                .Text(query)
                .SemanticWeight(alpha));

            return await LoadEntities(results.Items);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Vector search failed, falling back to database");
        }
    }

    // Fallback: database query with simple text matching
    return await Media.Query(m =>
        m.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (m.Synopsis != null && m.Synopsis.Contains(query, StringComparison.OrdinalIgnoreCase))
    );
}
```

---

## 9. Advanced Scenarios

### Multi-Vector Search

```csharp
// Search with multiple semantic dimensions
var titleEmbedding = await Ai.Embed(media.Title);
var synopsisEmbedding = await Ai.Embed(media.Synopsis);

// One entity owns one embedding per vector space. For a second dimension, give it its own
// entity kind (for example MediaSynopsis) so each kind has its own space and embedding model.
await Vector<Media>.Save(
    id: media.Id,
    embedding: titleEmbedding,
    metadata: new { vectorName = "title" }
);

await Vector<MediaSynopsis>.Save(
    id: media.Id,
    embedding: synopsisEmbedding,
    metadata: new { vectorName = "synopsis" }
);
```

### Cross-Lingual Search

```csharp
// Multilingual embeddings work across languages
var englishQuery = await Ai.Embed("cute magical girls");
var japaneseQuery = await Ai.Embed("かわいい魔法少女");

// Both queries find similar results semantically
var englishResults = await Vector<Media>.Search(englishQuery, search => search.Top(10));
var japaneseResults = await Vector<Media>.Search(japaneseQuery, search => search.Top(10));

// Results overlap significantly due to semantic similarity
```

### Vector Export for Migration

```csharp
// Export vectors from Weaviate to migrate to different provider
var vectorRepo = serviceProvider.GetRequiredService<IVectorSearchRepository<Media, string>>();

await foreach (var batch in vectorRepo.ExportAll(batchSize: 100, ct))
{
    // batch.Id - Entity identifier
    // batch.Embedding - float[] vector
    // batch.Metadata - Optional metadata

    // Import to new provider
    await newProviderRepo.Upsert(batch.Id, batch.Embedding, batch.Metadata, ct);
}
```

---

## Next Steps

1. Start simple - embed a few entities and try semantic search (sections 1-3)
2. Add hybrid search for exact matching (section 4)
3. Add an app-owned embedding cache when measured input repetition justifies it (section 6)
4. Use Entity lifecycle for ordinary indexing and explicit migrators for backfills (section 7)
5. Add personalization for returning users (section 5)

Run [GardenCoop Chapter 2](../../samples/journeys/GardenCoop/02-LocalDiscovery/) for the smallest current local
embed-save-search path. Run [Usagi Picks](https://github.com/lbotinelly/usagipicks) for the bounded ratings → intent
→ vector candidates → explanation workflow. Treat hybrid matching, internet-scale
recommendation quality, and production tuning as separate claims that need their own provider and workload evidence.

**Related Guides:**
- [Entity Capabilities](entity-capabilities-howto.md) – Learn core entity patterns for data access and CRUD operations
- [PATCH Operations](patch-capabilities-howto.md) – Apply partial updates to entities across providers
- [Canon Entities](canon-capabilities-howto.md) – Aggregate data from multiple sources with conflict resolution
- [MCP over HTTP+SSE](mcp-http-sse-howto.md) – Expose your AI-powered entities to remote AI agents

When in doubt, stick to the capability-first patterns above. They keep your code provider-agnostic and ready for model upgrades without breaking changes.
