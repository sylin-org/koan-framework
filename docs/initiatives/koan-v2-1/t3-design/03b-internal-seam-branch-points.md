---
type: GUIDE
domain: framework
title: "T3 implementation contract 03b - internal seam: branch points"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a and T3b under accepted DATA-0183; not implemented; anchors verified at 0aae5ab73
---

# 03b - Internal seam: exact branch points in existing members

**Branch predicates.** A plan is a Columns plan when `plan.Columns is not null` (spine only). A repository is Columns
when `_layout.Layout == StorageLayout.Columns`. Adapters never read `plan.Columns`; they use the protected helpers of
[02](02-public-surface.md) section 5.1. Sections A-L and P-Q are **[T3a]**; M and N are **[T3b]**.

## A. The 32 `Plan()` call sites

Rule: replace `Plan()` with `await BoundPlan(ct).ConfigureAwait(false)`; a cast keeps its form,
`(NpgsqlEntityPlan<TEntity, TKey>)await BoundPlan(ct).ConfigureAwait(false)`; each `Ready(plan, ct)` stays.

| File | Lines at 0aae5ab73 | Package |
|---|---|---|
| `src/Koan.Data.Relational/Execution/RelationalRepositoryBase.cs` | 92 (`EnsureReady`, body becomes async), 96, 107, 125, 144, 160, 184, 194, 219, 242, 254, 280 (deleted, section B) | T3a-3 |
| `.../RelationalRepositoryBase.Queries.cs` | 16, 25, 44, 73, 102 | T3a-3 |
| `.../RelationalRepositoryBase.Aggregates.cs` | 31 | T3a-3 |
| `.../RelationalRepositoryBase.Batch.cs` | 66 (`repository.BoundPlan(ct)`) | T3a-3 |
| `.../RelationalRepositoryBase.Lexical.cs` | 35, 76, 106 | T3a-3 |
| `.../RelationalRepositoryBase.Analytics.cs` | 30 stays `Plan()`, guarded first (section C) | T3a-3 |
| `src/Connectors/Data/Sqlite/Runtime/SqliteRepository.cs` | 64, 80 | T3a-4 |
| `src/Connectors/Data/DuckDb/Runtime/DuckDbRepository.cs` | 59 | T3a-4 |
| `src/Connectors/Data/MySql/Runtime/MySqlRepository.cs` | 245 | T3a-4 |
| `src/Connectors/Data/SqlServer/Runtime/SqlServerRepository.cs` | 151 | T3a-4 |
| `src/Connectors/Data/Firebird/Runtime/FirebirdRepository.cs` | 204 | T3a-4 |
| `src/Koan.Data.Relational.Npgsql/NpgsqlRepository.cs` | 191, 232; 355 becomes a static dialect (section E) | T3a-4 |

Count: 23 base sites (21 migrated, 1 deleted, 1 guarded) plus 9 adapter sites = 32. After migration,
`git grep -n "Plan()" -- 'src/Koan.Data.Relational*' 'src/Connectors/Data'` shows only the declaration, the
`BoundPlan` body and `Analytics.cs:30`. T3a-4 pastes that output into its report.

## B. `RelationalRepositoryBase.ExecuteAsync` (`:277-304`)

1. Delete `var plan = Plan();` at `:280` (it is not moved).
2. The `SchemaValidate` case becomes `var plan = await BoundPlan(ct).ConfigureAwait(false); await Ready(plan, ct)...`.
3. A new first case:

```csharp
case DataInstructions.SchemaInvestigate:
    SourcePlan.Demand(DataOperationEffect.Read, "schema investigation");
    return (TResult)(object)await InvestigateCore(ct).ConfigureAwait(false);
```

`InvestigateCore` is an internal method on the base in the new partial `RelationalRepositoryBase.Schema.cs`
([05](05-investigation.md) section 3).

## C. Analytics (`RelationalRepositoryBase.Analytics.cs:20-30`)

At the top of the 5-argument `TryCompose`, before `var plan = Plan();`: when Columns, set `corrective` to the F5 text
([04](04-failures-and-facts.md)) and return `false`. Deterministic; independent of binding.

## D. Writes and the plan

1. **`ReplaceCore`.** Extract the body of `ConditionalReplaceAsync` (`:213-237`) after `Ready`/`Demand` into
   `private async Task<int> ReplaceCore(RelationalSession session, RelationalEntityPlan<TEntity, TKey> plan, TEntity model, Filter? guard, CancellationToken ct)`.
   `guard: null` omits the `AND (condition)` suffix. **Trap 8:** immediately after `var write = plan.Commands.Update(model);`
   (`:222`), when `write.Values.Count == 0`, throw W6 (`NotSupportedException`) before `BuildUpdateSet`; an empty `SET`
   is invalid SQL on every store. The public method keeps returning `== 1`. Save never reaches this guard (D3 refuses W6
   first, and R15a derives `HasWritableColumn` from the same bindings as `write.Values`); the path that does is
   `ConditionalReplaceAsync` itself, called by `Data<TEntity, TKey>.ReplaceIf` (`Data.cs:603-619`) and by the `[Version]`
   CAS (`EntityInterceptorPipeline.Mutations.cs:220-246`) without `RouteOf`, which is why the guard lives in `ReplaceCore`.
