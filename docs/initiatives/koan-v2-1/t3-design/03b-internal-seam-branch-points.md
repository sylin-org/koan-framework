---
type: GUIDE
domain: framework
title: "T3 design contract 03b - internal seam: branch points"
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

# 03b — Internal seam: exact branch points in existing members

**Branch predicates:**
- A plan is a Columns plan when `plan.Columns is not null` (internal; spine only).
- A repository is Columns when `_layout.Layout == RelationalLayout.Columns`.
- Adapters never see `plan.Columns`. They use the protected helpers from §02 §4.2.

## A. The 32 `Plan()` call sites (mechanical migration)

**Rule:** replace `Plan()` with `await BoundPlan(ct).ConfigureAwait(false)`.
- A cast keeps its form: `(NpgsqlEntityPlan<TEntity, TKey>)await BoundPlan(ct).ConfigureAwait(false)`, which is valid C#.
- Each `Ready(plan, ct)` call stays where it is.

| File | Lines (HEAD e00856c11) | Owner WP |
|---|---|---|
| `src/Koan.Data.Relational/Execution/RelationalRepositoryBase.cs` | 92 (`EnsureReady` becomes `async Task`), 96, 107, 125, 144, 160, 184, 194, 219, 242, 254, 280 (see §B) | WP2 |
| `.../RelationalRepositoryBase.Queries.cs` | 16, 25, 44, 73, 102 | WP2 |
| `.../RelationalRepositoryBase.Aggregates.cs` | 31 | WP2 |
| `.../RelationalRepositoryBase.Batch.cs` | 66 (`repository.BoundPlan(ct)`) | WP2 |
| `.../RelationalRepositoryBase.Lexical.cs` | 35, 76, 106 | WP2 |
| `.../RelationalRepositoryBase.Analytics.cs` | 30 stays `Plan()`, guarded first (§C) | WP2 |
| `src/Connectors/Data/Sqlite/Runtime/SqliteRepository.cs` | 64, 80 | WP4 |
| `src/Connectors/Data/DuckDb/Runtime/DuckDbRepository.cs` | 59 | WP4 |
| `src/Connectors/Data/MySql/Runtime/MySqlRepository.cs` | 245 | WP4 |
| `src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs` | 151 | WP4 |
| `src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs` | 204 | WP4 |
| `src/Koan.Data.Relational.Npgsql/NpgsqlRepository.cs` | 191, 232; and **355**, which becomes a static dialect (§E) | WP4 |

After the migration, `git grep -n "Plan()" -- 'src/Koan.Data.Relational*' 'src/Connectors/Data'` must show only:
- the `Plan()` declaration;
- the `BoundPlan` body;
- `Analytics.cs:30` (guarded).

WP4's last step is this grep.

## B. `RelationalRepositoryBase.ExecuteAsync` (`:277-304`)

1. Delete `var plan = Plan();` at `:280`.
2. Change the `SchemaValidate` case to `var plan = await BoundPlan(ct).ConfigureAwait(false); await Ready(plan, ct)...`. Its body is otherwise unchanged.
3. Add a new case **first** in the switch:

```csharp
case DataInstructions.SchemaInvestigate:
    SourcePlan.Demand(DataOperationEffect.Read, "schema investigation");
    return (TResult)(object)await RelationalSchemaInvestigator.Investigate(this, ct).ConfigureAwait(false);
```

`RelationalSchemaInvestigator` is internal and needs base internals. Implement it as an `internal` method group on
the base in a new partial file `RelationalRepositoryBase.Schema.cs` (§05), not as a separate class reaching into
protected members.

## C. Analytics (`RelationalRepositoryBase.Analytics.cs:20-30`)

At the top of the 5-argument `TryCompose`, before `var plan = Plan();`:

```csharp
if (_layout.Layout == RelationalLayout.Columns)
{
    corrective = $"{SchemaInvestigationCodes.AnalyticsUnsupported}: analytics composition over '{typeof(TEntity).Name}' " +
        "is not available on the Columns layout in this release. Use Query/Count/Sum/Avg/Min/Max, or route the entity to a Document source.";
    return false;
}
```

This is deterministic: it does not depend on whether the binding has happened yet.

## D. Writes

