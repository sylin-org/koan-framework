---
type: REFERENCE
domain: data
title: "Progressive Entity search"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: not-yet-tested
  scope: docs/capabilities/data/search.md - authored against Wave 10 Data.Search, SearchableAttribute, EntityScope, EntityReadController.Search, and DescriptorMapper sources
---

# Progressive Entity search

Declare `[Searchable]` on an `Entity` or its text properties and run ranked, scoped freeform search across every store — automatically electing hybrid vector+keyword, native full-text index, or portable tokenized filtering without ever blocking writes.

## You need

| Piece | Package | Note |
|---|---|---|
| `[Searchable]`, `Entity.Search`, `Entity.SearchScored`, `TEntity.SearchIndex`, and `EntityScope<T>` | `Sylin.Koan.Data.Core` (built-in via `Sylin.Koan.App`) | owns the descriptor's search fold (`EntityDescriptor.Search`), `SearchQueryParser`, `Bm25Scorer`, `SearchSnippetBuilder`, and 3-tier progressive search election |
| One Entity store | `Sylin.Koan.Data.Connector.Sqlite` (`FTS5`), `Sylin.Koan.Data.Connector.Postgres` (`tsvector`), `Sylin.Koan.Data.Connector.MySql` (`FULLTEXT`), `Sylin.Koan.Data.Connector.Mongo` (`` `$text` ``), or any other Data connector | FTS5/`tsvector`/`FULLTEXT`/`` `$text` `` run `native-fts`; all other adapters run `portable-filter` with weighted BM25 |
| Hybrid semantic + keyword fusion (optional) | `Sylin.Koan.Data.AI` + embedding + vector connector | activates Tier 1 `hybrid` whenever `[Embed]` and `Vector<T>.IsAvailable` are active |
| HTTP search endpoint (optional) | `Sylin.Koan.Web` | exposes `GET /api/{entities}/search?q=...&topK=10&minScore=...` |
| MCP search tool (optional) | `Sylin.Koan.Mcp` | projects `{entity}_search` on `[Mcp]` entities |

## The constraint box

> **The constraint:** `[Searchable]` never blocks `Save()` on stores without native full-text
> indexes, and `KOAN001` rejects `[Searchable]` combined with `[Classified]`, `[IgnoreStorage]`,
> or `[NotMapped]` at compile time. `Entity.Where(...).Search(...)` pushes filters down where
> supported and evaluates residual predicates in memory, so caller rules are never bypassed — inspect
> `koan.data.search.mode` in `/.well-known/Koan/facts` to confirm whether `hybrid`, `native-fts`, or
> `portable-filter` executed.

## How the three tiers elect

For any `Entity.Search(...)`, `Entity.SearchScored(...)`, or `Entity.Where(...).Search(...)` call, Koan elects the strongest available tier and records `koan.data.search.mode` in runtime facts:

| Tier | Fact value | When it wins | Mechanics |
|---|---|---|---|
| Tier 1 | `hybrid` | `[Embed]` is declared, `Sylin.Koan.Data.AI` is referenced, and `Vector<T>.IsAvailable` is true | Embeds query, pushes `Where` filter into `VectorSearchRequest.Filter` before Top-K where supported, and fuses with weighted keyword score |
| Tier 2 | `native-fts` | Entity has explicit `[Searchable]` and the elected Data connector advertises `DataCaps.Query.Lexical` (`DataCaps.Query.FullText`) | Queries SQLite (`FTS5`), PostgreSQL (`tsvector`), MySQL/MariaDB (`FULLTEXT`), or MongoDB (`` `$text` ``) with filter pushdown, BM25 ranking, and 12-word `<mark>...</mark>` snippets |
| Tier 3 | `portable-filter` | All other stores (`SqlServer`, `InMemory`, `Json`, `Redis`, `Couchbase`, `CouchDb`, `Cockroach`, `Firebird`, `DuckDb`) or entities without native FTS | Evaluates `SearchQueryParser` (`"exact phrase"`, `prefix*`, `-excluded`, diacritic folding, plural/prefix stem matching) and ranks via multi-field weighted BM25 (`k1=1.2, b=0.75`) with 12-word `<mark>...</mark>` `SearchSnippetBuilder` highlights across all 14 adapters |

Inspect or rebuild a native full-text index at runtime with `await Article.SearchIndex.Status(ct)` and `await Article.SearchIndex.Rebuild(ct)`.

## Declare `[Searchable]` and run scoped queries

```csharp
using Koan.Core;                          // AddKoan()
using Koan.Data.Abstractions.Annotations; // [Searchable], [Privileged]
using Koan.Data.Core;                     // Where, Search, SearchScored, Save
using Koan.Data.Core.Model;               // Entity

[Searchable(Language = "english")]
public class Article : Entity
{
    [Searchable(Weight = 2.0)]
    public string Title { get; set; } = "";

    public string Summary { get; set; } = "";

    [Searchable(CaseSensitive = true, Weight = 1.5)]
    public string Code { get; set; } = "";

    public bool Published { get; set; }

    [Privileged]
    public string InternalReviewerNotes { get; set; } = ""; // automatically excluded from search
}

var saved = await new Article
{
    Title = "Distributed lease recovery",
    Summary = "How workers renew leases safely across restarts",
    Code = "LEASE-04",
    Published = true
}.Save(ct);

// Simple ranked search across all searchable properties:
var hits = await Article.Search("lease", limit: 10, ct: ct);

// Scoped search composing Entity.Where(...) with score and snippet inspection:
var scored = await Article
    .Where(a => a.Published)
    .SearchScored("LEASE-04", limit: 10, minScore: 0.5, ct: ct);

foreach (var hit in scored)
{
    Console.WriteLine($"{hit.Entity.Title} ({hit.Score:F2}): {hit.Snippet}");
}

// Non-search ordered listing on the same EntityScope<T>:
var recent = await Article
    .Where(a => a.Published)
    .Sort("-Title")
    .Page(1, 20, ct);
```

## HTTP and MCP projection

When `Sylin.Koan.Web` is referenced, `EntityController<T>` (or `EntityReadController<T>`) automatically serves `GET /api/{entities}/search?q=...&topK=10&minScore=...` for any entity carrying `[Searchable]` or `[Embed]`, enforcing `[Access]` and `EntityAccess<T>` row constraints on every result.

When `Sylin.Koan.Mcp` is referenced, `[Mcp]` entities project `{entity}_search` (for `[Searchable]`) and `{entity}_semantic_search` (when `[Embed]` and `Sylin.Koan.Data.AI` are active), governed by the identical `[Access]`, `EntityAccess<T>`, and `[Privileged]` redaction policies.

## Do not, at this level

- Do not mark `[Classified]`, `[Secret]`, `[IgnoreStorage]`, or `[NotMapped]` properties with `[Searchable]` — `KOAN001` rejects the declaration at compile time.
- Do not rely on `portable-filter` (`Tier 3`) for massive corpora without measuring — graduate to SQLite FTS5, PostgreSQL `tsvector`, or `[Embed]` hybrid search when corpus size demands an index.
- Do not write manual `Search` controller actions beside `EntityController<T>` unless you need a custom response contract.

## Read next

- [Semantic search](../ai/semantic-search.md) — `[Embed]` and `Entity.Ai.Search` vector retrieval
- [Entity capability hooks](entities.md) — `Entity.Where(...)` (`EntityScope<T>`) filter and sort composition
- [Entity HTTP API](../web/entity-api.md) — `GET /api/{entities}/search` and governed REST verbs
- [Entity MCP surface](../agents/entity-mcp.md) — `{entity}_search` tool projection