2. **`UpdateInPlace`** = `ReplaceCore(session, plan, model, guard: null, ct)`; on `0` rows throw W2 (generated key) or W3.
3. **Save routing** (`private enum SaveRoute { Upsert, UpdateInPlace }`, `private SaveRoute RouteOf(plan, model)`):
   `plan.Columns is null` gives `Upsert`. Let `isDefault = EqualityComparer<TKey>.Default.Equals(model.Id, default!) ||
   (model.Id is string s && s.Length == 0)`. With `KeyGenerated`: `isDefault` gives W3 when `InsertsRefused`, else
   `Upsert` (the adapter's generated insert); otherwise `UpdateInPlace`. Without: `isDefault && KeyIntegral` gives W1;
   `InsertsRefused` gives `UpdateInPlace`; else `Upsert`. A Columns plan with `!HasWritableColumn` gives W6 for **every**
   route, a generated-key insert included, and this check runs first: a generated-key insert with no writable column would
   send an empty column list, which is the empty-statement class trap 8 guards (`INSERT INTO t () VALUES ()` is a syntax
   error on SQLite, which needs `DEFAULT VALUES`), and no adapter emits a `DEFAULT VALUES` form. `SaveUpdatesInPlace` is
   `RouteOf(...) == SaveRoute.UpdateInPlace`.
4. **`Upsert`** (`:122-131`): `await (SaveUpdatesInPlace(plan, model) ? UpdateInPlace(session, plan, model, ct) : UpsertCore(session, plan, model, ct))`.
5. **`UpsertMany`** (`:139-153`, trap 8): when `plan.Columns is { } c`, run `RouteOf(plan, model)` for **every** model
   before the transaction opens, so W1, W3 and W6 refuse the whole call before any row is written. Then, when
   `c.KeyGenerated || c.InsertsRefused`, write per model inside the existing transaction (`work`) by the route;
   otherwise call the existing `UpsertManyCore`.
6. **`Batch.cs`**: every queued upsert goes through a private `SaveOne(session, plan, model, ct)` on the base, invoked
   through `repository.`, with the same pre-check over all models first.
7. **`GuardForeignInsert(plan, model)`**: no-op when `plan.Columns is null`; otherwise, in this order, `!HasWritableColumn`
   gives W6 (whether or not the key is generated, as in D3), `KeyGenerated && !isDefault` gives W4, `InsertsRefused` gives
   W3, `!KeyGenerated && isDefault && KeyIntegral` gives W1.
8. **Adapter `Insert` overrides** call `GuardForeignInsert(plan, model)` right after obtaining `plan`: Sqlite `:61`,
   DuckDb `:56`, MySql `:242`, SqlServer `:148`, Firebird `:201`, Npgsql `:188`.
9. **Adapter `UpsertWithOutcome`** (Sqlite `:77`, Npgsql `:229`), right after `Ready`/`Demand`:

```csharp
if (SaveUpdatesInPlace(plan, model))
{
    await using var s = await OpenSession(ct).ConfigureAwait(false);
    await UpdateInPlace(s, plan, model, ct).ConfigureAwait(false);
    return new(model.Id, MutationOutcome.Updated, model, DataCommitOutcome.Committed);
}
```

10. **`RemoveAll(RemoveStrategy.Fast)`** (`:196`): before `Demand`, a Columns plan throws W5. `Safe` is unchanged.
11. **`RelationalEntityPlan.Parameter`** (`:182-185`): `Object` unchanged; Scalar becomes
    `Columns is null ? EncodeScalar(value.Value) : value.Value`.
12. **`RelationalEntityPlan.Filter()`** (`:194`): `Columns is null` keeps today's expression exactly; otherwise
    `new SqlFilterTranslator(Dialect, Mapping, ManagedPath, static v => v, Columns)`.
    `RelationalColumnsBinding.RefuseOperator(binding, op)` reads `Traits[binding.Id]` and returns: `Eq/Ne/In/Nin` without
    Eq, F1; `Gt/Gte/Lt/Lte` without Rg, F1; `StartsWith/EndsWith/Contains` on a non-Text family, F1; collection operators
    without `CollectionQueryable`, F2; a null comparand on a `Null`-sentinel binding (T3b), F1; `Exists` never.
13. **`SqlFilterTranslator`** gains one **internal** overload chained to the public 4-argument constructor (`:71-77`):

```csharp
internal SqlFilterTranslator(IRelationalMappingDialect dialect, MappingPlan mapping,
    Func<ResolvedField, string>? managedResolver, Func<object?, object?> encodeColumn, RelationalColumnsBinding columns)
    : this(dialect, mapping, managedResolver, encodeColumn)
    => _columns = columns;
```

    Field `private readonly RelationalColumnsBinding? _columns;`. In `VisitField` (`:154-188`), inside the non-managed
    branch: **before** `_mapping.Use(...)`, `if (_columns?.RefuseField(resolved.CanonicalPath ?? f.Field) is { } claimed)
    throw new NotSupportedException(claimed);` (returns null in T3a); **after** `mapped = use.Bindings.Single();`,
    `if (_columns?.RefuseOperator(mapped, f.Operator) is { } refusal) throw new NotSupportedException(refusal);`.
14. **Managed guard paths** (`ManagedPath`/`ManagedRoot` `:217-229`, `BuildManagedGuard`, SQLite `:464-477`, MySql
    `UpsertScoped`, SqlServer `:241`, DuckDb `:418`): no change; R2 refuses managed fields first.
15. **`_generatedSetter` (trap 9, `RelationalEntityPlan.cs:98-101`).** Replace the `Expression.Parameter`/`Expression.Lambda`/
    `.Compile()` block with:

    ```csharp
    var shape = EntityShape<TEntity>.Current;
    var setterMethod = setter;
    _generatedSetter = property.Name == shape.IdPropertyName && shape.SetIdBoxed is { } setId
        ? (target, value) => setId(target, value)
        : (target, value) => setterMethod.Invoke(target, [value]);
    ```

    `EntityShape<TEntity>.Current` (`EntityShape.cs:1446`), `IdPropertyName` (`:718`) and `SetIdBoxed`
    (`Action<object, object?>?`, `:823`) exist; on the source-generated path `SetIdBoxed` comes from the generated fields
    (`:772`), so the identity is assigned without expression compilation; `MethodInfo.Invoke` is the fallback for an explicit
    map whose identity property is not the Entity's Id. The names are compared, not the `PropertyInfo`s (their `ReflectedType`
    can differ). `AssignGenerated` (`:233-239`) passes `_generatedBinding.Decode(value)`, and `MappingBindingPlan.Decode`
    (`MappingBindingPlan.cs:46-52`) converts to the logical type, so the boxed value already has the property's type. Delete
    the `using System.Linq.Expressions;` (`:5`): nothing else in the file uses it (`git grep -n "Expression\." --
    src/Koan.Data.Relational/RelationalEntityPlan.cs` shows only `:98-101`). `RelationalEntityPlanAotSourceSpec` (07) holds
    the file to that.

