---
type: RECIPE
recipe: search-by-keyword
title: "Search text by keyword, phrase, and relevance"
domain: data
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/recipes/search-by-keyword.md - verified against SearchableAttribute, SearchQueryParser, Bm25Scorer, SearchSnippetBuilder, EntitySearchIndexAccessor, EntityReadController.Search, and KOAN001 sources
gets_you: "Ranked, scoped keyword and phrase search across every store — with BM25 scoring, highlighted snippets, automatic HTTP and MCP search surfaces, and zero-blocking writes."
works_if: "Your Entities hold text fields (titles, descriptions, codes, notes) that users or agents search by words, prefixes, or exact phrases."
costs: "Nothing extra to operate. SQLite FTS5, PostgreSQL tsvector, MySQL FULLTEXT, and MongoDB text indexes run inside the store you already have; other stores use portable in-app BM25 filtering."
ingredients:
  - "one | [Searchable], Entity.Search, Entity.SearchScored, and Entity.Where(...).Search(...) | Sylin.Koan.Data.Core"
  - "one | entity store, user's choice (native FTS on Sqlite, Postgres, MySql, Mongo; portable BM25 on all 14 stores) | Sylin.Koan.Data.Connector.Sqlite, Sylin.Koan.Data.Connector.Postgres, Sylin.Koan.Data.Connector.MySql, Sylin.Koan.Data.Connector.Mongo, Sylin.Koan.Data.Connector.SqlServer, Sylin.Koan.Data.Connector.InMemory, Sylin.Koan.Data.Connector.Json"
  - "optional | GET /api/{entities}/search?q=... HTTP projection | Sylin.Koan.Web"
  - "optional | {entity}_search MCP tool projection | Sylin.Koan.Mcp"
  - "optional | Tier 1 hybrid vector + keyword fusion when paired with [Embed] | Sylin.Koan.Data.AI"
---

# Search text by keyword, phrase, and relevance

Declare `[Searchable]` on an `Entity` or its text properties and run ranked, scoped freeform search
across every store without changing how you save records.

## When this is the answer

"Let users search articles by phrase or SKU prefix." "Filter to published docs first, then rank by
relevance and show a highlighted snippet." "Use native full-text search on SQLite or Postgres without
breaking our `InMemory` test runs."

Keyword search (`[Searchable]`) solves exact words, codes, prefixes, and negative exclusions — without
requiring an AI model or vector index. If you also want conceptual similarity ("things like this"),
add `[Embed]` and `Sylin.Koan.Data.AI` so keyword search automatically upgrades to Tier 1 `hybrid`.

## Assembly

Reference `Sylin.Koan.App` (which brings `Sylin.Koan.Data.Core` and `Sylin.Koan.Web`) plus a data
connector such as `Sylin.Koan.Data.Connector.Sqlite`:

```powershell
dotnet add package Sylin.Koan.App
dotnet add package Sylin.Koan.Data.Connector.Sqlite
```

Decorate the Entity or individual properties with `[Searchable]`:

```csharp
using Koan.Data.Abstractions.Annotations; // [Searchable], [Privileged], [IgnoreStorage]
using Koan.Data.Core;                     // Where, Search, SearchScored, SearchIndex
using Koan.Data.Core.Model;               // Entity
using Koan.Mcp;                           // [Mcp]
using Koan.Web.Controllers;               // EntityController<T>
using Microsoft.AspNetCore.Mvc;

[Searchable(Language = "english")]
[Mcp("Knowledge base articles")]
public class Article : Entity
{
    [Searchable(Weight = 2.0)]
    public string Title { get; set; } = "";

    public string Summary { get; set; } = "";

    [Searchable(CaseSensitive = true, Weight = 1.5)]
    public string Code { get; set; } = "";

    public bool Published { get; set; }

    [Privileged]
    public string InternalNotes { get; set; } = ""; // automatically excluded from search
}

[Route("api/articles")]
public class ArticlesController : EntityController<Article>;
```

Class-level `[Searchable(Language = "english")]` includes every non-privileged persistent `string`
property (with `Weight = 1.0`, `CaseSensitive = false` by default), while property-level
`[Searchable(Weight = 2.0, CaseSensitive = true)]` tunes individual weights and exact-case tokens.
Compile-time analyzer **`KOAN001`** refuses `[Searchable]` on properties marked `[Classified]`,
`[IgnoreStorage]`, or `[NotMapped]`.

### Query syntax, BM25 scoring, and composable `Where`

Call `Entity.Search(...)` for entities, `Entity.SearchScored(...)` for `EntitySearchHit<TEntity>`
(`Entity`, `Score`, and a 12-word `<mark>...</mark>` `Snippet`), or compose with `Entity.Where(...)`
(`EntityScope<TEntity>`):

```csharp
await new Article
{
    Title = "Distributed lease recovery",
    Summary = "How workers renew leases safely across restarts without split-brain writes",
    Code = "LEASE-04",
    Published = true
}.Save(ct);

// Simple ranked search across searchable properties
IReadOnlyList<Article> plainHits = await Article.Search("lease", limit: 10, ct: ct);

// Composable scope + scored hits with 12-word <mark>...</mark> snippets
IReadOnlyList<EntitySearchHit<Article>> scored = await Article
    .Where(a => a.Published)
    .SearchScored("\"lease recovery\" worker* -deprecated -\"old protocol\"", limit: 10, minScore: 0.25, ct: ct);

foreach (EntitySearchHit<Article> hit in scored)
{
    Console.WriteLine($"{hit.Entity.Title} ({hit.Score:F2}): {hit.Snippet}");
}
```

