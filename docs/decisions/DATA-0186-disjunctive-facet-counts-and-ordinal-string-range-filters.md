---
id: DATA-0186
slug: disjunctive-facet-counts-and-ordinal-string-range-filters
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-02
last_updated: 2026-12-02
framework_version: v2.3.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: accepted decision record for the Koan v2.3 Data slice (Frontier dogfood #19, #20, and the facet-count request); implemented in commit 7fba8b599 on top of the LINQ ordinal lowering and SQLite sargable prefix shipped in v2.1 S
title: Add leave-one-out disjunctive facet counts (BitsetFacetIndex, FacetDimension, Entity.FacetCounts) and make in-memory string range comparison ordinal
related:
  - DATA-0096
  - DATA-0170
  - DATA-0174
  - DATA-0185
---

# DATA-0186: Add leave-one-out disjunctive facet counts (BitsetFacetIndex, FacetDimension, Entity.FacetCounts) and make in-memory string range comparison ordinal

> **Status: accepted on 2026-12-02** for Koan v2.3, resolving Frontier dogfood items `#19` and `#20` and the
> catalog facet-count request. Implemented in `7fba8b599`; the LINQ lowering and the SQLite prefix range it relies on
> shipped earlier (`8dac410ba` and `15abc1efc`, v2.1 S) and gain their evidence here.

## Context

A catalog application on Koan v2.2 (providers, capability areas, VRAM buckets, a search box) exposed two gaps in
`Koan.Data.Core` and `Koan.Data.Abstractions`:

1. **No faceted counting (`facets`).** A filter sidebar needs, for every facet group, how many rows each value would
   match if the user changed *that* group's selection while every other group's selection stayed applied
   (leave-one-out, or "disjunctive", counting). Koan had `Count`, `Exists`, and inline aggregates (DATA-0180) but no
   grouped value counts. Applications wrote one `Count` per value per group, or loaded `All()` and hand-rolled the
   counting loop, and most got the leave-one-out rule wrong: counting a group under its own selection collapses the
   sidebar to the selected value.
2. **String range filters disagreed between pushdown and memory (`#19`, `#20`).** Since v2.1 S,
   `LinqFilterCompiler` lowers `string.CompareOrdinal(x.F, c) op 0`, `string.Compare(x.F, c, StringComparison.Ordinal) op 0`
   and `x.F.CompareTo(c) op 0` to ordinary `Gt`/`Gte`/`Lt`/`Lte` `FieldFilter`s, and SQLite answers `StartsWith` as a
   `COLLATE BINARY` half-open range that the B-tree can search. But `InMemoryFilterEvaluator.CompareSatisfies` still
   compared two strings with `Comparer.Default`, which is culture-sensitive under the current culture. The same
   filter therefore meant ordinal on SQLite and culture order on `InMemory`, `Json`, Redis, DynamoDB, CouchDB,
   Couchbase residuals, and every in-memory residual. Under a culture comparer `"Google.Upper"` falls inside
   `["google.", "google/")`; ordinally it does not.

## Decision

1. **A standalone bitset facet engine (`Koan.Data.Core.Facets`).**
   - `BitsetFacetIndex.Build<TItem>(IReadOnlyList<TItem> items, Action<BitsetFacetIndexBuilder<TItem>> configure)`
     builds an immutable index. The builder declares groups with `Facet(group, Func<TItem, string?>)`,
     `FacetMany(group, Func<TItem, IEnumerable<string>>, bool hierarchicalDotRollups = false)`, and
     `Bucket(group, bucketKey, Func<TItem, bool>)`. With `hierarchicalDotRollups`, `"area.audio.tts"` also indexes
     `"area"` and `"area.audio"`.
   - `BitsetFacetIndex<TItem>.Evaluate()`, `Evaluate(BitsetFacetQuery<TItem>)`, and
     `Evaluate(BitsetFacetQuery, Func<TItem, int, bool>? textPredicate = null)` return a
     `BitsetFacetResult<TItem>` (`TotalMatched`, `MatchedItems`, `MatchedIndices`, `ByteFootprint`,
     `DisjunctiveCounts`).
   - `BitsetFacetQuery` carries per-group `Selections` (a `!token` entry is an exclusion), `Exclusions`, per-group
     `GroupModes`, and `DefaultMode` (`FacetSelectionMode.OrWithinGroup` by default, or `AndWithinGroup`).
     `BitsetFacetQuery<TItem>` adds an item-level `TextPredicate`.
2. **A store-backed facet count (`FacetDimension<TEntity>` and `FacetCounts`).**
   - `FacetDimension<TEntity>` describes one group by a single-value selector, a multi-value selector, or a
     `FieldPath` (`FacetDimension<TEntity>.Single`, `.Many`, `.ForField`), with an optional `ActiveFilter`, an optional
     `FieldPath` for pushdown, and `hierarchicalDotRollups`.
   - `Data<TEntity, TKey>.FacetCounts(Filter? baseFilter, IReadOnlyDictionary<string, FacetDimension<TEntity>> dimensions,
     IReadOnlyDictionary<string, string?>? activeSelections = null, CancellationToken ct = default)` and the Entity static
     `TEntity.FacetCounts(...)` with the same parameters return
     `Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>>` (group, then value, then count).
     The internal `FacetQueryExecutor` is the one owner of both forms.
3. **Ordinal in-memory string ranges (`#20`).** `InMemoryFilterEvaluator.CompareSatisfies` compares two `string`
   operands with `string.CompareOrdinal` before any other rule. This matches `DictionaryFilterEvaluator`, the
   ordinal LINQ lowering, and SQLite's `COLLATE BINARY` prefix range.
4. **Evidence for the SQLite prefix range (`#19`).** No SQLite code changed in v2.3. The new spec proves that
   `StartsWith` and a `CompareOrdinal` range push down with no fallback, keep ordinal results, and that
   `EXPLAIN QUERY PLAN` shows a B-tree `SEARCH` on the primary key and on an `[Index]`ed JSON property.

```csharp
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Facets;

var dimensions = new Dictionary<string, FacetDimension<Model>>
{
    ["provider"] = FacetDimension<Model>.ForField(FieldPath.Of(nameof(Model.Provider))),
    ["area"] = FacetDimension<Model>.Many(m => m.Areas,
        fieldPath: FieldPath.Of(nameof(Model.Areas)), hierarchicalDotRollups: true)
};

var counts = await Model.FacetCounts(
    Filter.Path(nameof(Model.VramGb), FilterOperator.Lte, 16),
    dimensions,
    new Dictionary<string, string?> { ["provider"] = "google", ["area"] = "area.audio" },
    ct);

var googleUnderArea = counts["provider"]["google"]; // counted with "area" applied, "provider" left out

// Ordinal range: lowers to Gte/Lt and now means the same thing in memory and on SQLite.
var google = await Model.Where(m => string.CompareOrdinal(m.Id, "google.") >= 0
                                 && string.CompareOrdinal(m.Id, "google/") < 0).ToList(ct);
```

## Semantics

- **Leave-one-out counting.** For a group with no active constraint, each value counts over the fully matched set.
  For a group with an active constraint, each value counts over the base set intersected with every *other*
  group's constraint, never its own. A row with several values in one group counts once under each value.
- **How the index is built.** Each `(group, token)` pair owns a `ulong[]` of `ceil(n / 64)` words, one bit per item
  position. Selections combine with `OR`/`AND` word loops, exclusions with `AND NOT`, and a count is
  `PopCount(target & token)`. `ByteFootprint` reports the bitset bytes only (`tokens * ceil(n/64) * 8`), not the items,
  dictionaries, or per-evaluation scratch arrays.
- **Exclusions are not left out.** An exclusion (`!token`) is applied to the base mask for every group, including
  its own, so the excluded token reports `0` in its own group.
- **Two execution paths in `FacetCounts`.** Constraints are classified per group first:
  - A dimension with an `ActiveFilter` contributes that `Filter`, and `activeSelections` for that group are ignored.
  - A selection on a `FieldPath` dimension without dot rollups and without a leading `!` becomes
    `FieldFilter(path, Eq, value)` for a scalar or `Has` for a collection.
  - Any other selection (selector-only dimensions, dot-rollup dimensions, `!` exclusions) is a selector selection.
  - **Pushed-down path:** when no selector selection exists, the executor builds one leave-one-out `Filter` per
    group, deduplicates them with `Filter.Equivalent`, and runs one materialized query per distinct filter through
    the ordinary `All(QueryDefinition)` path. Each result set is indexed and counted in memory. That is at most
    one query per constrained group, plus one shared query for all unconstrained groups.
  - **In-memory bitset path:** when any selector selection exists, the executor runs one query under `baseFilter`,
    evaluates every pushable constraint with `InMemoryFilterEvaluator` into an extra group mask, and counts
    everything in the bitset.
- **Per adapter.** "Pushdown" here means the *filter* runs where the adapter's `FilterSupport` allows; counting
  never runs in the store. Every adapter returns the same counts only when it evaluates the constraint filters the
  same way as `InMemoryFilterEvaluator`. Partition, read scopes, residual completion, and field transforms apply
  exactly as for `All(QueryDefinition)`. No adapter has a native `GROUP BY` or `$facet` lowering.
- **Ordinal string ranges.** `Gt`/`Gte`/`Lt`/`Lte` between two strings in `InMemoryFilterEvaluator` are ordinal
  (UTF-16 code unit order, case-sensitive). SQLite's `StartsWith` range is `[prefix, PrefixUpperBound(prefix))` under
  `COLLATE BINARY`. It falls back to `substr(...) = ...` for an empty prefix, a prefix ending in an unpaired surrogate,
  and a prefix ending in U+10FFFF. Only a literal `0` on the other side of the compare call qualifies for lowering;
  `>= 1` stays a `ClrFilter`.

## Consequences

- **Positive:** A filter UI gets correct disjunctive counts in one call over any adapter, with hierarchical
  rollups, predicate buckets, and exclusions. `BitsetFacetIndex` is also usable on any resident list without a
  store.
- **Positive:** An ordinal string range or prefix now returns the same rows in memory and on SQLite. On SQLite it is
  an index search, not a scan.
- **Negative / full materialization:** `FacetCounts` calls the unbounded materialized query path with no
  `absoluteMaxRecords` bound. It loads whole entities, not just the faceted fields, and holds them all in memory.
  The pushed-down path can load the same rows several times, once per distinct leave-one-out filter. It suits
  catalogs of thousands to low hundreds of thousands of rows, not open-ended tables. There is no streaming,
  sampling, or top-N cap.
- **Negative / memory:** bitset memory grows as `distinct tokens * rows / 8` bytes per group. A high-cardinality
  group (free text, ids, timestamps) on 1,000,000 rows costs about 125 KB per distinct value, so 10,000 values is
  about 1.25 GB. Nothing refuses or warns. Keep facet groups low-cardinality.
- **Negative / single selection:** `activeSelections` carries one `string?` per group, so multi-select within a
  group (the main reason for `OrWithinGroup`) needs an `ActiveFilter` (for example `Filter.In`) on that dimension.
- **Negative / inconsistent result keys:** on the pushed-down path, a value that matches no row in its
  leave-one-out set has no entry at all. On the bitset path it reports `0` whenever it occurs in the base set. Read
  counts with `TryGetValue`, never the indexer.
- **Risk / two evaluators for one constraint:** the same `ActiveFilter` or field selection runs in the store on the
  pushed-down path, but in `InMemoryFilterEvaluator` as soon as any other group has a selector selection. Where the
  store's string equality or collation differs from the ordinal oracle (SQL Server and MySQL default collations
  fold case), counts can change when an unrelated group's selection is added.