## E. Npgsql `Ddl()` (`NpgsqlRepository.cs:353-358`)

Replace `(NpgsqlDialect)Plan().Dialect` with `private static readonly NpgsqlDialect DdlDialect = new();`. Safe:
`NpgsqlEntityPlan` constructs `new NpgsqlDialect()` with no arguments (`Runtime/NpgsqlEntityPlan.cs:19`). This removes the
only path from `ValidateSchema`/`Provision`/`HasLexicalIndexCore`/`DescribeCatalog` back into `Plan()`.

## F. Queries (`RelationalRepositoryBase.Queries.cs`)

1. **`Order`** (`:180-212`), scalar branch, after resolving `binding`:
   `if (plan.Columns?.Traits.TryGetValue(binding.Id, out var t) == true && !t.Orderable) continue;` (declined to the
   framework sorter; `SortHandled = false`; a paged query is refused by `QueryReceiptValidator`). **T3b:** before
   `plan.Mapping.Use(...)`, a sort whose first member is in `plan.Columns.ClaimedProperties` throws F6 (refused, not declined).
2. The collection branch (`RelationalCollectionOrder.Term`) is unchanged.
3. **`StableOrder`** (`:214-217`) and the keyset seek: unchanged. With trap 6 the Guid primary key is `Orderable` and
   `Rangeable`, so `Page`, `FirstPage`, `QueryStream` (`Data.cs:532-547`) and `AllStream` (`:871-885`), and the DATA-0170
   keyset `Page(Keyset<TEntity>, ...)`, push their order and seek down on EF Core SQLite Guid-keyed tables.

## G. Aggregates (`RelationalRepositoryBase.Aggregates.cs:31-36`)

After `binding` resolves: Sum/Average without `Aggregable`, or Min/Max without `Orderable`, throws F3. **T3b:** a claimed
property throws F6 before resolution.

## H. Orchestrator (`RelationalSchemaOrchestrator.cs`)

1. **`Plan`** (`:24-132`), Foreign: every non-primary index adds `IndexNotBuilt:{name}` to `unproved`; a Required index adds
   to `refused` the text of 04 S5.
2. **`ValidateAsync`** (`:134-215`): replace `ddl.Describe(plan.Table, ct)` (`:157`) with
   `policy.TableOwnership == RelationalTableOwnership.Foreign ? ddl.DescribeCatalog(plan.Table, ct) : ddl.Describe(plan.Table, ct)`.
   Foreign: an absent column is S3 (Absent, corrective); `Matches` is skipped entirely.
