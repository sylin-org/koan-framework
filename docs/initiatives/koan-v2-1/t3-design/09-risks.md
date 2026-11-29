---
type: GUIDE
domain: framework
title: "T3 design contract 09 - risk register"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: synthesized design evidence; not implemented; amended by DATA-0183
---

> **Superseded in part.** This file was synthesized on 2026-11-28 before the owner's decisions of 2026-11-29.
> Where it disagrees with [DATA-0183](../../../decisions/DATA-0183-storage-overlays-columns-layout-read-only-and-schema-investigation.md),
> the ADR wins. See the [amendment list](README.md#amendments-the-contract-still-needs).

# 09 — Risk register (top 8)

Ranked by likelihood × damage. Each risk lists the mitigation each work package must apply.

## R1. The two-phase plan: a `Plan()` site is missed, so a Columns entity throws the "Koan defect" invariant

This is the most likely build-time defect, because there are 32 sites across 7 files plus 6 adapters.

| Package | Mitigation |
|---|---|
| WP2 | Migrate the 21 base sites, delete `:280`, and guard `Analytics.cs:30` (§03b §A–§C). Make `EnsureReady` async with an unchanged signature. |
| WP4 | Migrate the 9 adapter sites. Remove Npgsql `Ddl()`'s `Plan()` (static `DdlDialect`). Run the final `git grep -n "Plan()"` audit and paste its output into the PR description. |
| Verifier | `SqliteColumnsFirstVerbSpec` (every verb as the first operation). Prove it can fail by temporarily reverting one migrated site. |

## R2. Greenfield regression: the Document path changes (the "zero regressions" criterion)

| Package | Mitigation |
|---|---|
| WP2 | For Document and explicit maps:<br>- `BoundPlan` returns `Plan()` synchronously;<br>- `Parameter`/`Filter()` are the same expressions as today;<br>- the orchestrator issues `Describe`, not `DescribeCatalog`;<br>- no fact is recorded for the default Document layout (§04 §9).<br><br>F11 applies only to `TableOwnership.Framework`. Explicit maps (`Unspecified`) keep `AddColumn`, pinned by `RelationalForeignOwnershipSpec` case 6.<br><br>The projection-over-value guard fires only when a store *reports* `IsProjected=false` on an expected projected column. Today only MySQL reports it. |
| WP3 | The `ExpandStructuredBindings` change only removes bindings minted from `List<T>` members (`Capacity`, `Count`). Plan ids are unchanged, because `Identify` runs before expansion (`MappingPlanCompiler.cs:54-55`). |
| Verifier | Run every relational connector suite that CoreOnly covers (SQLite, DuckDb, Relational, Core), and note in PROGRESS that the server suites are container-lane. F11 flips a silent `ALTER ADD Json` into a refusal. `git grep` found no spec relying on the old path (both critiques), but unknown applications may; DATA-0183 records it as a deliberate behaviour change. |

## R3. `DescribeCatalog` misreports a column across six new catalog reads

The failure modes are a wrong family, a wrong `HasDefault`, or a wrong `IsGenerated`. They produce false refusals, or a wrong codec (for example an enum written as a name into an INTEGER column).

| Package | Mitigation |
|---|---|
| WP4 | SQLite and DuckDb are proven CoreOnly by raw readback (`typeof()`, exact text). The four server overrides are written but **unclaimed** until their container lanes run.<br><br>Defaults are conservative:<br>- an unknown `HasDefault` never fences writes (R14);<br>- an Unknown family refuses enums (B19) rather than guessing;<br>- SQLite's rowid alias counts as generated only with `AUTOINCREMENT`, which is EF's form. |
| WP2 | The family drives only the codec choice and is never compared by `ColumnMatches`, which honours MEMORY's "move the decision; leave the vocabulary". |

## R4. Driver binding facts are unverified for several (driver × family) pairs

| Driver | Unverified behaviour |
|---|---|
| DuckDB.NET | `DateTimeOffset` → `TIMESTAMPTZ` |
| Npgsql | jsonb→json assignment cast |
| `Microsoft.Data.SqlClient` | `DateTime` against a legacy `datetime` column at 1/300 s |
| FirebirdSql | temporal types |
| MySqlConnector | `Guid` text form |

| Package | Mitigation |
|---|---|
| WP2 | Codecs choose universal-safe physical forms where one exists: `DateOnly`→`DateTime`, `TimeOnly`→`TimeSpan`, naive-UTC `DateTime` for DateTimeOffset on timestamp columns, and explicit lower-case Guid text. |
| WP4 | `DuckDbColumnsNativeTypesSpec` settles the DuckDb DTO row before claims. If the driver refuses the type, set `TimestampTzRequiresUtc` (or add one rule flag) as §03a directs; do not guess.<br><br>The container-lane specs list each fact in §07 §3. The SQL Server `datetime` case is expected to expose a gap; record it and do not paper over it. |
| WP5 | The recipe and PROGRESS name these as container-lane facts. |

## R5. Silent wrong answers over text-encoded values in foreign tables

Examples: Guid casing written by a non-EF writer, decimal trailing zeros, DateTimeOffset offsets, enum or temporal elements inside foreign JSON.

| Package | Mitigation |
|---|---|
| WP2 | Per-binding traits (§03a §6):<br>- **refuse** filters and aggregates the store cannot honour (F1, F2, F3);<br>- **decline** sorts to the in-memory floor, so receipts stay honest and paged queries are refused by the existing `QueryReceiptValidator`;<br>- no nested JSON scalar is pushed down (`RelationalFilterSupport.NestedPaths = false`, verified);<br>- collection operators are limited to string, number, bool and Guid elements.<br><br>The one accepted assumption is Guid-text equality in the driver form. It is recorded as caveat `guid-text-form` in the binding fact and the report, not hidden. |
| WP4 | `SqliteColumnsBrownfieldSpec` seeds the EF forms with raw SQL and asserts that each refusal fires. |

## R6. Cutover verifies green while data is lost or wrongly decoded

The two causes are unmapped columns left behind, and a lossy decode that is lossy identically on both sides.

| Package | Mitigation |
|---|---|
| WP5 | Block `columns-unmapped` unless the columns are acknowledged by qualified name. Block `columns-binding` when the source binding refuses. Record the acknowledged containers and columns on both the plan and the receipt.<br><br>`ColumnsSourceCutoverSpec` asserts post-cutover values against **seed literals**, and asserts the legacy file is byte-identical. The Verifier removes the unmapped-column check once to prove the spec can fail.<br><br>DATA-0183 amends DATA-0111's mapping clause explicitly rather than letting Columns pass by naming. |
| WP3 | `IDataEntityRootAccessor.Investigate` uses the capability token. There is no catch, so an investigation failure surfaces as a planning failure, not as "no binding". |

## R7. No-compile build hazards in the edits

| Package | Hazard and mitigation |
|---|---|
| WP2 | Partial-class headers must omit the constraints (copy `RelationalRepositoryBase.Lexical.cs`). |
| WP2 | The `SqlFilterTranslator` overload must be internal and chain to the verified 4-argument constructor (`:71-77`). |
| WP2 | A cast plus `await` reads `(T)await BoundPlan(ct).ConfigureAwait(false)`. |
| WP2 | Codecs need `LogicalType` exactly equal to the binding's, or `MappingPlanCompiler.ValidateBinding` throws. |
| WP2 | `IsScalarValue` must copy `MappingPlanCompiler.IsScalar` verbatim. |
| WP1 | DIMs need bodies. `RelationalColumnState` gains init properties only. Report records are non-positional. |
| WP3 | The new read conversions go before the `IConvertible` fallback. Do not add `init` properties to `MappingDescriptor`, because `:283` drops them. |
| All | No `MetadataToken`, `dynamic`, `MakeGenericType` or new `Expression.Compile` (aot-lint leg F). The ApiCompat gate is **off** (MEMORY 2026-08-22, Epic §0.3 is wrong), so every reviewer checks the additive rule by eye against §02. |

## R8. Scope capture and governance surprises

There are three:
- (a) A source-level `Layout=Columns` captures framework entities routed to that source (the Jobs ledger, outbox). They have no table, so they are refused B1.
- (b) STDIO MCP agents cannot call `koan_schema_investigate`.
- (c) Studio performs store I/O for the first time.

| Package | Mitigation |
|---|---|
| WP2 | The B1 text names the cause and the fix: route the framework entity elsewhere, or prefer `[StorageLayout]` per entity. `RelationalModule.Report` adds a note per source with `Layout` set. |
| WP5 | The recipe recommends the attribute plus `StorageLifecycle=External` for adoption, and the source key for cutover targets and dedicated legacy sources. DATA-0183 states that STDIO and anonymous callers are refused by `OpsGate` law, with the remedy (Studio in Development, or authenticated HTTP MCP with `@ops:schema`). It also states that the Studio action is Development-only, catalog-only, `no-store`, and never reads rows. |

## Also tracked (below the top 8)

| Risk | Where it is handled |
|---|---|
| A repository-cache eviction costs one catalog read | Acceptable. |
| A catalog change after bind (a column dropped) surfaces as a loud SQL error until restart | DATA-0183 states it; a re-bind on readiness invalidation is deferred. |
| `[Classified]` on a Columns column writes ciphertext into a column other applications read | Recorded as caveat `classified-foreign-readers`; Cutover still blocks `stored-transform`. |
| SQLite `json_each` correlation over a bare TEXT column is unproven for this shape | `SqliteColumnsFilterConvergenceSpec` fact A is the proof. A failure there is a WP2 translator fix, never a spec change. |
| A Managed legacy source receives the DATA-0148 marker table | Documented; the recipe mandates External. |