- **Risk / selector and `FieldPath` can disagree:** a dimension with both a selector and a `FieldPath` indexes
  values through the selector but pushes the selection through the field. If the two disagree (formatting,
  normalization), the pushed filter matches different rows than the counted tokens.
- **Risk / non-string fields:** a `FieldPath` selection is pushed as the raw selection string. For an `int`, enum,
  or other non-string field, whether that string compares equal to the stored value depends on the adapter's value
  coercion, which the v2.3 specs do not cover. `ForField` tokens are `Convert.ToString(value, InvariantCulture)`.
- **Thread-safety:** `FacetQueryExecutor` is stateless and each `Evaluate` allocates its own masks, so concurrent
  evaluation of one built index is safe. The index keeps a reference to the caller's `items` list, and
  `MatchedItems` index into it, so mutating that list after `Build` corrupts results. The frozen index also shares
  its token arrays with the builder, so a builder captured outside `configure` and used after `Build` mutates the
  index.
- **Behavior change / ordinal ranges:** any in-memory string `Gt`/`Gte`/`Lt`/`Lte` that relied on culture order
  changes meaning. For example, `"Banana" < "apple"` is now true. This affects `InMemory`, `Json`, Redis,
  DynamoDB, CouchDB, Couchbase scans, KV filters, and every residual completion.
