---
id: DATA-0179
slug: framework-bm25-search-and-consolidated-fts-dialects
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: current
date: 2026-11-28
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: framework BM25 search, snippet enrichment, consolidated FTS dialects, MySQL/Mongo FTS, and TEntity.SearchIndex
title: Centralize framework BM25 search and snippet enrichment in Koan.Data.Core, consolidate FTS dialects in Koan.Data.Relational, add MySQL and MongoDB full-text support, and replace Data.Lexical* with TEntity.SearchIndex
related:
  - DATA-0175
  - DATA-0174
  - DATA-0172
  - DATA-0120
  - ARCH-0135
---

# DATA-0179: Centralize framework BM25 search and snippet enrichment in Koan.Data.Core, consolidate FTS dialects in Koan.Data.Relational, add MySQL and MongoDB full-text support, and replace Data.Lexical* with TEntity.SearchIndex

## Context

`DATA-0175` replaced `[Lexical]` with `[Searchable]` and established the three-tier progressive search ladder (`hybrid`, `native-fts`, `portable-filter`). However, the underlying implementation still carried three structural asymmetries:

1. **Tier-3 search (`portable-filter`) used naive substring scoring and failed on multi-word, phrase, prefix, and negated queries.** Applications targeting SQL Server, Firebird, DuckDB, Redis, Couchbase, `Json`, or `InMemory` received unranked or over-broad matches with no phrase matching (`"exact phrase"`), no prefix wildcard (`prefix*`), no term exclusion (`-excluded`), no BM25 length normalization, and no highlighted snippets.
2. **SQLite FTS5 and PostgreSQL `tsvector` duplicated orchestration boilerplate, while MySQL and MongoDB lacked native full-text integration.** Both SQLite and PostgreSQL re-implemented `ILexicalSearchRepository<TEntity, TKey>` paging, scope filtering, and rebuild orchestration separately; MySQL `FULLTEXT` and MongoDB `$text` were absent from `native-fts` election; and Tier-2 engines without native snippet highlighting returned empty snippets.
3. **The index-management API remained exposed through legacy `Data<TEntity, TKey>.Lexical*` statics.** Operational calls (`Status()`, `Rebuild()`) still leaked `Lexical*` naming onto `Data<TEntity, TKey>` rather than sitting cleanly on the C# 14 entity facade (`TEntity.SearchIndex`).

**The business sentence:** every `[Searchable]` entity gets consistent `"exact phrase"`, `prefix*`, and `-excluded` query semantics, weighted BM25 ranking, and `<mark>...</mark>` snippets across all 14 data adapters, while relational and MongoDB connectors plug into one shared full-text dialect contract.

```csharp
var hits = await Article
    .Where(a => a.Published)
    .Search("\"distributed lock\" lease* -deprecated", limit: 20);

var status = await Article.SearchIndex.Status();
await Article.SearchIndex.Rebuild();
```

## Decision

1. **Centralize query parsing, BM25 scoring, snippet enrichment, and candidate pushdown in `Koan.Data.Core`.**
   - **`SearchQueryParser`:** Parses freeform query text into structured positive terms, `"exact phrase"` clauses, `prefix*` wildcard tokens, and `-excluded` negations under Unicode normalization (`FormKC` + diacritic-insensitive folding unless `[Searchable(CaseSensitive = true)]`).
   - **`Bm25Scorer`:** Computes multi-field weighted BM25 scores (`k1 = 1.2`, `b = 0.75`) over `[Searchable(Weight = ...)]` fields, normalizing term frequency by field length relative to candidate corpus averages.
   - **`SearchSnippetBuilder`:** Extracts `<mark>...</mark>` 12-word contextual windows centered on the highest-scoring matched terms, enriching both Tier-3 results and any Tier-2 (`native-fts`) match whose store adapter does not emit native snippets (such as MySQL or MongoDB).
   - **`Filter.Or` candidate pushdown:** Translates parsed positive and prefix terms into bounded `Filter.Or` candidate predicates pushed down to the underlying `IQueryRepository` before in-framework BM25 ranking and negation/phrase verification, giving all 14 adapters real BM25 search without custom per-adapter Tier-3 code.

2. **Consolidate FTS orchestration into `RelationalRepositoryBase.Lexical` + `IRelationalFullTextDialect` (`Koan.Data.Relational`) and add MySQL and MongoDB native FTS.**
   - `RelationalRepositoryBase.Lexical` owns shared `IFullTextSearchRepository` / `ILexicalSearchRepository` query execution, `Where` scope pushdown, bounded candidate fetch, and `Rebuild()` / `Status()` coordination, delegating DDL and SQL generation to per-provider `IRelationalFullTextDialect` implementations (SQLite FTS5, PostgreSQL `tsvector` + GIN, and `MySqlFullTextDialect`).
   - **`MySqlFullTextDialect`** provisions `FULLTEXT` indexes over `[Searchable]` columns and executes `MATCH (...) AGAINST (... IN BOOLEAN MODE)` queries through the consolidated relational seam.
   - **`MongoRepository`** provisions MongoDB `$text` indexes with per-field weights from `[Searchable(Weight = ...)]` and executes `$text` queries sorted and scored via `{$meta: "textScore"}`, advertising `DataCaps.Query.Lexical` / full-text support while letting `SearchSnippetBuilder` synthesize `<mark>...</mark>` windows.

3. **Replace public `Data<TEntity, TKey>.Lexical*` statics with `TEntity.SearchIndex`.**
   - Remove the public `LexicalSearch`, `LexicalRebuild`, and `LexicalStatus` static methods from `Data<TEntity, TKey>`.
   - Expose `TEntity.SearchIndex` as the single entity-first facet (`await Article.SearchIndex.Status()`, `await Article.SearchIndex.Rebuild()`), governed by the same read and schema/admin operation guards (`ARCH-0135`).

## Consequences

- **Positive:** All 14 data adapters deliver identical query syntax (`"phrase"`, `prefix*`, `-excluded`), weighted BM25 ranking, and 12-word `<mark>...</mark>` snippets regardless of whether the backing store provides native FTS.
- **Positive:** Adding native FTS for a relational dialect (such as MySQL) requires implementing only `IRelationalFullTextDialect`, eliminating duplicated repository orchestration across SQLite and PostgreSQL.
- **Negative / Migration:** Callers using `Data<TEntity, TKey>.LexicalStatus()` or `Data<TEntity, TKey>.LexicalRebuild()` migrate to `TEntity.SearchIndex.Status()` and `TEntity.SearchIndex.Rebuild()`, and callers using `Data<TEntity, TKey>.LexicalSearch(...)` migrate to `TEntity.Search(...)` / `TEntity.Where(...).Search(...)`.

## Coalescence

- **Owners:** `Koan.Data.Core` (`SearchQueryParser`, `Bm25Scorer`, `SearchSnippetBuilder`, `Data.Search`, `TEntity.SearchIndex`), `Koan.Data.Relational` (`RelationalRepositoryBase.Lexical`, `IRelationalFullTextDialect`), `Koan.Data.Relational.Sqlite`, `Koan.Data.Relational.Npgsql`, `Koan.Data.Relational.MySql` (`MySqlFullTextDialect`), and `Koan.Data.Mongo` (`MongoRepository`).
- **Retired:** Public `Data<TEntity, TKey>.LexicalSearch`, `Data<TEntity, TKey>.LexicalRebuild`, and `Data<TEntity, TKey>.LexicalStatus` statics.