1. **`ConditionalReplaceAsync`** (`:213-237`). Extract its body after `Ready`/`Demand` into:

   ```csharp
   private async Task<int> ReplaceCore(RelationalSession session, RelationalEntityPlan<TEntity,TKey> plan, TEntity model, Filter? guard, CancellationToken ct)
   ```

   - With `guard: null`, the `AND (condition)` suffix is omitted.
   - The public method keeps its behaviour: `== 1`.

2. **`UpdateInPlace`** = `ReplaceCore(session, plan, model, guard: null, ct)`. On `0` rows, throw the F-refusal chosen by the route (§04 W2/W3).

3. **Save routing** (internal):

   ```csharp
   private enum SaveRoute { Upsert, UpdateInPlace }
   private SaveRoute RouteOf(RelationalEntityPlan<TEntity,TKey> plan, TEntity model)
   ```

   - `plan.Columns is null` → `Upsert`.
   - Let `isDefault = EqualityComparer<TKey>.Default.Equals(model.Id, default!) || (model.Id is string s && s.Length == 0)`.
   - If `Columns.KeyGenerated`:
     - `isDefault` → if `InsertsRefused`, throw W3; else `Upsert` (the adapter's generated insert with RETURNING/OUTPUT/LAST_INSERT_ID, unchanged);
     - otherwise → `UpdateInPlace`.
   - If not `KeyGenerated`:
     - `isDefault && Columns.KeyIntegral` → throw W1;
     - `InsertsRefused` → `UpdateInPlace`;
     - otherwise → `Upsert`.

   `SaveUpdatesInPlace(plan, model)` is `RouteOf(plan, model) == SaveRoute.UpdateInPlace`. Throws propagate.

4. **`Upsert`** (`:122-131`): `await (SaveUpdatesInPlace(plan, model) ? UpdateInPlace(session, plan, model, ct) : UpsertCore(session, plan, model, ct))`.

5. **`UpsertMany`** (`:139-153`): when `plan.Columns is { } c && (c.KeyGenerated || c.InsertsRefused)`, call per model (inside the existing transaction, using `work`) the same choice as `Upsert`. Otherwise call the existing `UpsertManyCore`.

6. **`Batch.cs`**: every queued upsert uses the same routing call: a `SaveOne(session, plan, model, ct)` private helper on the base, invoked through `repository.`.

7. **`GuardForeignInsert(plan, model)`**: no-op when `plan.Columns is null`. Otherwise:
   - if `KeyGenerated && !isDefault`, throw W4;
   - if `InsertsRefused`, throw W3;
   - if `!KeyGenerated && isDefault && KeyIntegral`, throw W1.

8. **Adapter `Insert` overrides** call `GuardForeignInsert(plan, model)` immediately after obtaining `plan` (WP4). These are Sqlite `:61`, DuckDb `:56`, MySql `:242`, SqlServer `:148`, Firebird `:201` and Npgsql `:188`.

9. **Adapter `UpsertWithOutcome`** (Sqlite `:77`, Npgsql `:229`): immediately after `Ready`/`Demand`:

   ```csharp
   if (SaveUpdatesInPlace(plan, model))
   {
       await using var s = await OpenSession(ct).ConfigureAwait(false);
       await UpdateInPlace(s, plan, model, ct).ConfigureAwait(false);
       return new(model.Id, MutationOutcome.Updated, model, DataCommitOutcome.Committed);
   }
   ```

10. **`RemoveAll(RemoveStrategy.Fast)`** (`:196`): before `Demand`, if `plan.Columns is not null`, throw W5. `Safe` is unchanged: `COUNT` plus `DELETE FROM`.

11. **`RelationalEntityPlan.Parameter`** (`:182-185`): `Object` → unchanged. Scalar → `Columns is null ? EncodeScalar(value.Value) : value.Value`.

12. **`RelationalEntityPlan.Filter()`**: when `Columns is null`, unchanged. Otherwise:

    ```csharp
    new SqlFilterTranslator(Dialect, Mapping, ManagedPath, static v => v, Columns.Refusal)
    ```

    `Columns.Refusal` is a method on `RelationalColumnsBinding`, `string? Refusal(MappingBindingPlan b, FilterOperator op)`, that looks up `Traits[b.Id]`. It returns:
    - for `Eq/Ne/In/Nin` without Eq: F1 text;
    - for `Gt/Gte/Lt/Lte` without Rg: F1 text;
    - for `StartsWith/EndsWith/Contains` on a non-Text family: F1 text;
    - for collection operators without CollectionQueryable: F2 text;
    - for `Exists`: always null.

13. **`SqlFilterTranslator.VisitField`** (`:154-188`): after `mapped = use.Bindings.Single();`, add
    `if (_refusal?.Invoke(mapped, f.Operator) is { } refusal) throw new NotSupportedException(refusal);`.
    This is verified: `FieldFilter(FieldPath Field, FilterOperator Operator, FilterValue Value, bool IgnoreCase)` is declared at `Filter.cs:157`.

14. **Managed guard paths** (`ManagedPath`/`ManagedRoot`, `RelationalEntityPlan.cs :217-229`; `BuildManagedGuard`; SQLite `:464-477`; MySql `UpsertScoped`; SqlServer `:241`; DuckDb `:418`): no change. They are unreachable, because R2 refuses managed fields before a Columns plan exists.

## E. Npgsql `Ddl()` re-entrancy (`NpgsqlRepository.cs:353-358`)

Replace `(NpgsqlDialect)Plan().Dialect` with a static field:

```csharp
private static readonly NpgsqlDialect DdlDialect = new();
```

This is verified safe: `NpgsqlEntityPlan` constructs `new NpgsqlDialect()` with no arguments (`Runtime/NpgsqlEntityPlan.cs:19`), so the dialect is stateless. This removes the only path from `ValidateSchema`/`Provision`/`HasLexicalIndexCore`/`DescribeCatalog` back into `Plan()`.

## F. Queries (`RelationalRepositoryBase.Queries.cs`)

1. **`Order`** (`:180-212`): inside the scalar branch, after resolving `binding`, add
   `if (plan.Columns?.Traits.TryGetValue(binding.Id, out var t) == true && !t.Orderable) continue;`.
   - The term is not handled.
   - The framework sorter finishes it.
   - `SortHandled=false`, and a paged query over it is refused by the existing `QueryReceiptValidator`. That is the honest-receipt law.
2. **The collection branch** (`RelationalCollectionOrder.Term`) is unchanged. It returns `null` with no root Object (`:47-49`), so it goes to the floor. The non-root branch is deferred (§01).
3. **`TryBuildProjection`** (`RelationalEntityPlan`): unchanged. Non-nested bindings project the column.
4. **`EnsureOrderForPage` and the keyset**: unchanged. The identity is a plain catalog column.

## G. Aggregates (`RelationalRepositoryBase.Aggregates.cs:31-36`)

After `binding` is resolved:
- if `kind is Sum or Average` and `!traits.Aggregable`, throw `NotSupportedException` (F3);
- if `kind is Min or Max` and `!traits.Orderable`, throw `NotSupportedException` (F3).

`ConvertAggregateScalar` is unchanged.

## H. Orchestrator (`RelationalSchemaOrchestrator.cs`)

**`Plan(mapping, features, policy)`** (`:24-132`): when `policy.TableOwnership == Foreign`:
- Every non-primary index adds `IndexNotBuilt:{name}` to `unproved`.
- A Required index adds to `refused`: "Index '{name}' is required and Koan does not build indexes on a table it does not own (Columns layout, DATA-0183). Build it in the database, or drop Required." R2 refuses this earlier anyway; the orchestrator keeps it as a defence.

**`ValidateAsync`** (`:134-215`):
1. Replace `ddl.Describe(plan.Table, ct)` at `:157` with

   ```csharp
   policy.TableOwnership == RelationalTableOwnership.Foreign
       ? ddl.DescribeCatalog(plan.Table, ct)
       : ddl.Describe(plan.Table, ct)
   ```

   Framework and Unspecified plans issue exactly today's call.
2. In the per-column loop (`:165-187`), when Foreign: an absent column is an Absent finding with `Corrective: true` and the Detail "Column {name} is missing from a table Koan does not own; Koan will not add it. Restore the column or re-bind (the next operation re-reads the catalog after a restart)." **Skip `Matches` entirely** (no `ColumnMatches`, no IsGenerated/IsProjected comparison), because R11 already judged compatibility.
3. **F11** (Framework only; new block after `:163`): let `root` be the binding with `Shape == Object && LogicalPath.IsRoot`. If `policy.TableOwnership == Framework`, `shape is not null`, and `!shape.Columns.ContainsKey(root.PhysicalPath.Name)`, add a finding:

   ```csharp
   new RelationalSchemaFinding(root.PhysicalPath.Name, RelationalSchemaFindingKind.Drift, F11-text, Corrective: true)
   { Code = SchemaInvestigationCodes.ForeignTable }
   ```

   Then `continue` the column loop, so it does not also add the Absent finding for the root.
   - Because it is a corrective **Drift**, `EnsureCreatedAsync :229-238` throws before `AddColumn :257-268`. No change is needed in `EnsureCreatedAsync`.
   - Unspecified (explicit maps) is untouched. `RelationalOwnershipSpec`'s add-column cases keep passing.
4. **Projection-over-value guard** (any ownership; MySQL is the only store that reports `IsProjected`): when `expected.IsProjected && actual is { IsProjected: false }`, add a Drift finding with `Corrective: true` and `Code = SchemaInvestigationCodes.ProjectionOverValue`. Its Detail: "Column {name} holds its own values (it is not computed); Koan will not replace it with a projection. Rename the column or map it explicitly." This happens before `Matches`. It stops `RebuildProjection` (`:277-281`) from destroying a value-holding legacy column.
5. When Foreign, the lexical check (`:206-212`) is skipped. Lexical is refused at bind.

**`EnsureCreatedAsync`** (`:217-301`): change only `IsDdlAllowed(policy)` (`:475-479`). It gains `&& policy.TableOwnership != RelationalTableOwnership.Foreign` as the **first** conjunct. `EnsureDdlAllowed` (`:458-473`) gains a first branch:

```csharp
policy.TableOwnership == Foreign
    ? "The Columns layout binds a table Koan does not own; Koan never creates or alters it (DATA-0183)."
    : <existing chain>
```

**Consequences:**
- For Foreign there is no Create, no AddColumn, no RebuildProjection, no CreateIndex and no CreateLexicalIndex, under any lifecycle, DDL policy or environment.
- An absent table never reaches here: R1 refuses it at bind.

**Matching modes:**
- `Relaxed` keeps Warnings as Warnings.
- `Strict` promotes the binding's `nullable-mismatch`, `column-unmapped` and `column-default-unknown` to refusals at bind (R14, R15 consult `SchemaPolicy.Matching`). Pass `Matching` in `RelationalColumnsRequest`.

## I. Readiness

**No change** to `Ready` (`:338-354`) or `DataSourceReadinessCoordinator`.
- Managed+ReadWrite still calls `Provision`, which now does no DDL for Foreign.
- Every other route calls `ValidateShape`.
- The target key is `plan.Target`, the bound plan's.

SQLite's and DuckDb's `Validate` overrides (`SqliteRepository.cs:189`, `DuckDbRepository.cs:151`) reach the orchestrator through `Schema.ValidateAsync(..., SchemaPolicy, ...)`, so they inherit Foreign semantics with no edit.

## J. Lexical, TTL and indexes on Columns

All are refused at bind (R2). The lexical entry points (`Lexical.cs`) obtain their plan through `BoundPlan` and therefore throw the bind refusal. No lexical DDL path is reachable.

## K. Adapter overrides that touch the document column: the effect under Columns

There is no structured root, and no nested write paths; JSON-value members are whole-column Object bindings.

| Adapter | Effect under Columns | Edit needed |
|---|---|---|
| **SQLite** | `BuildUpdateSet :277` `json(@)` runs only for JSON-value columns (valid: TEXT holding JSON). The `json_set` branch `:280-287`, the `PrepareInsert` `NestedRoot` branch, the managed guard `:464-477`, and `json_set` in `ConflictAssignments` are dead. `ValidateDeclaredMapping` runs only for explicit maps. | Only §A, §D8/9 and the overrides in §L |
| **DuckDb** | `json($)` runs only for JSON-value columns. `json_merge_patch` and the managed guard `:418` are dead. `NormalizeParameter` enum→name is bypassed for Integer enums (the codec already produced a long) and is used unchanged for Text enums. | — |
| **Npgsql** | `BuildInsert :392-402` `CAST(@ AS jsonb)` runs for Object (Json-family) columns. Into a `json` column, the jsonb→json assignment cast applies (**UNVERIFIED**, container lane). Text JSON goes to `json-text` Scalar, because `JsonTextColumnsQueryable` is false. `jsonb_set :451-457` and `ManagedPath` are dead. `Project` casts Object columns `::text`. | — |
| **MySql** | `JSON_SET :305-312`, `UpsertScoped` and `NestedRoot` are dead. `GuardDeletesWithManagedScope` yields an empty guard (no managed scope). | — |
| **SqlServer** | `JSON_MODIFY :284-295` is dead. The managed guard in `UpsertCore :241` is empty. `SqlServerDateTime.Exact` (`NormalizeParameter :430`) keeps `datetime2` fidelity. A legacy `datetime` column comparison is a container-lane risk (§09). | — |
| **Firebird** | `FirebirdEntityPlan.ShadowColumns` (`:44-67`) come from Derived 1-segment nested scalars plus managed fields. Both are empty: managed fields are refused, and JSON members take `json-text` Scalar (`JsonTextColumnsQueryable` false; `SupportsJsonFunctions` false), so `ExpandStructuredBindings` mints nothing. So `Provision`/`ValidateSchema` pass empty shadows, and `BuildUpdateSet :272-276` and the shadow values are dead. **The outlier is honoured, not flattened.** | — |

## L. Per-adapter overrides (WP4)

| Adapter | `DescribeCatalog(plan, ct)` override | `JsonTextColumnsQueryable` | `ForeignValues` | Capability |
|---|---|---|---|---|
| Sqlite | `using var turn = await EnterTransactionTurn(ct); await using var ddl = Ddl(plan); return await ddl.DescribeCatalog(CatalogTable(plan), ct);` | `true` | `SqliteDialect`: `DriverWritesTextScalars = true` | add `DataCaps.Schema.Investigation` in `SqliteFeatures.Describe` |
| DuckDb | same shape, using its `Ddl(plan)` (`:288`) | `true` | default (subject to the UNVERIFIED DTO row in §03a) | `DuckDbFeatures.Describe` |
| Npgsql | open a session as `ValidateSchema` does (`:333-341`); `Ddl(conn, tx).DescribeCatalog(CatalogTable(plan), ct)` | `false` | `NpgsqlDialect`: `TimestampTzRequiresUtc = true` | `NpgsqlFeatures` / the Describe at `:82` |
| MySql | the shape of its validate path (`:170-179`) with `new MySqlDdlExecutor(conn, mysqlPlan.Dialect, tx, plan.Mapping)` | `true` | default | `MySqlFeatures` |
| SqlServer | its validate path (`:307-333`) with `new SqlServerDdlExecutor(connection, (SqlServerDialect)plan.Dialect)` | `true` | default | `SqlServerFeatures` |
| Firebird | its validate path | `false` | default | `FirebirdFeatures` |

The `IRelationalDdlExecutor.DescribeCatalog` override SQL per executor is in §L.1.

### L.1 Executor `DescribeCatalog` overrides

Each override returns the same `RelationalTableShape` contract:
- keys in the **stored spelling**;
- `Identity` = the PK in store order;
- every state non-null with `Nullable`, `IsGenerated`, `IsProjected`, `NativeType`, `Family` and `HasDefault`;
- `ClrType = null`, so the vocabulary never feeds `ColumnMatches`.

Each one uses the same connection, transaction and non-creating rules as that executor's `Describe`.

| Executor | Catalog read | Families | IsGenerated / IsProjected |
|---|---|---|---|
| `SqliteDdlExecutor` | `PRAGMA table_xinfo(<quoted>)` (cid, name, type, notnull, dflt_value, pk, hidden) plus `SELECT sql FROM sqlite_master WHERE type='table' AND name=$n` | declared type upper-cased: contains `INT`→Integer; `BOOL`→Boolean; `CHAR`/`CLOB`/`TEXT`/`GUID`/`UUID`/`DATE`/`TIME`/`JSON`→Text; `BLOB`→Binary; `REAL`/`FLOA`/`DOUB`→Real; `DEC`/`NUMERIC`/`MONEY`→Decimal; empty→Unknown; other→Decimal (SQLite NUMERIC affinity) | `IsGenerated = pk==1 && single-column PK && type=="INTEGER" (OrdinalIgnoreCase) && sql contains "AUTOINCREMENT" (OrdinalIgnoreCase)`; `IsProjected = hidden is 2 or 3`. `HasDefault = dflt_value is not DBNull`. `Nullable = notnull==0 && pk==0`. Rows with `hidden == 1` (virtual-table hidden) are skipped. |
| `DuckDbDdlExecutor` | `information_schema.columns` (`column_name, data_type, is_nullable, column_default`) for `table_schema='main'`, plus the PK from `duckdb_constraints()` where `constraint_type='PRIMARY KEY'` | VARCHAR/TEXT→Text; *INT*/HUGEINT/U*→Integer; DOUBLE/FLOAT/REAL→Real; DECIMAL*→Decimal; BOOLEAN→Boolean; BLOB→Binary; UUID→Uuid; DATE→Date; TIME→Time; TIMESTAMP→Timestamp; `TIMESTAMP WITH TIME ZONE`→TimestampTz; INTERVAL→Interval; JSON→Json | `column_default` starts with `nextval(` → IsGenerated |
| `NpgsqlDdlExecutor` | `information_schema.columns` (`column_name, data_type, udt_name, is_nullable, column_default, is_identity, is_generated`) for `table_schema=@s AND table_name=@t` (exact spelling), plus the PK from `information_schema.table_constraints` / `key_column_usage` ordered by `ordinal_position`. Cockroach's hidden `rowid` (`column_default = 'unique_rowid()'` and absent from the declared PK) is skipped. | text/varchar/bpchar/citext/name→Text; int2/int4/int8→Integer; float4/float8→Real; numeric/money→Decimal; bool→Boolean; bytea→Binary; uuid→Uuid; date→Date; time→Time; timestamp→Timestamp; timestamptz→TimestampTz; interval→Interval; json/jsonb→Json; ARRAY/other→Unknown | `is_identity='YES'` or default `nextval(%` → IsGenerated; `is_generated='ALWAYS'` → IsProjected |
| `MySqlDdlExecutor` | extend the existing `Describe` query with `COLUMN_DEFAULT` and `DATA_TYPE` (the existing query already yields nullable/generated/projected) | `tinyint(1)`→Boolean; tinyint/smallint/mediumint/int/bigint/year→Integer; float/double→Real; decimal→Decimal; char/varchar/*text/enum/set→Text; binary/varbinary/*blob→Binary; date→Date; time→Time; datetime/timestamp→Timestamp; json→Json | `EXTRA` contains `auto_increment` → IsGenerated; `GENERATION_EXPRESSION` non-empty → IsProjected |
| `SqlServerDdlExecutor` | `sys.columns c JOIN sys.types t ON c.user_type_id = t.user_type_id WHERE c.object_id = OBJECT_ID(QUOTENAME(@s) + '.' + QUOTENAME(@t))` (bracketed: MEMORY 2026-08-21, the four-part-name trap), plus the PK from `sys.indexes` (`is_primary_key=1`) and `sys.index_columns` by `key_ordinal` | n/var/char, text, ntext→Text; tinyint/smallint/int/bigint→Integer; real/float→Real; decimal/numeric/money/smallmoney→Decimal; bit→Boolean; binary/varbinary/image→Binary; timestamp/rowversion→Binary; uniqueidentifier→Uuid; date→Date; time→Time; datetime/datetime2/smalldatetime→Timestamp; datetimeoffset→TimestampTz; xml/other→Unknown | `is_identity` or rowversion → IsGenerated; `is_computed` → IsProjected; `HasDefault = default_object_id <> 0` |
| `FirebirdDdlExecutor` | `RDB$RELATION_FIELDS rf JOIN RDB$FIELDS f ON rf.RDB$FIELD_SOURCE = f.RDB$FIELD_NAME WHERE rf.RDB$RELATION_NAME = @t`, with names `TRIM`med, plus the PK from `RDB$RELATION_CONSTRAINTS` (`PRIMARY KEY`) and `RDB$INDEX_SEGMENTS` by `RDB$FIELD_POSITION` | field type 7/8/16 with scale 0→Integer, with scale<0→Decimal; 10/27→Real; 14/37→Text; 261 sub_type 1→Text, else Binary; 12→Date; 13/28→Time; 35→Timestamp; 29→TimestampTz; 23→Boolean; 24/26→Decimal | `RDB$IDENTITY_TYPE` not null → IsGenerated; `RDB$COMPUTED_SOURCE` not null → IsProjected; `HasDefault = RDB$DEFAULT_SOURCE` (rf or f) not null; `Nullable = RDB$NULL_FLAG` is null on both rf and f |

**Container-lane note.** The Npgsql, MySql, SqlServer and Firebird overrides are proven only in container lanes. Their family maps are best-effort and unclaimed until those lanes run.