3. **F11** (Framework only, new block after `:163`): root = binding with `Shape == Object && LogicalPath.IsRoot`; when
   `shape is not null` and `!shape.Columns.ContainsKey(root.PhysicalPath.Name)`, add S1 as
   `new RelationalSchemaFinding(root.PhysicalPath.Name, RelationalSchemaFindingKind.Drift, text, Corrective: true) { Code = SchemaInvestigationCodes.ForeignTable }`
   and skip the Absent finding for the root. The drift throw in `EnsureCreatedAsync` (`:229-238`) then fires before
   `AddColumn` (`:253-266`). Unspecified (explicit maps) is untouched.
4. **Projection over value** (any ownership): when `expected.IsProjected && actual is { IsProjected: false }`, add S2 (Drift,
   corrective, `Code = ProjectionOverValue`) before `Matches`. This stops `RebuildProjection` (`:274-281`).
5. Foreign skips the lexical check (`:206-212`).
6. **`CompileProjections` (ruling Q1, `:366-397`).** After `var prop = mapping.EntityType.GetProperty(...)`, compute
   `var column = prop is null ? binding.LogicalPath.Leaf : ProjectionResolver.ColumnNameOf(prop);`; use `column` for the
   `taken` test (move the test from the `Where` into the loop body) and as the projected column's name (`:389`).
   `ProjectedFrom` stays `binding.PhysicalPath`. Effect: only MySQL and SQL Server (`SupportsPersistedComputedColumns`
   true, `MySqlStoreFeatures.cs:17`, `SqlServerStoreFeatures.cs:20`) change; their index builders find the projection by
   `ProjectedFrom` (`MySqlDdlExecutor.cs:396`, `SqlServerDdlExecutor.cs:124`), so indexes follow the new name.
7. **`EnsureCreatedAsync`** (`:217-301`): `IsDdlAllowed` (`:475-479`) gains `policy.TableOwnership != Foreign` as its first
   conjunct; `EnsureDdlAllowed` (`:458-473`) gains a first branch with the 04 S6 text. Foreign: no Create, AddColumn,
   RebuildProjection, CreateIndex or CreateLexicalIndex under any lifecycle, policy or environment.

## I. Readiness

No change to `Ready` (`:338-354`) or `DataSourceReadinessCoordinator`. SQLite's and DuckDb's `Validate` overrides reach the
orchestrator through `Schema.ValidateAsync(..., SchemaPolicy, ...)`, so they inherit Foreign semantics.

## J. Lexical, TTL and indexes on Columns

Refused at bind (R2). The lexical entry points obtain their plan through `BoundPlan` and throw the bind refusal.

## K. Adapter overrides that touch the document column

No structured root exists under Columns; JSON-value members are whole-column Object bindings. SQLite `json(@)` runs only
for JSON-value columns; its `json_set` paths, `PrepareInsert` `NestedRoot` branch and managed guard are dead. DuckDb
`json_merge_patch` is dead; `NormalizeParameter` enum-to-name is bypassed for Integer enums. Npgsql
`CAST(@ AS jsonb)` runs for Json-family Object columns (into a `json` column the assignment cast is UNVERIFIED);
`jsonb_set` is dead. MySql `JSON_SET`, `UpsertScoped`, `NestedRoot` are dead. SqlServer `JSON_MODIFY` is dead;
`SqlServerDateTime.Exact` keeps `datetime2` fidelity. Firebird `ShadowColumns` (`FirebirdEntityPlan.cs:44-67`) are empty.

## L. Per-adapter overrides (T3a-4)

| Adapter | `DescribeCatalog(plan, ct)` | `JsonTextColumnsQueryable` | `ForeignValues` | Capabilities added in `*Features.Describe` |
|---|---|---|---|---|
| Sqlite | `using var turn = await EnterTransactionTurn(ct); await using var ddl = Ddl(plan); return await ddl.DescribeCatalog(CatalogTable(plan), ct);` | `true` | `DriverWritesTextScalars = true` | `DataCaps.Schema.Investigation`, `DataCaps.Schema.ColumnsLayout` |
| DuckDb | same shape with its `Ddl(plan)` | `true` | default (subject to 03a section 7) | both |
| Npgsql | open a session as `ValidateSchema` does (`:333-341`); `Ddl(conn, tx).DescribeCatalog(...)` | `false` | `TimestampTzRequiresUtc = true` | both, in `NpgsqlFeatures` |
| MySql | its validate path (`:170-179`) with `new MySqlDdlExecutor(conn, mysqlPlan.Dialect, tx, plan.Mapping)` | `true` | default | both |
| SqlServer | its validate path (`:307-333`) with `new SqlServerDdlExecutor(connection, (SqlServerDialect)plan.Dialect)` | `true` | default | both |
| Firebird | its validate path; executor `DescribeCatalog` below | `false` | default | both |

