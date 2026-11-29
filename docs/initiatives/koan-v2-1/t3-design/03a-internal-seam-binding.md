---
type: GUIDE
domain: framework
title: "T3 design contract 03a - internal seam: binding"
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

# 03a — Internal seam: decision, binding, resolution, value conversion

Every type here is `internal` to `Koan.Data.Relational` unless stated otherwise. `Koan.Data.Relational.Tests`
already has `InternalsVisibleTo` (`Koan.Data.Relational.csproj:21`).

## 1. Layout decision: one owner, static, decided once per repository

`src/Koan.Data.Relational/Mapping/RelationalLayoutDecision.cs`:

```csharp
internal sealed record RelationalLayoutDecision(RelationalLayout Layout, string ReasonCode, bool IsDefault)
{
    internal const string SourceKey = "Layout";   // Koan:Data:Sources:{name}:Layout, kept in DataSourcePlan.Settings

    internal static RelationalLayoutDecision Decide(Type entityType, DataSourcePlan source, MappingPlan? declared);
    internal static RelationalLayout? ReadSourceSetting(DataSourcePlan source);          // throws F0
    internal static void ValidateConfiguration(IConfiguration configuration);          // throws F0 at boot
}
```

**Rules in `Decide`, in order:**
1. If `declared is not null`, return `(Document, "layout-explicit-map", IsDefault: true)`. `EffectiveLayout` is
   `Document`, `BoundPlan` returns `Plan()`, the DATA-0110 path is byte-for-byte unchanged, and no fact is recorded.
2. If `ReadSourceSetting(source)` is non-null, return `(value, value == Columns ? "layout-columns-source" : "layout-document-source", IsDefault: false)`.
3. If `entityType.GetCustomAttribute<StorageLayoutAttribute>(inherit: false)` is non-null, return `(attr.Layout, attr.Layout == Columns ? "layout-columns-entity" : "layout-document-entity", IsDefault: false)`.
4. Otherwise return `(Document, "layout-default-document", IsDefault: true)`.

**`ReadSourceSetting`:**
- Read `source.Settings.TryGetValue("Layout", out var raw)` (the dictionary is OrdinalIgnoreCase, verified at `DataSourceRegistry.cs:128-134`).
- Empty or whitespace means null.
- Otherwise call `Enum.TryParse<RelationalLayout>(raw, ignoreCase: true)` and require `Enum.IsDefined`. If that fails, throw F0 (§04).

**`ValidateConfiguration`:**
- Iterate `configuration.GetSection("Koan:Data:Sources").GetChildren()`.
- For each child with a non-empty `Layout`, apply the same parse.
- It is called from `RelationalModule.Report` (boot) before `module.Describe(Version)`, so a typo fails startup and names the key.

**Constructor wiring** (`RelationalRepositoryBase` ctor, after `DeclaredMapping` at `:64`):

```csharp
_layout = RelationalLayoutDecision.Decide(typeof(TEntity), sourcePlan, DeclaredMapping);
EffectiveLayout = _layout.Layout;
SchemaPolicy = (schemaPolicy ?? throw ...) with
{
    TableOwnership = DeclaredMapping is not null ? RelationalTableOwnership.Unspecified
        : _layout.Layout == RelationalLayout.Columns ? RelationalTableOwnership.Foreign
        : RelationalTableOwnership.Framework
};
```

`SchemaPolicy` keeps its get-only declaration; only the assignment expression changes. All six adapters pass
`SchemaPolicy` (the base property) into `Schema.ValidateAsync/EnsureCreatedAsync`, verified in the
Sqlite/Npgsql reads, so the orchestrator receives ownership with **zero adapter edits**.

A repository is per (entity, source): `factory.Create<TEntity,TKey>(services, source)`. The decision is therefore
per (source, entity) and immutable. That is "one derivation per key".

## 2. The plan accessor: the `BoundPlan` two-phase

Fields added to `RelationalRepositoryBase`:

```csharp
private readonly RelationalLayoutDecision _layout;
private readonly SemaphoreSlim _bindGate = new(1, 1);
private volatile RelationalEntityPlan<TEntity, TKey>? _columnsPlan;   // set once; never replaced
```

**`Plan()`** (`:306-322`) changes only at its top:

```csharp
if (_layout.Layout == RelationalLayout.Columns)
{
    if (!string.IsNullOrWhiteSpace(EntityContext.Current?.Partition)) throw F-partition;   // §04
    return _columnsPlan ?? throw new InvalidOperationException(
        $"Koan defect: the Columns binding for '{typeof(TEntity).FullName}' on source '{SourcePlan.Source}' " +
        "was read before it was bound. Every operation must obtain its plan through BoundPlan.");
}
// existing body unchanged below
```

**`BoundPlan(ct)`:**

```csharp
protected ValueTask<RelationalEntityPlan<TEntity, TKey>> BoundPlan(CancellationToken ct)
{
    if (_layout.Layout != RelationalLayout.Columns) return ValueTask.FromResult(Plan());
    if (!string.IsNullOrWhiteSpace(EntityContext.Current?.Partition)) throw F-partition;
    var bound = _columnsPlan;
    return bound is not null ? ValueTask.FromResult(bound) : new ValueTask<...>(BindColumns(ct));
}

private async Task<RelationalEntityPlan<TEntity, TKey>> BindColumns(CancellationToken ct)
{
    await _bindGate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
        if (_columnsPlan is { } existing) return existing;
        var address = DefaultStorageAddress(ResolveTableName());
        var probe = CreateEntityPlan(RelationalColumnsMapping.Probe(typeof(TEntity), SourcePlan.Source, address));
        var catalog = await DescribeCatalog(probe, ct).ConfigureAwait(false);
        var resolution = RelationalColumnsMapping.Resolve(new RelationalColumnsRequest(
            typeof(TEntity), typeof(TKey), SourcePlan.Source, address, catalog,
            probe.Dialect.ForeignValues, JsonTextColumnsQueryable, Scope.For(typeof(TEntity)),
            ReportMode: false));
        // Resolve throws SchemaMismatchException (corrective) in non-report mode when it cannot bind.
        var plan = CreateEntityPlan(resolution.Mapping!);
        plan.AttachColumns(resolution.Binding!);
        RelationalFacts.RecordColumnsBound(Services, typeof(TEntity), SourcePlan.Source, _layout, resolution);
        _columnsPlan = plan;
        return plan;
    }
    catch (SchemaMismatchException error)
    {
        RelationalFacts.RecordColumnsRefused(Services, typeof(TEntity), SourcePlan.Source, _layout, error);
        throw;
    }
    finally { _bindGate.Release(); }
}
```

- **A failure is never cached.** The next call re-reads the catalog, so a DBA fix heals without a restart.
- **Ambient transaction units.** `DescribeCatalog` runs on the unit's connection when one is ambient. SQLite's and DuckDb's `Describe` already do this, and their `DescribeCatalog` overrides must too.
- **Cache identity.** The bound plan's `Mapping.Id` comes from `MappingPlanCompiler.Identify` over physical names and codec ids, so it can never collide with the Document plan key. Readiness targets (`plan.Target` embeds `mapping.Id`) and receipts stay distinct, and `_plans` (the Document LRU) is never written for a Columns entity.
- **Lifetime.** `DataService` caches repositories. If a repository is evicted, its successor binds again with one catalog read. That is acceptable.

## 3. Probe plan

`RelationalColumnsMapping.Probe(Type entityType, string source, StorageAddress address)` returns a
`MappingPlan` holding **only** the key binding:
- Binding id: `Key:{keyPath}->{declared key column ?? keyProperty.Name}`.
- Shape `Scalar`, no codec.
- `MappingIdentityDescriptor` over that one binding.
- Compiled with `MappingPlanCompiler.Compile`.

The probe exists only so an adapter can build its executor (SQLite, DuckDb, SqlServer and Firebird need
`plan.Dialect`; MySQL also passes `plan.Mapping`). It is never cached, never readied and never written through.
It uses the real source name. Its id differs from every real plan because its binding list holds only the key.

`CatalogTable(plan)` is implemented as:

```csharp
new RelationalTableDefinition(
    plan.Mapping.Container.Namespace.Count == 0
        ? (string.IsNullOrWhiteSpace(SchemaPolicy.DefaultSchema) ? "dbo" : SchemaPolicy.DefaultSchema)
        : string.Join('.', plan.Mapping.Container.Namespace),
    plan.Mapping.Container.Name, [], [])
```