- **Boundary / adapters where ordinal ranges are not promised:** the relational translators emit plain `>=`/`<`.
  On PostgreSQL the comparison uses the database collation (`NpgsqlDialect` forces `COLLATE "C"` only for `DateTime`
  operands). On SQL Server and MySQL, non-key JSON values use the default, usually case-insensitive, collation.
  Identity columns there are binary (`Latin1_General_BIN2`, `utf8mb4_bin`). Mongo and the remaining document
  stores use their own collation. Ordinal range semantics are proven only for the in-memory evaluators and
  SQLite.
- **Boundary / sort and filter mismatch:** `InMemorySorter.ValueComparer` still orders two strings with
  `IComparable.CompareTo`, which is culture-sensitive. In-memory sort order and in-memory range filters on
  strings can therefore disagree, which matters to any keyset-style continuation over a string key on an
  in-memory-sorted adapter.
- **Neutral:** all surface is additive. No HTTP, MCP, or `EntityScope<T>` projection of `FacetCounts` exists yet.
  Facet counting has no `koan://facts` receipt and does not report which path it took.

## Evidence

- `tests/Suites/Data/Core/Koan.Tests.Data.Core/Specs/DisjunctiveFacetsAndStringRangeSpec.cs`:
  - bitset rollups, buckets, `!` exclusions, `TextPredicate`, leave-one-out counts, and `AndWithinGroup`;
  - `Data.FacetCounts` on the pushed-down path (two `ActiveFilter`s) and `TEntity.FacetCounts` on the bitset path
    (selections with dot rollups) over `InMemory`;
  - `LinqFilterCompiler` lowering of the three ordinal compare forms with no `ClrFilter` residual, and ordinal
    in-memory range results that exclude `Google.Upper` and `google/slash`.
- `tests/Suites/Data/Connector.Sqlite/Koan.Data.Connector.Sqlite.Tests/Specs/SqlitePrefixRangePushdownSpec.cs`:
  - `StartsWith` on the key and on an `[Index]`ed property, plus a `CompareOrdinal` range, all under
    `PushdownGuard.NothingFallsBack`;
  - `EXPLAIN QUERY PLAN` shows `SEARCH` on the primary key and `USING INDEX` on the JSON property. These plans run
    against hand-written SQL that mirrors the emitted shape, not the translator's own output.
- Not covered: facet counts on any adapter other than `InMemory`, scale or memory behavior, non-string facet fields,
  and ordinal string ranges on PostgreSQL, SQL Server, MySQL, or Mongo.