No `StoreFeatures` override is added to DuckDb, SqlServer or Firebird.

### L.1 Executor `DescribeCatalog` overrides

Contract: keys in stored spelling; `Identity` = PK in store order; every state non-null with `Nullable`, `IsGenerated`,
`IsProjected`, `NativeType`, `Family`, `HasDefault`; `ClrType = null`. Same connection, transaction and **non-creating**
rules as that executor's `Describe`; `Describe` itself is unchanged.

| Executor | Catalog read | Generated / projected |
|---|---|---|
| `SqliteDdlExecutor` (`Describe` at `:45`) | `PRAGMA table_xinfo(<quoted>)` plus `SELECT sql FROM sqlite_master WHERE type='table' AND name=$n`; families from the declared type (`INT` Integer; `BOOL` Boolean; `CHAR`/`CLOB`/`TEXT`/`GUID`/`UUID`/`DATE`/`TIME`/`JSON` Text; `BLOB` Binary; `REAL`/`FLOA`/`DOUB` Real; `DEC`/`NUMERIC`/`MONEY` Decimal; empty Unknown; other Decimal) | **Trap 5:** `IsGenerated = pk == 1 && the PK has one column && declared type trimmed equals "INTEGER" (OrdinalIgnoreCase) && sql does not contain "WITHOUT ROWID"`, with or without `AUTOINCREMENT` (the rowid alias). `IsProjected = hidden is 2 or 3`; `hidden == 1` rows skipped. `HasDefault = dflt_value is not DBNull`; `Nullable = notnull == 0 && pk == 0`. An absent database file returns null and creates nothing. |
| `DuckDbDdlExecutor` | `information_schema.columns` for `table_schema='main'` plus `duckdb_constraints()` PRIMARY KEY | `column_default` starting `nextval(` |
| `NpgsqlDdlExecutor` | `information_schema.columns` (`udt_name`, `is_identity`, `is_generated`) plus `table_constraints`/`key_column_usage`; Cockroach's hidden `rowid` skipped | `is_identity='YES'` or `nextval(%`; `is_generated='ALWAYS'` |
| `MySqlDdlExecutor` | the existing `Describe` query extended with `COLUMN_DEFAULT` and `DATA_TYPE` | `auto_increment`; `GENERATION_EXPRESSION` |
| `SqlServerDdlExecutor` | `sys.columns` join `sys.types` by `OBJECT_ID(QUOTENAME(@s) + '.' + QUOTENAME(@t))` plus `sys.indexes`/`sys.index_columns` | `is_identity` or rowversion; `is_computed`; `HasDefault = default_object_id <> 0` |
| `FirebirdDdlExecutor` | `RDB$RELATION_FIELDS` join `RDB$FIELDS` (names trimmed) plus `RDB$RELATION_CONSTRAINTS`/`RDB$INDEX_SEGMENTS` | `RDB$IDENTITY_TYPE`; `RDB$COMPUTED_SOURCE`. **Opens only through the private non-creating `OpenAsync` (`FirebirdDdlExecutor.cs:81`), never `OpenOrCreateAsync` (`:105`, which calls `FbConnection.CreateDatabase`); an `FbException` on open returns null, as `Describe` does (`:127-135`).** |

The Npgsql, MySql, SqlServer and Firebird families are best-effort and unclaimed until their container lanes run.

## M. Row-transform seam [T3b]

1. **`Mapping/RelationalRowTransform.cs`** (new): `internal sealed class RelationalRowTransform<TEntity> : IRelationalRowWriter where TEntity : class`
   holding the converter, its `ConverterType`, `ReadColumns` and `WriteColumns` (catalog spelling), `ClaimedProperties`,
   and `BindingIds` (`Converter:{column}` per write column). `IRelationalRowWriter` (new internal interface, same file
   folder, own file): `IReadOnlyList<RelationalValue> Write(object entity)` and `IReadOnlySet<string> BindingIds { get; }`.
   - `Read(row, entity)`: builds a `Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)` of exactly
     `ReadColumns` from the row (DBNull already null), wraps it read-only, calls `converter.Read`.
   - `Write(entity)`: a fresh `Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)`; calls `converter.Write`; a
     missing `WriteColumns` key gives `MappingValueException(planId, "Converter", W7 text)`; an undeclared key gives the W8
     text; each entry `(c, value)` becomes:

     ```csharp
     new RelationalValue(new RelationalPathBinding($"Converter:{c}", MappingPath.Of(c), new PhysicalPath(c),
         MappingValueShape.Scalar, typeof(object), $"converter:{ConverterType.FullName}", IsIdentity: false), value)
     ```

2. **`RelationalEntityPlan`**: `Roots` becomes backed by a private list assigned in the constructor;
   `internal void AttachRowTransform(RelationalRowTransform<TEntity> transform)` (once, before publication, and before
   `Select` is first built) appends each unseen `ReadColumns` entry to the roots, stores the transform, and calls
   `Commands.AttachRowWriter(transform)`. `BindColumns` (03a section 3.2) calls it after `AttachColumns`.