This mirrors `RelationalSchemaOrchestrator.Plan` (`:108-114`) and `ResolveSchema` (`:455-456`) character for
character.

## 4. The binding record carried by the plan

`src/Koan.Data.Relational/Mapping/RelationalColumnsBinding.cs`:

```csharp
internal sealed class RelationalColumnsBinding
{
    public required string Container { get; init; }                        // catalog spelling
    public required IReadOnlyList<string> PrimaryKey { get; init; }        // catalog spelling, store order
    public required bool KeyGenerated { get; init; }
    public required bool KeyIntegral { get; init; }                        // TKey is an integral CLR type
    public required IReadOnlyDictionary<string, RelationalColumnTraits> Traits { get; init; } // by binding Id
    public required IReadOnlyList<string> UnmappedColumns { get; init; }   // catalog spelling
    public required IReadOnlyList<string> RequiredUnmapped { get; init; }  // NOT NULL, no default, not generated/projected
    public required IReadOnlyList<SchemaInvestigationFinding> Findings { get; init; }
    public required string Fingerprint { get; init; }                      // sha256 of "name|family|nullable|default|gen|proj;" in catalog order
    public bool InsertsRefused => RequiredUnmapped.Count != 0;
}

internal sealed record RelationalColumnTraits(
    string Column, RelationalColumnFamily Family,
    bool Equatable, bool Rangeable, bool Orderable, bool Aggregable, bool CollectionQueryable,
    string? Caveat);
```

The `RelationalEntityPlan` addition (internal, set once before publication):

```csharp
internal RelationalColumnsBinding? Columns { get; private set; }
internal void AttachColumns(RelationalColumnsBinding binding)
{
    if (Columns is not null) throw new InvalidOperationException("Columns binding is attached once.");
    Columns = binding;
}
```

## 5. Column-resolution algorithm (`RelationalColumnsMapping.Resolve`)

**Input:** a `RelationalColumnsRequest` with these fields:
- `EntityType`, `KeyType`, `Source`, `Address`;
- `RelationalTableShape? Catalog`;
- `RelationalForeignValueRules Rules`;
- `bool JsonTextQueryable`;
- `DataSubjectScope Scope`. This is the verified return type of `DataScopePlan.For(Type)` (`DataScopePlan.cs:30`), used as `Scope.For(typeof(TEntity))` in `SqliteRepository.ValidateDeclaredMapping` (`:98-104`);
- `bool ReportMode`.

**Output:** a `RelationalColumnsResolution`:

```csharp
internal sealed record RelationalColumnsResolution(
    MappingPlan? Mapping, RelationalColumnsBinding? Binding,
    IReadOnlyList<SchemaPropertyBinding> Properties, IReadOnlyList<SchemaPhysicalColumn> Columns,
    IReadOnlyList<SchemaInvestigationFinding> Findings, string? SuggestedEntitySource);
```

**Modes:**
- In non-report mode, the **first** refusal-severity finding throws `SchemaMismatchException` carrying every refusal found so far as `RelationalSchemaFinding { Code = ... }` (`Kind = Drift`, `Corrective = true`). The table is `CatalogTable`, and `ddlAllowed` is `false`.
- In report mode, nothing throws. Everything is collected, and `Mapping`/`Binding` are null whenever any refusal exists.

The notation below:
- `Cols` is the catalog's column names, taken from `Catalog.Columns.Keys` in the stored spelling.
- `State(c)` is `Catalog.Columns[c]`, which may be null.
- `Fold(s)` is `s` with `_` and spaces removed, then `ToLowerInvariant()`.

### Rules, numbered

**R1. Table.** `Catalog is null` gives `table-absent` (refusal). Stop.

**R2. Entity-level refusals**, all evaluated so that report mode lists all of them:
- `ManagedFieldRegistry.ForType(EntityType).Count != 0 || Scope.HasLogicalFields` gives `managed-fields-unsupported`, naming each managed field's storage name.
- `EntityRootDescriptor.TryFor(EntityType, out var d) && (d.IsVariant || EntityTypeCatalog.HasVariants(d.RootType))` gives `polymorphism-unsupported`.
- Any property with `TtlAttribute`, or the type or a property with `ExpiresAfterAttribute` (both verified in `Koan.Data.Abstractions.Annotations`), gives `ttl-unsupported`.
- These two are evaluated **after** R16 compiles the plan, from the compiled plan rather than from attribute guessing:
  - `plan.Lexical is not null` gives `lexical-unsupported`;
  - `plan.Indexes.Any(i => i.Required && !i.Primary)` gives `required-index-unsupported`.
  - Non-required declared indexes are kept, never built, and reported as Unverified by the orchestrator (§03b).