`SearchQueryParser` supports `"exact phrase"`, `prefix*`, `-excluded`, and `-"excluded phrase"`,
performs diacritic folding and plural/prefix light-stem matching, and ranks candidates with
multi-field weighted BM25 (`k1 = 1.2, b = 0.75`).

### The 3-tier election ladder and `SearchIndex`

Koan elects the strongest available execution tier and records it in the `koan.data.search.mode`
runtime fact — **`Save()` never blocks** on stores without native full-text indexes:

| Tier | `koan.data.search.mode` | When it wins | Mechanics |
|---|---|---|---|
| Tier 1 | `hybrid` | `[Embed]` is declared, `Sylin.Koan.Data.AI` is referenced, and `Vector<T>.IsAvailable` is true | Embeds the query, pushes `Where` predicates into `VectorSearchRequest.Filter` before Top-K, and fuses with weighted keyword score |
| Tier 2 | `native-fts` | Entity declares `[Searchable]` and the elected store advertises `DataCaps.Query.Lexical` | Queries SQLite `FTS5`, PostgreSQL `tsvector`, MySQL `FULLTEXT`, or MongoDB `$text` with filter pushdown and 12-word `<mark>...</mark>` snippets |
| Tier 3 | `portable-filter` | All other stores (`SqlServer`, `InMemory`, `Json`, `Redis`, `Couchbase`, `CouchDb`, `Cockroach`, `Firebird`, `DuckDb`) | Evaluates `SearchQueryParser` and multi-field weighted BM25 (`k1 = 1.2, b = 0.75`) with `SearchSnippetBuilder` highlights across all 14 stores |

Inspect or backfill a native full-text index after adding `[Searchable]` to an existing dataset:

```csharp
var status = await Article.SearchIndex.Status(ct);
if (!status.IsReady)
{
    long indexedCount = await Article.SearchIndex.Rebuild(ct);
}
```

### Automatic HTTP and MCP projection

- **HTTP (`Sylin.Koan.Web`):** `EntityController<Article>` (or `EntityReadController<Article>`)
  automatically exposes `GET /api/articles/search?q=lease&topK=10&minScore=0.25`, enforcing
  `[Access]`, `EntityAccess<T>`, and `WirePolicy` on every returned hit.
- **MCP (`Sylin.Koan.Mcp`):** Decorating `Article` with `[Mcp("...")]` automatically projects the
  `article_search` tool governed by the exact same access and `[Privileged]` redaction policies.

Depth: [Progressive Entity search](../capabilities/data/search.md) ·
[Entity capabilities reference](../reference/data/index.md).

## Prove it

1. **Behavior** — save two `Article` rows where one matches `Title` (`Weight = 2.0`) and one matches
   only `Summary`, query `GET /api/articles/search?q=...` and `Article.Where(a => a.Published).SearchScored(...)`,
   and assert the `Title` match scores higher and returns a `<mark>...</mark>` `Snippet` while
   unpublished or `-excluded` rows are omitted.
2. **Composition** — inspect `/.well-known/Koan/facts` (or `koan://facts`) and assert
   `koan.data.search.mode` reports `native-fts` on SQLite/PostgreSQL/MySQL/MongoDB, `portable-filter`
   on `InMemory`/`Json`/`SqlServer`, or `hybrid` when `[Embed]` + `Vector<T>` are active.
3. **Correction** — verify `KOAN001` emits a compiler warning if `[Searchable]` is added to a
   `[Classified]` or `[IgnoreStorage]` property, and confirm calling `await Article.SearchIndex.Rebuild(ct)`
   indexes rows written before `[Searchable]` was added.

## Boundaries

- `portable-filter` (`Tier 3`) scores in-process across store-filtered candidates; graduate large
  text corpora to SQLite `FTS5`, PostgreSQL `tsvector`, MySQL `FULLTEXT`, MongoDB `$text`, or
  `[Embed]` hybrid search.
- `[Privileged]`, `[Classified]`, and `[Secret]` properties are excluded from search indexes and
  `SearchSnippetBuilder` highlights; `[Searchable]` on `[Classified]` triggers `KOAN001`.
- Adding `[Searchable]` to an already-populated table requires `await TEntity.SearchIndex.Rebuild(ct)`
  to backfill native FTS rows created prior to the attribute.

## Interacts with

**Semantic search.** Adding `[Embed]` and `Sylin.Koan.Data.AI` alongside `[Searchable]` automatically
promotes `Entity.Search` to Tier 1 `hybrid` fusion — see [search by meaning](search-by-meaning.md).

**Access control and sensitive fields.** `Entity.Where(...).Search(...)` and `GET /api/{entities}/search`
compose row-level `[Access]` / `EntityAccess<T>` rules before Top-K truncation and exclude
`[Privileged]`/`[Secret]` fields — see [control who can do what](control-who-can-do-what.md) and
[protect sensitive fields](protect-sensitive-fields.md).