3. **`Hydrate(IReadOnlyDictionary<string, object?> row)`** (`:145-168`): after `Mapping.Hydrate<TEntity>(values)`,
   `RowTransform?.Read(row, entity)`. `Hydrate(DbDataReader)` (`:171-180`) already ends in `Hydrate(row)`; no adapter
   overrides it at 0aae5ab73 (`git grep -n "override .*Hydrate("` is empty).
4. **`RelationalCommandPlanner.Write`** (`RelationalCommandPlanner.cs:98-111`): `internal void AttachRowWriter(IRelationalRowWriter writer)`
   (once). After `var values = all.Where(...)`, `values = [..values, .._rowWriter.Write(entity)]` when attached, included in
   the receipt evidence; `Plan(...)` then validates with the internal guard overload
   `RelationalPlanGuard.Validate(_mapping, plan, _rowWriter.BindingIds)`, which skips the mapping lookup for those ids
   and applies every other check unchanged.
5. **`TryBuildProjection`** (`:241-412`): when a requested field's first member is claimed, add each `ReadColumns` entry not
   yet selected as `Project(column)` and, in `HydrateProjected`, build the row dictionary from those ordinals and call
   `RowTransform.Read`. A claimed field is never resolved through `Mapping.Use`.
6. **Refusals.** `RelationalColumnsBinding.RefuseField(path)` returns F6 when the first member is claimed; used by D13,
   F1 and G.

## N. Decode errors [T3b]

In `RelationalEntityPlan.Hydrate(IReadOnlyDictionary<string, object?> row)` and `HydrateProjected`, when `Columns is not null`,
wrap `Mapping.Hydrate<TEntity>(values)`:

```csharp
catch (MappingValueException error) when (Columns is not null)
{
    var binding = Mapping.Bindings.FirstOrDefault(b => b.Id == error.BindingId);
    var column = binding?.PhysicalPath.Name ?? error.BindingId;
    row.TryGetValue(IdentityRoots[0], out var key);
    row.TryGetValue(column, out var stored);
    throw new StoredValueException(typeof(TEntity).Name, Mapping.Source,
        Convert.ToString(key, CultureInfo.InvariantCulture) ?? "(null)", binding?.LogicalPath.ToString() ?? error.BindingId,
        column, Convert.ToString(stored, CultureInfo.InvariantCulture) ?? "(null)",
        new MappingValueException(error.PlanId, error.BindingId, error.Correction));
}
```

The inner is a fresh `MappingValueException` with the same plan, binding and correction (`MappingValueException.cs:6-12`)
and **no** inner chain: a driver or `Convert.ChangeType` `FormatException` below it can quote the stored text, and every
inner message reaches `ToString()` and the logs (04 section 2). The row key, column and binding id locate the failure.

`MappingPlan.Source` is `Descriptor.Source` (`MappingPlan.cs:56`). A declared `Fallback` never reaches here: the codec
returns the fallback's logical value. Document plans keep today's `MappingValueException`.

## P. Core pipeline branch points [T3a] (`src/Koan.Data.Core/Pipeline/Interceptors/`)

1. **The chokepoint (ADR rule 3, trap 3).** New private `void DemandWritable(string operation)` on the pipeline: when
   `StoragePolicy.ReadOnly`, throw `StorageReadOnlyException` (04 section 4). Call it:
   - in `GuardAsync` (`EntityInterceptorPipeline.cs:468-510`), immediately after `_sourcePlan.Demand(effect, operation);` (`:476`) when
     `effect == DataOperationEffect.Write`, before `AdmitToTransactionScope`, lifecycle, readiness, `WritePlanFor(...).ApplyAll(...)`
     and provider work. Every write member calls `Guard` before `ApplyAll` (verified: Mutations `:138`, `:289`, `:456`, `:527`,
     `:978` and Batch `:220-221` all follow their `Guard`);
   - in `IDataOperationGate.Demand` (`:442-443`) and `IDataOperationGate.Preflight` (`:445-452`) after `_sourcePlan.Demand`,
     when the effect is `Write`. The deferred paths in `Data.cs` (`Delete` `:643-647`, `TrackDeletes` `:661`, `TrackSaves`
     `:679` before `AggregateIdentity.Ensure` at `:683`, `Patch` `:722`, `PatchCopy` `:746`) call `Demand` first, so a refused
     deferred Save does not assign an Id.
   `Access=ReadOnly` keeps refusing first through `DataSourcePolicyException` from `_sourcePlan.Demand`.