**R3. Key property.** Use `[Identifier]`, else `Id`, with the same lookup as `MappingPlanCompiler.Convention:21-25`.

**R4. Primary key.** Let `Pk = Catalog.Identity`.
- `Pk.Count == 0` gives `no-primary-key`.
- `Pk.Count > 1` gives `composite-key` (correction: "declare an explicit map with CompositeKey").

**R5. Key column**, first match wins:
- a. Declared (`ProjectionResolver.TryExplicitColumnName(key)`): Ordinal match in `Cols`, else a unique OrdinalIgnoreCase match. Otherwise `key-unresolved` (no fallback, because a declaration is a promise).
- b. `key.Name` through tiers T1–T3 (R7).
- c. `Fold(EntityType.Name + key.Name)` matched by T3 only (for example `Customer` + `Id` gives `customerid`, which matches `customer_id` / `CustomerID`).
- d. `Pk[0]` (Rule `primary-key`).

Afterwards:
- If the resolved column is not `Pk[0]` (OrdinalIgnoreCase), raise `key-not-primary`.
- If `State(col)` has `Family` incompatible with `KeyType` per the §6 table, raise `key-type-mismatch`.

**R6. Key generation.**
- `KeyGenerated = State(col)?.IsGenerated == true`.
- If `KeyGenerated` and `KeyType` is not integral (`byte`..`ulong`), raise `generated-key-type`.
- Key binding: `Generation = KeyGenerated ? MappingGeneration.Provider : MappingGeneration.Application`, `Direction = ReadWrite`.
- `KeyIntegral = KeyType` is integral.

**R7. Name tiers (T1–T3)** for one candidate name `n` over `Cols` minus already-claimed columns:
- **T1** Ordinal equality.
- **T2** OrdinalIgnoreCase equality.
- **T3** `Fold(c) == Fold(n)` (Ordinal on folded strings).

Take the first tier that yields any candidate:
- exactly one candidate binds, with Rule `exact` / `case` / `fold`;
- two or more give `ambiguous-column`, naming the property and every candidate (Postgres can hold both `"Email"` and `email`).

**R8. Persisted properties.**
- Included: `EntityType.GetProperties(Instance | Public)` where `GetIndexParameters().Length == 0`, `GetMethod is not null`, and `ProjectionResolver.IsExcludedFromStorage(p)` is false.
- Order: `DeclarationOrder.Of(p)`. Never `MetadataToken`.
- The key property is excluded.
- A property with `SetMethod is null` is reported `NotPersisted` and is not bound.

**R9. Each persisted property `p`:**
- a. Declared: Ordinal, else a unique OrdinalIgnoreCase match (Rule `declared`). Otherwise `declared-column-absent`. No further tiers.
- b. Otherwise T1–T3 on `p.Name`.
- c. Otherwise each prior name `EntityShape.For(EntityType).RenamedAliases.Where(a => a.PropertyName == p.Name).SelectMany(a => a.PriorNames)`, in declaration order, through T1–T3. The first single hit binds: Rule `renamed-from`, state `BoundByAlias`, and an Info finding `renamed-from`.
  - The canonical name always beats a prior name. If both columns exist, the canonical one binds and the prior one becomes unmapped (it blocks Cutover unless acknowledged, §06).
- d. Otherwise `unresolved-property` (refusal). Its Detail lists the tried names. Its Correction offers `[Column("<nearest>")]`, where nearest is up to 3 unclaimed columns whose `Fold` contains or is contained in `Fold(p.Name)`, plus `[NotMapped]`.

**R10. One claim per column.** A column matched by two properties, or by the key and a property, gives `duplicate-column`, naming both.

**R11. Value choice.** Call `Choose(p.PropertyType, State(col), Rules, JsonTextQueryable, classified: p.IsDefined(typeof(ClassifiedAttribute), true))` (§6). It returns `(Shape, Codec?, Traits)` or a refusal code (`type-incompatible` and the specific codes in §6).

