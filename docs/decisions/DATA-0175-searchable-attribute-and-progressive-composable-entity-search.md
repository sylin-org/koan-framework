---
id: DATA-0175
slug: searchable-attribute-and-progressive-composable-entity-search
domain: Data
status: Accepted
date: 2026-11-27
title: Replace [Lexical] and Entity.Lexical with [Searchable] and progressive composable Entity.Search(...)
supersedes:
  - DATA-0159
  - DATA-0165
related:
  - ARCH-0147
  - DATA-0160
  - DATA-0174
  - SEC-0041
---

# DATA-0175: Replace [Lexical] and Entity.Lexical with [Searchable] and progressive composable Entity.Search(...)

## Context

`DATA-0159` and `DATA-0165` introduced `[Lexical]` and `Entity.Lexical` as a store-specific full-text contract that **refused all entity writes (`NotSupportedException`)** whenever an entity was routed to a provider that did not advertise `query.lexical` (such as MongoDB, SQL Server, Redis, or `InMemory`). In practice:

- `"Lexical"` carried implementation-jargon ergonomics rather than domain intent (`"these fields are searchable by freeform text"`).
- Adding MongoDB or `InMemory` tests to an application like `SnapVault` broke `Save()` on `[Lexical]` entities instead of degrading search gracefully.
- `Entity.Lexical`, `Entity.Ai.Search` (`SemanticSearch`), REST `/search`, and MCP `semantic_search` were disconnected: `SemanticSearch` accepted no `Where` filter, and REST `/search` returned `404` unless an AI embedding provider was active.

**The business sentence:** mark an entity or its text members `[Searchable]` (or `[Embed]`), call `Article.Search("term")` or `Article.Where(a => a.Published).Search("term")`, and get the strongest search engine the active topology supports — hybrid vector+keyword, native SQLite FTS5 / PostgreSQL `tsvector`, or portable tokenized filter pushdown — without ever blocking writes on any database.

```csharp
[Searchable]
public class Article : Entity
{
    [Searchable(Weight = 2.0)]
    public string Title { get; set; } = "";

    public string Summary { get; set; } = "";

    [Searchable(CaseSensitive = true)]
    public string Code { get; set; } = "";
}

var matches = await Article.Where(a => a.Published).Search("distributed lock", limit: 20);
```

## Decision

1. **Retire `[Lexical]` and `Entity.Lexical`; introduce `[Searchable]` (`Koan.Data.Abstractions.Annotations`).** `SearchableAttribute` targets classes and `string` properties (`Weight = 1.0`, `CaseSensitive = false`, `Language = "english"`). Class-level `[Searchable]` (and `[Embed]` as an implicit fallback) automatically selects readable public `string` properties while excluding `[Identifier]`/`Id`, `[Privileged]`/`[Classified]`, `[IgnoreStorage]`, `[NotMapped]`, and `[EmbeddingIgnore]`. Property-level `[Searchable]` on `[Classified]`, `[IgnoreStorage]`, or `[NotMapped]` is rejected at compile time (`KOAN001`) and startup (`SearchableMetadata`).
2. **Never block entity writes based on full-text index support.** The `_lexicalRefusal` write gate in `EntityInterceptorPipeline` is removed. SQLite (`FTS5`) and PostgreSQL (`tsvector` + GIN) continue provisioning and maintaining native full-text indexes when `[Searchable]` is declared (`DataCaps.Query.FullText`), while providers without native full-text indexes persist entities normally.
3. **Elect search execution progressively across three tiers and record `koan.data.search.mode`:**
   - **Tier 1 (`hybrid`):** When `[Embed]` and `Vector<T>.IsAvailable` are active (`IEntityHybridSearchProvider` in `Koan.Data.AI`), fuses semantic vector similarity (pushing `Where` `Filter` into `VectorSearchRequest.Filter` before top-K when supported) with weighted keyword scoring.
   - **Tier 2 (`native-fts`):** When the active data adapter advertises `DataCaps.Query.FullText` (`IFullTextSearchRepository<TEntity, TKey>` on SQLite FTS5 and PostgreSQL `tsvector`), executes ranked BM25 / `ts_rank_cd` full-text search with `Where` scope pushdown and snippet extraction.
   - **Tier 3 (`portable-filter`):** On all other stores (`Mongo`, `InMemory`, `SqlServer`, `Json`, `Redis`, `Couchbase`), tokenizes the query and executes a scoped `Filter` pushdown/evaluation ranked by weighted term matches.
4. **Project `/search` on `EntityReadController<T>` and `{entity}_search` on `[Mcp]`.** Any entity with `[Searchable]` or `[Embed]` automatically serves `GET /api/{entities}/search?q=...` and MCP `{entity}_search` (preserving `{entity}_semantic_search` when semantic embeddings are active), governed by the entity's `[Access]` and `EntityAccess<T>` rules.

## Consequences

- **Positive:** Entities remain 100% portable across SQLite, Postgres, MongoDB, SQL Server, and `InMemory` without changing annotations.
- **Positive:** `Where(...).Search(...)` composes structured filtering with freeform text/semantic ranking in one expression.
- **Negative / Migration:** Replace `[Lexical]` with `[Searchable]` and `Entity.Lexical.Query(...)` with `Entity.Search(...)` / `Entity.Where(...).Search(...)`.

## Coalescence

- **Owners:** `Koan.Data.Abstractions` (`SearchableAttribute`, `DataCaps.Query.FullText`, `IFullTextSearchRepository`, `IEntitySearchProvider`, `IEntityHybridSearchProvider`), `Koan.Data.Core` (`SearchableMetadata`, `Data.Search`, `EntityScope`), `Koan.Data.AI` (`EntityHybridSearchProvider`), `Koan.Web` (`EntityReadController.Search`), `Koan.Mcp` (`DescriptorMapper`, `EndpointToolExecutor`), and SQLite/Postgres full-text adapters.
- **Deleted:** `LexicalAttribute`, `LexicalStatics` (`Entity.Lexical`), `LexicalSearchQuery`, and `EntityInterceptorPipeline._lexicalRefusal`.
