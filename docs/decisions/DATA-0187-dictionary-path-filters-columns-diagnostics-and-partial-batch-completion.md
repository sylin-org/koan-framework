---
id: DATA-0187
slug: dictionary-path-filters-columns-diagnostics-and-partial-batch-completion
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-02
last_updated: 2026-12-02
framework_version: v2.2.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: accepted decision record for Koan v2.2 Track V4 (WP-V4a and the data half of WP-V4b; Frontier dogfood #13, #36, #37, #39, #45), recorded retroactively; anchors verified by reading commit 542343ec3 and the tree at c7a7972f2
title: Filter dictionary (metabag) members by path, sharpen Columns investigation, let Columns entities ignore an ambient partition, and complete every row of a lifecycle UpsertMany
related:
  - DATA-0100
  - DATA-0139
  - DATA-0181
  - DATA-0183
  - DATA-0185
  - JOBS-0012
---

# DATA-0187: Filter dictionary (metabag) members by path, sharpen Columns investigation, let Columns entities ignore an ambient partition, and complete every row of a lifecycle UpsertMany

> **Status: accepted on 2026-12-02** for Koan v2.2 Track V4 (`WP-V4a` and the data half of `WP-V4b`),
> resolving Frontier dogfood items `#13`, `#36`, `#37`, `#39`, and `#45`.
> Recorded retroactively: the code shipped in commit `542343ec3` without a decision record.

## Context

Applications that keep open-ended attributes on an Entity, and applications that bind brownfield tables
with `StorageLayout.Columns` (DATA-0183), met five sharp edges in Koan v2.1:

1. **No way to filter a metabag (`#13`).** An Entity with `Dictionary<string, string> Meta` or
   `Dictionary<string, double> Specs` could not be filtered on one key. `FieldPathResolver` resolved
   only reflected CLR members, so `Meta.tier` threw `InvalidFilterFieldException`, and the LINQ lift
   turned `e => e.Meta["tier"] == "gold"` into an opaque `ClrFilter`. The relational adapters also
   declared `NestedPaths = false`, so even a resolvable nested path was evaluated on the in-memory floor.
2. **Hidden composite-key finding (`#36`).** On a table with a composite primary key, `Schema.Investigate`
   reported `koan.data.columns.composite-key` and stopped there; it never said that the Entity's own key
   resolved to a column outside the primary key.
3. **Misleading read-only finding (`#45`).** A `column-unmapped` Info finding for a `NOT NULL` column
   without a default said "inserts are refused" even when the Entity was read-only and could never insert.
4. **Columns entities unusable inside a tenant partition (`#37`).** A `Columns` Entity binds one existing
   table, so any ambient `EntityContext.Current?.Partition` refused the operation with
   `koan.data.columns.partition-unsupported`. A shared reference table (countries, plans, currencies) read
   from inside `EntityContext.Partition("tenant-1")` failed for no business reason.
5. **One failing post-upsert hook stranded the rest of a batch (`#39`).** In a lifecycle-enabled
   `UpsertMany`, `EntityInterceptorPipeline` awaited `Lifecycle.CompleteUpsert` row by row. The first
   throwing `AfterUpsert` hook aborted the loop, so later rows were persisted but never completed: their
   embedding enqueue (and any other after-upsert work) and change notifications never ran.

## Decision

### 1. Dictionary-path filters (`#13`)

- **Path grammar.** `FieldPathResolver.Resolve` treats a segment after the first as a dictionary key when
  the current type is a string-keyed dictionary: `IDictionary<string, T>`, `IReadOnlyDictionary<string, T>`,
  non-generic `IDictionary`, `JsonObject`, `JsonNode`, `JsonElement`, or `DataObject`, or a type with a
  one-`string`-parameter indexer. Below an untyped value (`object`, `JsonElement`, `JsonNode`, `JsonObject`,
  `DataObject`) further segments keep resolving as keys, so `Attrs.size.width` works over nested JSON.
  Keys are matched case-sensitively and recorded verbatim in `ResolvedField.CanonicalPath`; reflected
  members keep their declared spelling. The first segment must still be a CLR member.
- **New contract surface.**

  ```csharp
  // Koan.Data.Abstractions.Filtering.Filter
  public static Filter Path(string dottedPath, FilterOperator op, object? value);
  public static Filter PathEq(string dottedPath, object? value);

  // Koan.Data.Abstractions.Filtering.ResolvedField
  public IReadOnlyList<bool>? DynamicSegments { get; init; }   // null when every segment is a CLR member
  ```

  `Filter.Path` splits on `.`, trims and drops empty segments, passes a `FilterValue` through, maps
  `null` with `Exists` to `FilterValue.Absent`, and turns an enumerable value into a set for `In`, `Nin`,
  `HasAny`, `HasAll`, and `HasNone`.
- **LINQ lift.** `LinqFilterCompiler` lowers a string-literal (or closed-over, parameter-free) indexer
  access into a path segment, through either `get_Item` or the type's default indexer. A bare boolean
  indexer or member (`e => e.Flags["beta"]`) becomes `Eq true`. Reading a dictionary's own CLR members
  (`.Count`, `.Keys`, `.Values`) is not a key lookup and stays a `ClrFilter`, as does `ContainsKey`.
- **The JSON filter DSL gets the same paths for free.** `JsonFilterParser` already split property names
  on `.`, so `{"Meta.tier":"gold"}` now resolves instead of failing.
- **In-memory oracle.** `ResolvedField.GetValue` walks a compiled segment reader. `InMemoryFilterEvaluator`
  unwraps `JsonElement` and `JsonValue` leaves to CLR values (JSON numbers become `long` or `double`),
  compares mismatched numeric CLR types numerically, and answers `false` (not an exception) for an ordered
  comparison between an untyped leaf and a value of an unrelated type.
- **Per-adapter pushdown truth.**

  | Adapter | Dictionary path | How |
  |---|---|---|
  | InMemory, Json | evaluated natively | the in-memory oracle above |
  | SQLite, DuckDB, PostgreSQL, CockroachDB, MySQL, SQL Server (`Document` layout) | pushed down | `RelationalFilterSupport.Default` now declares `NestedPaths = true`. `SqlFilterTranslator` first asks the mapping plan for the path; when the plan has no binding for a dynamic path it reads the key through the canonical root `Object` binding (`IRelationalMappingDialect.Read` plus `DocumentOperand`), and encodes the comparand with the dialect's `DocumentComparand`. Only SQLite is proven by a spec. |
  | Relational `StorageLayout.Columns` | not pushed | `RelationalRepositoryBase` wraps `Describe` and clears `NestedPaths` for a `Columns` Entity, so the shared `FilterSplitter` leaves every multi-segment path residual. |
  | Firebird | not pushed | keeps its own `ScalarOnlyFilterSupport` (`NestedPaths = false`). |
  | MongoDB | pushed down | `MongoEntityPlan` keeps dynamic segments verbatim (no stored-name transform); with an explicit map it maps the CLR prefix and appends the keys. |

### 2. Sharper `Columns` investigation (`#36`, `#45`)

- `RelationalColumnsMapping` now refuses `koan.data.columns.key-not-primary` whenever the key's resolved
  column is outside the primary key, single or composite, so a composite table reports both
  `composite-key` and `key-not-primary`.
- `RelationalColumnsRequest` carries `ReadOnly` (the Entity's effective storage policy, DATA-0183). For a
  read-only Entity the `column-unmapped` finding for a required column without a default says only
  "updates preserve it".

### 3. `[Storage(IgnoreAmbientPartition = true)]` (`#37`)

```csharp
public sealed class StorageAttribute : Attribute
{
    public bool IgnoreAmbientPartition { get; set; }   // new; default false
}

[Storage(Name = "countries", Layout = StorageLayout.Columns, ReadOnly = true, IgnoreAmbientPartition = true)]
public class Country : Entity { public string Name { get; set; } = ""; }

using (EntityContext.Partition("tenant-1"))
{
    var de = await Country.Get("DE");   // reads the one shared table instead of refusing
}
```

On the relational repository, an Entity that opts in skips the `partition-unsupported` refusal and binds
its plan and runs `Schema.Investigate` with the ambient partition cleared. Without the opt-in the DATA-0183
refusal is unchanged; a caller can also clear the partition for one block with `EntityContext.Partition("")`
(DATA-0185).

### 4. Every row of a lifecycle `UpsertMany` completes (`#39`)

In the lifecycle branch of `EntityInterceptorPipeline.UpsertMany`, `Lifecycle.CompleteUpsert` runs for
every persisted row. An exception is collected rather than thrown (cancellation of the caller's token
still stops the loop), change notifications run for every row, and then the collected failure is thrown:
the original exception when there is one, an `AggregateException` when there are several. The rows were
already persisted before completion began; that is unchanged.

## Consequences

- **Positive:** Metabag and JSON-bag filtering reads as business (`Filter.PathEq("Meta.tier", "gold")`,
  `Node.Where(n => n.Meta["tier"] == "gold")`, `?filter={"Meta.tier":"gold"}`) and runs in the store on
  SQLite and the other document-layout relational adapters, with the in-memory oracle as the reference.
- **Positive:** Brownfield investigation stops hiding findings, and read-only Entities stop receiving
  insert advice they cannot act on.
- **Positive:** Shared reference tables work inside tenant partitions with one declared opt-in.
- **Positive:** A single bad `AfterUpsert` hook no longer silently drops embedding work for the rest of
  the batch (proven in `EmbeddingWorkerDecouplingSpec`).
- **Changed behavior:** declaring `NestedPaths = true` on the shared relational default also pushes
  ordinary nested CLR paths (`Address.City`) to SQL on SQLite, DuckDB, PostgreSQL, CockroachDB, MySQL,
  and SQL Server, where they used to run on the in-memory floor. A path the mapping plan cannot bind and
  that has no dynamic segment now throws from the translator instead of falling back.
- **Changed behavior:** a lifecycle `UpsertMany` with two or more failing completions throws
  `AggregateException`; callers that caught only the hook's own exception type must also handle it.
- **Neutral:** All new members are additive. `ResolvedField.Members` lists only reflected members, so
  dynamic segments do not change `[IgnoreStorage]` / `[NotMapped]` residual routing.

## Evidence

- `tests/Suites/Data/Connector.Sqlite/Koan.Data.Connector.Sqlite.Tests/Specs/DictionaryPathFilterAndColumnsInvestigateSpec.cs`
  - `Filter.Path`, `Filter.PathEq`, and a LINQ indexer push down on SQLite (`PushdownGuard.NothingFallsBack`)
    and agree with `InMemoryFilterEvaluator`;
  - a composite-key table reports `composite-key` and `key-not-primary`; a read-only Entity's
    `column-unmapped` detail omits "inserts are refused";
  - `IgnoreAmbientPartition = true` reads and investigates inside `EntityContext.Partition("tenant-1")`
    while a sibling Entity without the opt-in still refuses `partition-unsupported`.
- `tests/Suites/Data/AI/Koan.Data.AI.Tests/EmbeddingWorkerDecouplingSpec.cs`
  (`UpsertMany_post_upsert_hook_failure_still_enqueues_embed_jobs_for_remaining_entities`).

## Known limits and follow-ups

- **A dictionary key could leave its SQL literal (High; found while recording this ADR, fixed the same day).**
  Dictionary keys are caller-supplied strings, and `JsonFilterParser` hands HTTP `?filter=` property names
  straight to `FieldPathResolver`. As V4 shipped, SQLite, DuckDB, SQL Server and PostgreSQL each inlined the
  JSON path into a SQL string literal with their own escaping, and none doubled `'`: a key such as
  `tier') OR 1=1 --` reached the SQLite parser. Before V4 a segment was always a CLR identifier, so this was
  unreachable.

  The escaping now has one owner, `RelationalJsonPath` in `Koan.Data.Relational`. Two escapings always apply, in
  order: the segment for the path grammar (`Text`), then the finished path for the SQL literal that carries it
  (`SqlLiteral`; `Literal` does both). The five dialects keep only what genuinely differs, each as one argument
  or one small function: MySQL reads a backslash inside a literal as an escape (`backslashEscapes`); SQL Server
  matches a path label against the raw text of the stored member name, without decoding `\u0027`-style escapes
  on either side, so its label is the name exactly as the document serializer spelled it (`storedSpelling`,
  `RelationalStructuredValueCodec.StoredMemberName`); PostgreSQL addresses a path as a text array and quotes any
  element that is not a plain identifier (`NpgsqlDialect.EscapePath`). A path of plain identifiers renders
  byte-for-byte as before, so index and generated-column expressions in existing databases keep their spelling.

  `DictionaryKeyConvergence` in the adapter test kit runs fifteen keys (quotes, a doubled-quote injection string,
  backslashes including a trailing one, comma, braces, brackets, `\$`, `;`, `%`, the word `NULL`, non-ASCII)
  against SQLite, DuckDB, PostgreSQL, SQL Server and MySQL, asserting each addresses exactly its own row, agrees
  with `InMemoryFilterEvaluator`, and is executed by the store. Before the fix it failed on four of the five;
  SQL Server needed the stored-spelling rule on top of the escaping, which only the oracle revealed.

  What remains: `SqlFilterTranslator.RefuseControlCharacters` refuses a key holding a control character
  (`NotSupportedException`), because a NUL can end the statement text a driver hands its store and no escaping
  changes that; CockroachDB shares the PostgreSQL dialect but has no run of the oracle; and MongoDB's
  dictionary-path pushdown has no equivalent oracle for keys holding `.` or a leading `\$`.
- **Keys containing `.`.** `Filter.Path` cannot express such a key. A LINQ indexer can (`e.Meta["a.b"]`),
  but `FieldPathResolver` caches by the `.`-joined path, so `Meta["a.b"]` and `Meta.a.b` share one cache
  entry and whichever resolves first wins (Low).
- **Cache churn.** The resolver keeps 256 resolved paths per Entity type; arbitrary caller keys can push
  hot paths out (Low).
- **Proof is SQLite-only.** DuckDB, PostgreSQL, CockroachDB, MySQL, SQL Server, MongoDB, CouchDB,
  Couchbase, DynamoDB, and Redis have no dictionary-path spec. Untyped values
  (`Dictionary<string, object>`, `JsonObject`) compare as the dialect's document operand for `object`,
  whose ordering semantics differ by store.
- **`IgnoreAmbientPartition` cannot tell ambient from explicit.** The repository sees only
  `EntityContext.Current?.Partition`, so `Country.Get(id, "tenant-9")` or `InPartition("tenant-9")` is also
  routed silently to the shared table rather than refused (Medium). The flag acts only on the relational
  repository: on a `Columns` Entity, and on an explicit DATA-0110 map, where it also skips the
  pinned-container refusal. On a `Document` Entity it does nothing. Writes and removes inside an ambient
  partition with the opt-in have no spec. It is read by runtime reflection in the repository constructor
  rather than through `EntityShape`.
- **Corrective text names an API that does not exist.** `key-not-primary` and `composite-key` advise
  "Declare an explicit map with CompositeKey(...)" (`RelationalColumnsMapping.cs:503`, `:744`); the explicit
  map spells it `.Key(...).Parts(...)` (`EntityMapBindingBuilder.Parts`) (Low).
- **`Columns` plus a dictionary path** is residual by declaration; no V4 spec exercises it.