"Complex or collection" means `!IsScalarValue(type)`. `IsScalarValue` is a private static in `RelationalColumnsMapping` that copies **verbatim** the predicate of the private `MappingPlanCompiler.IsScalar` (`MappingPlanCompiler.cs:366-374`), together with `IsCollection` (`:375-381`). It must agree exactly: `ValidateBinding` (`:214-217`) rejects a Scalar binding of a type it considers complex when the binding has no codec.

**R12. Read-only columns.**
- When `State(col)?.IsGenerated == true || State(col)?.IsProjected == true` for a non-key column, the binding is `Direction = ReadOnly, Generation = Provider` (hydrated, never written; `MappingPlan._writeBindings`, `MappingPlan.cs:34-37`, already excludes it).
- Add an Info finding `column-store-computed`.

**R13. Binding descriptors.**
- Scalar: `new MappingBindingDescriptor($"Column:{p.Name}->{col}", MappingPath.Of(p.Name), MappingRole.Property, p.PropertyType, new PhysicalPath(col), Shape, direction, generation, MappingAuthority.Canonical, codec)`.
- JSON-value Object: `$"Object:{p.Name}->{col}"` with `MappingValueShape.Object`, no codec, and a non-nested `PhysicalPath(col)`. These are the same descriptors the explicit `.Object(col)` builder produces.
- Every physical name is the **catalog spelling**.

**R14. Unmapped columns.** `Cols` minus the claimed columns.
- `RequiredUnmapped` = those with `State.Nullable == false && State.HasDefault == false && !State.IsGenerated && !State.IsProjected`.
- `HasDefault == null` on a NOT NULL unmapped column gives a Warning `column-default-unknown`, and the column is **not** fenced, because the store will fail loudly rather than Koan refusing falsely.
- Every unmapped column gets an Info finding `column-unmapped`. Its correction is a suggested property (§05 suggestion rule).

**R15. Nullability.** A non-nullable value-type property on a `Nullable == true` column gives a Warning `nullable-mismatch`. A NULL row then fails loudly as a `MappingValueException` from `HydrateWithReceipt` (existing wrap at `MappingPlan.cs` "The physical value could not be assigned.").

**R16. Compile.**

```csharp
MappingPlanCompiler.Compile(new MappingDescriptor(
    Source, EntityType, Address,
    new MappingIdentityDescriptor(MappingPath.Of(key.Name), key.PropertyType, [keyBinding]),
    [keyBinding, ..propertyBindings]))
```

The constructor call shape is copied from `RelationalManagedMapping.Compile` (`:38-43`). Wrap `MappingCompilationException` as a `type-incompatible` refusal naming the member.

**R17. Fingerprint and suggestion.** Compute `Fingerprint`, and in report mode `SuggestedEntitySource` (§05).

## 6. Value-conversion table (`Choose`): CLR type × column family

**Notation:**
- `F` is `State?.Family ?? Unknown`. `E` is the CLR type with `Nullable<>` unwrapped.
- **pass** means no codec: the CLR value goes to the driver untouched, because foreign plans skip `EncodeScalar` (§03b).
- Enum without a codec still goes through `MappingBindingPlan.Encode`'s name formatting (`MappingBindingPlan.cs:42`).

**Traits:** Eq = Equatable, Rg = Rangeable, Or = Orderable, Ag = Aggregable (Sum/Avg/Min/Max).

**Dialect families:**
- SQLite: `Rules.DriverWritesTextScalars = true`.
- Npgsql (Postgres, Cockroach): `TimestampTzRequiresUtc = true`.
- DuckDb, MySql, SqlServer, Firebird: neither.