2. **Cascades (trap 3).** New private `void DemandWritableCascade(string operation)`: when
   `EntityShape<TEntity>.Current.HasOnDeletePolicies`, walk `ChildEdges` exactly as `CollectOnDeleteRouteAdmissions`
   (`Mutations.cs:1180-1210`) does (Cascade edges recursively, cycle-guarded by a visited set); for each edge with
   `OnDelete is DeleteBehavior.Cascade or DeleteBehavior.SetNull`, read `EntityStoragePolicies.For(edge.ChildType)` (03a
   section 1.2: the pure route decision, and a variant child takes its root's policy); a read-only child throws the cascade text of 04
   section 4. A routing failure is left to the child's own execution (the existing pattern at `:1196-1203`).
   **Order (one private helper).** `private void DemandDeleteAdmissible(string operation)` runs, in this order:
   `_sourcePlan.Demand(DataOperationEffect.Write, operation)` (so `Access=ReadOnly` on the parent's source still refuses
   first with `DataSourcePolicyException`, as `GuardAsync` documents at `:474-476`), then `DemandWritable(operation)` (the
   parent's own RO1), then `DemandWritableCascade(operation)` (RO2). Its call is the **first statement** of `Delete`
   (`:632`), `DeleteMany` (`:694`), `DeleteWhere` (`:806`), `DeleteAll` (`:901`), `RemoveAll` (`:914`),
   `ConditionalDeleteAsync` (`:1002`), `IDataMutationOutcomes.DeleteWithOutcome` (`:575`) and, when `_deletes.Count != 0`,
   `Batch.Save` (`Batch.cs:94`), each ahead of `EnterOnDeleteHorizonIfNeeded` (which today precedes `Guard`, e.g.
   `:634-635`), so no lease is taken, no child is cascaded and no parent is deleted. The later `Guard` repeats
   `_sourcePlan.Demand` and `DemandWritable`; both are pure and idempotent. A deferred delete is checked when it executes at
   Commit, before that delete starts.
3. **Store-generated identity (trap 5).** Fields `private readonly IStoreGeneratedIdentity? _identity;` and
   `private int _storeGeneratedId;` (0 unknown, 1 no, 2 yes; `Volatile` reads). In `GuardAsync`, after readiness, when
   `effect == Write && !_isProviderGeneratedId && _identity is not null && Volatile.Read(ref _storeGeneratedId) == 0`, await
   `_identity.IdentityIsStoreGenerated(ct)` and store 1 or 2 (a bind refusal propagates and nothing is cached).
   `WriteEnvelopePipeline.ValidateModel` (`WriteEnvelopePipeline.cs:23-30`) passes
   `skipIdRules: _isProviderGeneratedId || Volatile.Read(ref _storeGeneratedId) == 2`. `DataService` passes
   `repo as IStoreGeneratedIdentity` (the raw repository, before decorators) as a new trailing argument
   `IStoreGeneratedIdentity? identity = null` of the internal constructor.
4. **TTL purge (trap 3).** In `ITtlPurgeableRepository.PurgeExpiredAsync` (`Mutations.cs:1385`), after the
   `_sourcePlan.Demand` try block (`:1392-1399`): `if (StoragePolicy.ReadOnly) return 0;` (no store call), matching how it
   already treats the source ceiling.
5. **Investigation carve-outs** (`EntityInterceptorPipeline.Facets.cs`, `ExecuteAsync<TResult>`), three of them:
   - the scope guard (`:130`) gains `&& instruction.Name != DataInstructions.SchemaInvestigate`;
   - `InstructionCarriesNoRows` (`:166-167`) adds `or DataInstructions.SchemaInvestigate`;
   - **no readiness:** the instruction `Guard` (`:157-158`) passes the existing `ensureReadiness` parameter
     (`EntityInterceptorPipeline.cs:460-464`) as `ensureReadiness: instruction.Name != DataInstructions.SchemaInvestigate`.
     Without it, `GuardAsync` (`:499-500`) calls `_inner.EnsureReady(ct)` whenever `_sourcePlan.UsesLegacyProvisioningReadiness`
     (`Managed && ReadWrite`, `DataSourcePlan.cs:66`), the default lifecycle: a Document entity's absent table or SQLite file
     would be created before the report (so 05's `Absent` could never appear), and a Columns entity's `EnsureReady` would
     call `Ready(BoundPlan)` and throw `SchemaMismatchException` instead of returning its refusals as findings. Ruling Q4 and
     05's "no DDL, no readiness, no provisioning" depend on this carve-out; it serves the Studio route and the MCP tool too,
     because both go through `ExecuteAsync`.

## Q. Outward projections [T3a]

Every projection below reads `EntityStoragePolicies.For(type)` (03a section 1.2). It is pure: it resolves the route decision
and constructs no repository, so generating `client.mjs` or OpenAPI, answering `tools/list`, or a 405 check never activates
an Entity's route or adds its source to `/health/ready`. A family variant answers with its root's policy, which is the
policy the root pipeline enforces on the variant's writes.

1. **HTTP 405 (trap 4).** `src/Koan.Web/Filters/ReadOnlyStorageFilter.cs` (new, internal): `IAsyncResourceFilter` with
   `public static readonly ReadOnlyStorageFilter Instance`; nested `Registration : IConfigureOptions<MvcOptions>` doing
   `options.Filters.Add(Instance)`, registered in `Extensions/ServiceCollectionExtensions.cs` right after the
   `EntityStateTransitionConvention` line (`:97`). A global filter, not a convention, so the transition actions the
   convention adds are covered whatever the convention order. `OnResourceExecutionAsync`: when
   `EntityWriteSurface.WrittenEntity(context.ActionDescriptor) is { } entity && EntityStoragePolicies.For(entity).ReadOnly`,
   set `context.HttpContext.Response.Headers[HeaderNames.Allow] = AllowedMethods` (`private const string AllowedMethods = "GET, HEAD";`)
   and `context.Result = new Problem(StatusCodes.Status405MethodNotAllowed, detail, StoragePolicyCodes.ReadOnlyRefused).ToResult();`
   without calling `next`. Resource filters run after authorization filters, so 401/403 keep precedence and the body is
   never bound. The write actions stay in the route table, so `/bulk`, `/all`, `/{id}` writes and `/{id}/{verb}` answer 405.
2. **`EntityWriteSurface.WrittenEntity`** (`src/Koan.Web/Endpoints/EntityWriteSurface.cs`): memoized per descriptor in a
   `ConcurrentDictionary<ActionDescriptor, Type?>`. Non-null when the descriptor is a `ControllerActionDescriptor` whose
   controller has `EntityOperation.EntityOf(controllerType)` (`EntityOperation.cs:206`) and either carries
   `EntityStateTransitionConvention.VerbPropertyKey` in `Properties`, or whose `MethodInfo.GetBaseDefinition()` is declared on
   a closed `EntityWriteController<>` or `EntityBulkController<>` and is named one of `Upsert`, `Put`, `Delete`, `Patch`,
   `ExecuteStateTransition`, `UpsertMany`, `DeleteMany`, `DeleteByQuery`, `DeleteAll` (`nameof` each; `EntityController.cs:908-1409`).
3. **OpenAPI** (`src/Koan.Web.OpenApi/Initialization/OpenApiModule.cs:37-38`): `options.ShouldInclude = description =>
   !HttpMethods.IsHead(description.HttpMethod ?? "") && included(description) && !EntityWriteSurface.IsRefused(description.ActionDescriptor);`.
4. **`client.mjs`** (`src/Koan.Web/Client/KoanClientSurfaceBuilder.cs`): in the per-controller loop (`:106-190`), compute
   `var readOnly = EntityStoragePolicies.For(entityType).ReadOnly;` and force `canWrite`, `canPatch`, `canDelete` false and
   `transitionVerbs` empty when `readOnly`. The cache (`_cache`, `:49`, checked at `:58`) is keyed on
   `(collection.Version, fingerprint)` where `fingerprint` is the ordinal-sorted, comma-joined full names of the read-only
   entity types among the grouped controllers, so a cutover that changes a policy regenerates the module.
5. **`Koan-Access`** (`src/Koan.Web/Endpoints/EntityEndpointService.cs`, `TypedEntityEndpointService<TEntity, TKey>`): in
   `AnnotateAccess` (`:193-201`) skip the Write and Remove gates when `EntityStoragePolicies.For(typeof(TEntity)).ReadOnly`;
   in `CreateProjector` (`:376-394`) pass `coarseWrite` and `coarseRemove` as `false` in that case, so `RowProjection.Can`
   (`RowProjection.cs:81`) and the access manifest omit `write` and `remove`.
6. **MCP** (`src/Koan.Mcp/`): a new internal static `Execution/McpStoragePolicy.cs` with
   `bool Hides(McpEntityRegistration registration, McpToolDefinition tool) => tool.IsMutation && EntityStoragePolicies.For(registration.EntityType).ReadOnly;`.
   - `McpVerbVisibility.Allows(McpEntityRegistration, McpToolDefinition, CancellationToken)` (`McpVerbVisibility.cs:64`):
     `if (McpStoragePolicy.Hides(registration, tool)) return false;` as its **first** statement, before the
     `_user is null` shortcut, so STDIO hides writes too. Every listing that uses it follows (tools/list in
     `McpRpcDispatcher.cs:191`, `EntityProjection.cs:33`, `IMcpCapabilityReporter.cs:74`, `McpAiToolProvider.cs:81`).
   - `EntityCatalogResourceProvider` (`:91`) and `SelfResourceProvider` (`:110-123`, `canModify` at `:175`) enumerate tools
     without visibility; each skips a tool for which `Hides` is true.
   - `EndpointToolExecutor` (before the mutation validation at `:130`): when `Hides`, return
     `McpToolExecutionResult.Failure(McpErrorCodes.ReadOnly, text)` (04 section 4). A domain verb that writes is refused by
     the data chokepoint.