| E | F accepted | Shape / codec | Traits | Refused F (code) |
|---|---|---|---|---|
| string | Text, Json, Unknown | Scalar, pass | Eq Rg Or Ag(Min/Max only) | Integer/Real/Decimal/Boolean/Binary/Uuid/temporal (`type-incompatible`) |
| string + `[Classified]` | Text, Json, Unknown | Scalar, pass (ciphertext from the existing transform) | Eq only; Caveat `classified-foreign-readers` | any other F (`classified-requires-text`) |
| bool | Boolean, Unknown | pass | Eq | Text, Real, Binary (`type-incompatible`) |
| bool | Integer | codec `bool-integer`: encode `true→1L,false→0L`; decode `0→false, 1→true`, any other value throws `InvalidCastException` | Eq | — |
| sbyte…ulong | Integer, Decimal, Unknown | pass | Eq Rg Or Ag | Real, Text, others (`type-incompatible`) |
| float, double | Real, Decimal, Unknown | pass | Eq Rg Or Ag | Integer, Text (`type-incompatible`) |
| decimal | Decimal, Unknown | pass | Eq Rg Or Ag | — |
| decimal | Real | pass; Caveat `decimal-on-real` (15 significant digits) | Eq Rg Or Ag | — |
| decimal | Text | when `DriverWritesTextScalars`: pass (driver text form); else refuse | Eq only; Caveat `text-scalar-driver-form` | Text on non-SQLite (`text-scalar-unsupported`), Integer (`type-incompatible`) |
| enum | Integer, Decimal | codec `enum-integer` (underlying value; `PhysicalType long`; decode `Enum.ToObject(type, Convert.ToInt64(v))`; an undefined value without `[Flags]` throws `InvalidCastException`). A codec disables the Rank CASE (`SqlFilterTranslator.Compare :289`, `RelationalEnumOrder.Read`) | Eq Rg Or | — |
| enum | Text | no codec (Koan name via `EnumStorageEncoding`; Rank CASE keeps declared order) | Eq Rg Or | — |
| enum | Unknown, others | — | — | `enum-storage-unknown` / `type-incompatible` |
| Guid | Uuid | pass | Eq | Binary (`guid-binary-unsupported`) |
| Guid | Text | `DriverWritesTextScalars` ? pass (Microsoft.Data.Sqlite writes upper "D") : codec `guid-text` (lower "D" string; decode `Guid.Parse`) | Eq; Caveat `guid-text-form` | — |
| Guid | Unknown | pass | Eq | — |
| DateTime | Timestamp, Unknown | pass | Eq Rg Or Ag(Min/Max) | Integer (`temporal-integer-ambiguous`) |
| DateTime | TimestampTz | `TimestampTzRequiresUtc` ? codec `datetime-utc` (encode: Local→`ToUniversalTime()`, Unspecified→`SpecifyKind(Utc)`; decode passthrough) : pass | Eq Rg Or Ag(Min/Max) | — |
| DateTime | Date | pass; Caveat `date-drops-time` | Eq Rg Or | — |
| DateTime | Text | `DriverWritesTextScalars` ? pass (driver `yyyy-MM-dd HH:mm:ss.FFFFFFF`, lexically ordered) : refuse | Eq Rg Or Ag(Min/Max) | Text on non-SQLite (`text-scalar-unsupported`) |
| DateTimeOffset | TimestampTz | `TimestampTzRequiresUtc` ? codec `dto-utc` (encode `ToUniversalTime()`; decode `DateTime`(Utc)→DTO, DTO passthrough) : pass | Eq Rg Or Ag(Min/Max) | — |
| DateTimeOffset | Timestamp | codec `dto-naive-utc` (encode `DateTime.SpecifyKind(v.UtcDateTime, Unspecified)`; decode `new DateTimeOffset(DateTime.SpecifyKind(dt, Utc))`); Caveat `naive-timestamp-utc` | Eq Rg Or Ag(Min/Max) | — |
| DateTimeOffset | Text | `DriverWritesTextScalars` ? pass (driver `yyyy-MM-dd HH:mm:ss.FFFFFFFzzz`) : refuse | **none** (an instant spans offset renderings; EF Core SQLite refuses too) | non-SQLite Text (`text-scalar-unsupported`) |
| DateTimeOffset | Unknown | pass | Eq Rg Or | — |
| DateOnly | Date, Timestamp | codec `dateonly-datetime` (encode `ToDateTime(TimeOnly.MinValue)`; decode DateTime→`FromDateTime`, DateOnly passthrough, string→`DateOnly.Parse` invariant) | Eq Rg Or Ag(Min/Max) | — |
| DateOnly | Text | `DriverWritesTextScalars` ? pass (`yyyy-MM-dd`) : refuse | Eq Rg Or Ag(Min/Max) | — |
| TimeOnly | Time | codec `timeonly-timespan` (encode `ToTimeSpan()`; decode TimeSpan→`FromTimeSpan`, TimeOnly passthrough, string→`TimeOnly.Parse`) | Eq Rg Or Ag(Min/Max) | — |
| TimeOnly | Text | `DriverWritesTextScalars` ? pass : refuse | Eq Rg Or Ag(Min/Max) | — |
| TimeSpan | Time, Interval, Unknown | pass | Eq Rg Or Ag(Min/Max) | Integer (`timespan-unit-ambiguous`) |
| TimeSpan | Text | `DriverWritesTextScalars` ? pass : refuse | Eq only | — |
| byte[] | Binary, Unknown | pass (DuckDb `ReadColumnValue` already drains streams) | Eq | others (`type-incompatible`) |
| complex or collection (not `IsScalar`) | Json | **Object** binding (canonical, non-root) | collection operators when the element type is string/number/bool/Guid (`CollectionQueryable`) | — |
| complex or collection | Text | `JsonTextQueryable` ? Object binding : Scalar + codec `json-text` (serialize/deserialize through `RelationalStructuredValueCodec`; `PhysicalType string`) | Object: as Json row. JsonText: none | — |
| complex or collection | Unknown | Scalar + codec `json-text` | none | others (`type-incompatible`) |
| char, Half, BigInteger, Uri, or any other | — | — | — | `type-incompatible` (correction: an explicit `Map<T>` with a codec) |

**Row rules not visible in the table:**
- `DuckDb` TIMESTAMPTZ with `pass` is **UNVERIFIED**: does DuckDB.NET bind `DateTimeOffset` parameters? `DuckDbColumnsNativeTypesSpec` settles it.
  - If it does not, WP4 sets `DuckDbDialect.ForeignValues = new() { TimestampTzRequiresUtc = true }`, so DuckDb takes the `dto-utc` codec, whose output is also a DateTimeOffset.
  - If DuckDB.NET rejects DateTimeOffset entirely, WP4 adds a third rule flag. **Do not guess:** the spec decides.
- Objects in JSON columns are written through `RelationalStructuredValueCodec` with Koan's document converters (DATA-0100 forms inside the JSON). A JSON value another writer stored is read leniently.
  - Nested scalar filters are never pushed (`RelationalFilterSupport.NestedPaths = false`), so the in-memory floor compares CLR values and stays correct.
  - Collection operators are allowed only for string/number/bool/Guid elements (enum and temporal elements: `json-collection-element-unsupported`).
  - Report Info `json-member-koan-encoding`.
- `Ag(Min/Max)` means Sum/Avg are refused (`aggregate-unsupported`) and only Min/Max/Count are allowed.
- Count is always allowed.

**Codec classes** live in `src/Koan.Data.Relational/Mapping/RelationalColumnCodecs.cs`:
- One `internal sealed class` per row kind, implementing `IDataMappingCodec`.
- Each is non-generic and constructed with the exact property type (nullable included), so `LogicalType == binding.LogicalType`. `MappingPlanCompiler.ValidateBinding` (`:222-224`) throws otherwise.
- `Id = $"koan.relational.columns.{kind}.v1"`, and `CanEncode = CanDecode = true`.
- `Encode(null) => null`. `Decode(null)` returns null for a nullable logical type; otherwise it throws `InvalidCastException`, which `HydrateWithReceipt` wraps.
- No `Expression.Compile`, no reflection beyond `Enum.ToObject`/`Enum.GetUnderlyingType`.

**Core read conversions** go in `src/Koan.Data.Core/Mapping/Runtime/MappingValueConversion.cs`. Add these before the final `IConvertible` fallback. Every one of them throws `InvalidCastException` today, so no existing behaviour changes:
- `DateTime` → `DateTimeOffset`: Kind Utc or Unspecified gives offset 0; Kind Local gives the local offset.
- `DateTime` → `DateOnly`.
- `TimeSpan` → `TimeOnly`.
- `DateTimeOffset` → `DateTime`: `UtcDateTime`.

They must go **before** the line `if (value is IConvertible && typeof(IConvertible).IsAssignableFrom(effective))`, because DateTime is `IConvertible`.

## 7. Report mode reuse

`RelationalSchemaInvestigator` (§05) calls `Resolve` with `ReportMode: true`, both for Columns entities and as a
**dry run** for Document entities. The binder and the investigator therefore can never disagree: they are the
same function.
