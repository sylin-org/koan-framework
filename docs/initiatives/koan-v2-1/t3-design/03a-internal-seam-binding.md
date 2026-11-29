---
type: GUIDE
domain: framework
title: "T3 implementation contract 03a - internal seam: policy, binding and codecs"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a and T3b under accepted DATA-0183; not implemented; anchors verified at 0aae5ab73
---

# 03a - Internal seam: storage policy, catalog binding, name resolution and codecs

Every relational type here is `internal` to `Koan.Data.Relational` unless stated otherwise;
`Koan.Data.Relational.Tests` has `InternalsVisibleTo` (`Koan.Data.Relational.csproj:21`). Line numbers are taken at
0aae5ab73 (its `src/` is identical to e00856c11); other workers edit the tree concurrently, so the **member name is the
anchor** and the line is a hint.

## 1. Storage policy resolution [T3a] (`src/Koan.Data.Core/Storage/EffectiveStoragePolicy.cs`)

### 1.1 `EffectiveStoragePolicy.Resolve(Type entityType, DataSourcePlan? source)`

```csharp
var own = entityType.GetCustomAttribute<StorageAttribute>(inherit: false);          // ADR rule 1 (trap 1)
var framework = entityType.IsDefined(typeof(FrameworkEntityAttribute), inherit: false);
var name = source?.Source ?? DataSourcePlan.Default.Source;
```

**Layout, first match wins:**

| # | Condition | Layout | Reason (`StoragePolicyCodes`) |
|---|---|---|---|
| L1 | `framework && source?.Layout is not null` | `own?.Layout ?? Document` | `LayoutShielded` |
| L2 | `source?.Layout is { } s` | `s` | `s == Columns ? LayoutSourceColumns : LayoutSourceDocument` |
| L3 | `own?.Layout == StorageLayout.Columns` | `Columns` | `LayoutEntityColumns` |
| L4 | otherwise | `Document` | `LayoutDefault` |

An explicit `Document` on the attribute is indistinguishable from the enum default and therefore lands in L4.

**Read-only, first match wins (ruling Q2):**

| # | Condition | ReadOnly | Reason |
|---|---|---|---|
| R1 | `source?.Access == DataSourceAccess.ReadOnly` | `true` | `ReadOnlyAccess` (the ceiling; nothing loosens it) |
| R2 | `framework && source?.EntityReadOnly is not null` | `own?.ReadOnly ?? false` | `ReadOnlyShielded` |
| R3 | `source?.EntityReadOnly is { } r` | `r` | `r ? ReadOnlySource : WritableSource` |
| R4 | `own?.ReadOnly == true` | `true` | `ReadOnlyEntity` |
| R5 | otherwise | `false` | `WritableDefault` |

`Source = name`. The function is pure and allocation-light; it is not memoized because every caller is already cached
(the pipeline per route, the relational repository per (entity, source)).

### 1.2 `EntityStoragePolicies.For(Type)` and `Data<TEntity, TKey>.StoragePolicy`

**The outward policy is pure: it never constructs a repository.** Repository construction is the readiness activation
boundary (`DataService.CreateRepository`, `DataService.cs:114-124`, `ObserveSourcePlan`/`ObserveParticipation`), so a
policy read through `Data<,>.Repo` would make `client.mjs`, OpenAPI and MCP `tools/list` activate the route of every exposed
Entity. The policy is therefore resolved from the pure route decision, the same inputs `DataService` hands the pipeline:

```csharp
public static EffectiveStoragePolicy For(Type entityType)
{
    ArgumentNullException.ThrowIfNull(entityType);
    var descriptor = EntityRootDescriptor.For(entityType);            // a family variant takes its root's policy
    if (descriptor.IsVariant) RefuseVariantDeclaration(entityType);   // F0e (04 section 3); internal static
    var root = descriptor.RootType;
    var registry = AppHost.GetRequiredService<DataSourceRegistry>(PolicyOperation); // throws KoanHostContextException without a host
    var services = AppHost.Current!;
    var binding = AdapterResolver.ResolveDecisionForEntity(root, services, registry).Binding
        ?? throw new InvalidOperationException("The resolved Data route did not carry an operation binding.");
    return EffectiveStoragePolicy.Resolve(root, binding.Plan);
}
```

- `EntityStoragePolicies` (`Storage/EntityStoragePolicies.cs`, Core, so it may call the internal `AdapterResolver`):
  `private const string PolicyOperation = "entity storage policy";`. `AdapterResolver.ResolveDecisionForEntity(Type,
  IServiceProvider, DataSourceRegistry)` (`AdapterResolver.cs:27`) is pure: it reads `EntityContext.Current`, the source
  registry and the provider catalog and observes nothing, which is why `DataService.DemandForEntity` (`:224-229`) and the
  cascade route walk (`EntityInterceptorPipeline.Mutations.cs:1193`) already use it. It honours the ambient `EntityContext`,
  so after a DATA-0111 cutover the new default route's plan answers (ruling Q2, "resolved against the active default
  route"). The enforcing pipeline computes `EffectiveStoragePolicy.Resolve(typeof(TRoot), binding.Plan)` from the same
  decision (below), so outward and enforced policies are one function of one route decision. `AppHost`
  (`src/Koan.Core/Hosting/App/AppHost.cs:24`, `GetRequiredService<T>(string)` at `:46`) is the accessor `Data.cs:34` uses.
  No cache: `Resolve` is pure and allocation-light, and the route decision is the one `GetRepository` already makes on
  every call.
- **Entity families.** A variant (`EntityRootDescriptor.For(type).IsVariant`, `Polymorphism/EntityRootDescriptor.cs:32`) has
  no pipeline of its own: `DataService.GetRepository` returns `EntityVariantRepository<TRoot, TVariant, TKey>`
  (`DataService.cs:77-84`), which delegates every write to the root's pipeline (`EntityVariantRepository.cs:17-30`). Its
  policy is therefore the root's, on the root's route; trap 1's `inherit: false` applies only to an Entity that is its own
  root (it derives from an **abstract** base). A variant that declares its own `[Storage(Layout = ...)]` other than
  `Document`, or `[Storage(ReadOnly = true)]`, is refused: `RefuseVariantDeclaration(Type)` (internal static) reads
  `GetCustomAttribute<StorageAttribute>(inherit: false)` and throws the F0e text when `own.Layout != StorageLayout.Document
  || own.ReadOnly`. The same check runs at startup over every discovered variant (section 1.3), so the failure is a boot
  failure; `For` repeats it so a host without `Start` (unit hosts) still refuses.
- `Data<TEntity, TKey>.StoragePolicy` (new partial `Data.StoragePolicy.cs`) is `=> EntityStoragePolicies.For(typeof(TEntity));`.
  There is no `EntityShape.StoragePolicyUntyped` and no `IEntityTransitionOps` member: `For` needs no `TKey`, so no
  generic dispatch and no `MakeGenericType` is involved.
- The pipeline (`Pipeline/Interceptors/EntityInterceptorPipeline.cs`) gains `internal EffectiveStoragePolicy StoragePolicy { get; }`.
  Its internal constructor gains a trailing parameter `EffectiveStoragePolicy? storagePolicy = null` (the constructor is
  `internal`, so the public-member optional-parameter law is not engaged; every existing argument is already optional);
  `StoragePolicy = storagePolicy ?? EffectiveStoragePolicy.Resolve(typeof(TEntity), _sourcePlan)`.
- `DataService.CreateRepository` (`DataService.cs:104-160`) computes the policy once, passes it, and records the facts
  of 04 section 9 through `Storage/StorageFacts.cs` (internal static) when `!policy.IsDefault`, and the
  `LayoutNotApplicable` fact when `policy.Layout == Columns` and
  `!DataCaps.Describe(repo, repo.GetType().Name).Has(DataCaps.Schema.ColumnsLayout)` (logging one Information line
  through the existing logger factory). It also passes `repo as IStoreGeneratedIdentity` (section 3.3).

### 1.3 Framework-entity shielding and the startup failures [T3a] (ADR rule 2, trap 2)

- `[FrameworkEntity]` is applied to the 44 Entity types enumerated in [08](08-work-packages.md) (every concrete Entity
  a Koan package declares under `src/` at 0aae5ab73, found with
  `git grep -nE "(class|record) \w+.*:\s*(Entity|StorageEntity)\b" -- 'src/*.cs'`).
- **Outbox** (`Initialization/KoanDataCoreModule.cs`, `Start`, beside `EnsureOutboxBootReadyAsync` at `:80`): when
  `OutboxOptions.Mode != OutboxMode.Disabled`, the default binding's adapter is an `IHeldTransactionProvider` (the same
  predicate as `:89-91`), and `Data<KoanOutboxEntry, string>.StoragePolicy.ReadOnly`, throw the 04 section 3 text. Run it
  **before** `EnsureOutboxBootReadyAsync` and **outside** its `catch` (`:99`), which swallows every exception.
- **Jobs** (`KoanJobsModule.Start`, new override): resolve `IJobLedger`; when it is `RoutingJobLedger` or `DataJobLedger`
  (the predicate `JobWorkerService.cs:125` uses), enter `JobsStorageScope.Enter()` (`JobDataRoute.cs`) and read
  `Data<JobRecord, string>.StoragePolicy`; when `ReadOnly`, throw the 04 section 3 text.
- Because R2 shields framework entities from the overlay key, both failures fire only on `Access=ReadOnly` (R1).
- **Variant declarations** (`KoanDataCoreModule.Start`, first, before the outbox check): over
  `KoanRegistry.GetDiscoveredImplementors(typeof(IEntity))` (`src/Koan.Core/Hosting/Registry/KoanRegistry.cs:96`) filtered
  `IsClass && !IsAbstract && !ContainsGenericParameters` (the filter of `DataApplicationManifest.cs:47-48`), every type whose
  `EntityRootDescriptor.For(type).IsVariant` goes through `EntityStoragePolicies.RefuseVariantDeclaration` (internal), which
  throws F0e. Reflection here is `GetCustomAttribute` only. The outbox and jobs checks read `Data<,>.StoragePolicy`, which is
  pure (section 1.2), so neither activates a route at startup.

### 1.4 Source keys [T3a] (`src/Koan.Data.Core/DataSourceRegistry.cs`, `Infrastructure/ConfigurationConstants.cs`)

- `ConfigurationConstants.Sources` gains `public const string Layout = "Layout";` and `public const string ReadOnly = "ReadOnly";`.
- `IsFrameworkSourceKey` (`:410-415`) gains both, so neither reaches `DataSourcePlan.Settings`.
- `DiscoverFromConfiguration` (`:94-150`) reads, beside `access`:
  `var layout = ReadOptionalPolicyValue<StorageLayout>(sourceConfig, ConfigurationConstants.Sources.Layout);` and
  `var entityReadOnly = ReadOptionalBoolean(sourceConfig, ConfigurationConstants.Sources.ReadOnly);`, then registers
  `new SourceDefinition(...) { Layout = layout, ReadOnly = entityReadOnly }`.
- `ReadOptionalPolicyValue<T>` (new private static, beside `ReadPolicyValue` at `:398`) returns `T?`: null when blank,
  otherwise the same `Enum.TryParse(..., ignoreCase: true)` plus `Enum.IsDefined` rule and the same exception text.
  `ReadOptionalBoolean` returns `bool?` via `bool.TryParse` and throws the text of 04 section 3.
- `CompilePlan` (`:376-396`) sets `new DataSourcePlan(...) { Layout = source?.Layout, EntityReadOnly = source?.ReadOnly }`.

## 2. Relational layout decision [T3a] (`src/Koan.Data.Relational/Mapping/RelationalLayoutDecision.cs`)

```csharp
internal sealed record RelationalLayoutDecision(StorageLayout Layout, string ReasonCode, EffectiveStoragePolicy Policy)
{
    internal static RelationalLayoutDecision Decide(Type entityType, DataSourcePlan source, MappingPlan? declared)
    {
        var policy = EffectiveStoragePolicy.Resolve(entityType, source);
        return declared is not null
            ? new(StorageLayout.Document, StoragePolicyCodes.LayoutExplicitMap, policy)
            : new(policy.Layout, policy.LayoutReason, policy);
    }
}
```

The relational spine decides nothing but the explicit-map rule; the policy is the one owner. There is no
`ValidateConfiguration`: an invalid `Layout` value fails in `DataSourceRegistry` (section 1.4).

**Constructor wiring** (`RelationalRepositoryBase` constructor, after `DeclaredMapping` at `:64`):

```csharp
_layout = RelationalLayoutDecision.Decide(typeof(TEntity), sourcePlan, DeclaredMapping);
EffectiveLayout = _layout.Layout;
SchemaPolicy = (schemaPolicy ?? throw new ArgumentNullException(nameof(schemaPolicy))) with
{
    TableOwnership = DeclaredMapping is not null ? RelationalTableOwnership.Unspecified
        : _layout.Layout == StorageLayout.Columns ? RelationalTableOwnership.Foreign
        : RelationalTableOwnership.Framework
};
```

`SchemaPolicy` keeps its get-only declaration (`:79`). All six adapters pass the base `SchemaPolicy` to the orchestrator,
so ownership reaches it with no adapter edit. A repository is per (entity, source), so the decision is immutable.

## 3. The plan accessor [T3a]

### 3.1 Fields

```csharp
private readonly RelationalLayoutDecision _layout;
private readonly SemaphoreSlim _bindGate = new(1, 1);
private volatile RelationalEntityPlan<TEntity, TKey>? _columnsPlan;   // set once; never replaced
```

### 3.2 `Plan()` and `BoundPlan(ct)`

`Plan()` (`:306-322`) changes only at its top:

```csharp
if (_layout.Layout == StorageLayout.Columns)
{
    if (!string.IsNullOrWhiteSpace(EntityContext.Current?.Partition)) throw PartitionRefusal();   // F4
    return _columnsPlan ?? throw new InvalidOperationException(
        $"Koan defect: the Columns binding for '{typeof(TEntity).FullName}' on source '{SourcePlan.Source}' " +
        "was read before it was bound. Every operation must obtain its plan through BoundPlan.");
}
```

```csharp
protected ValueTask<RelationalEntityPlan<TEntity, TKey>> BoundPlan(CancellationToken ct)
{
    if (_layout.Layout != StorageLayout.Columns) return ValueTask.FromResult(Plan());
    if (!string.IsNullOrWhiteSpace(EntityContext.Current?.Partition)) throw PartitionRefusal();
    var bound = _columnsPlan;
    return bound is not null
        ? ValueTask.FromResult(bound)
        : new ValueTask<RelationalEntityPlan<TEntity, TKey>>(BindColumns(ct));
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
            SchemaPolicy.Matching, ReportMode: false));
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
- **Ambient transaction units.** `DescribeCatalog` runs on the unit's connection when one is ambient, as SQLite's and
  DuckDb's `Describe` already do.
- **Cache identity.** The bound plan's `Mapping.Id` comes from `MappingPlanCompiler.Identify` over physical names and
  codec ids, so it never collides with the Document plan; `_plans` (the Document LRU) is never written for Columns.
- **Lifetime.** If `DataService` evicts a repository, its successor binds again with one catalog read.

### 3.3 Store-generated identity (ADR rule 5, trap 5)

```csharp
public async ValueTask<bool> IdentityIsStoreGenerated(CancellationToken ct)
{
    if (DeclaredMapping is not null) return DeclaredMapping.Identity.IsGenerated;
    if (_layout.Layout != StorageLayout.Columns) return false;
    return (await BoundPlan(ct).ConfigureAwait(false)).Columns!.KeyGenerated;
}
```

The pipeline consults it (03b section P3). `IdentityWriteStamp` needs no edit: `EntityShape.BuildEnsureIdentity`
(`:1241-1271`) stamps only `string` and `Guid` keys, and R6 below refuses a store-generated non-integral key, so a
store-generated key is never stamped. `SqliteColumnsGeneratedKeySpec` pins this.

## 4. Probe plan and catalog table [T3a]

`RelationalColumnsMapping.Probe(Type entityType, string source, StorageAddress address)` returns a `MappingPlan`
holding only the key binding (`Key:{keyPath}->{declared key column ?? keyProperty.Name}`, `Scalar`, no codec), compiled
with `MappingPlanCompiler.Compile`. It exists so an adapter can build its executor; it is never cached, readied or
written through.

`CatalogTable(plan)`:

```csharp
new RelationalTableDefinition(
    plan.Mapping.Container.Namespace.Count == 0
        ? (string.IsNullOrWhiteSpace(SchemaPolicy.DefaultSchema) ? "dbo" : SchemaPolicy.DefaultSchema)
        : string.Join('.', plan.Mapping.Container.Namespace),
    plan.Mapping.Container.Name, [], [])
```

This mirrors `RelationalSchemaOrchestrator.Plan` (`:107-114`) and `ResolveSchema` (`:455-456`).

## 5. The binding record [T3a] (`Mapping/RelationalColumnsBinding.cs`)

```csharp
internal sealed class RelationalColumnsBinding
{
    public required string Container { get; init; }                          // catalog spelling
    public required IReadOnlyList<string> PrimaryKey { get; init; }          // catalog spelling, store order
    public required bool KeyGenerated { get; init; }
    public required bool KeyIntegral { get; init; }
    public required IReadOnlyDictionary<string, RelationalColumnTraits> Traits { get; init; }  // by binding Id
    public required IReadOnlyList<string> UnmappedColumns { get; init; }
    public required IReadOnlyList<string> RequiredUnmapped { get; init; }    // NOT NULL, no default, not generated/projected
    public required bool HasWritableColumn { get; init; }                    // any non-key write binding (or converter column)
    public required IReadOnlyList<SchemaInvestigationFinding> Findings { get; init; }
    public required string Fingerprint { get; init; }
    public IReadOnlySet<string> ClaimedProperties { get; init; } = new HashSet<string>(StringComparer.Ordinal);  // T3b
    public bool InsertsRefused => RequiredUnmapped.Count != 0;
    public string? RefuseOperator(MappingBindingPlan binding, FilterOperator op);   // 03b D12
    public string? RefuseField(FieldPath field);                                  // T3b: claimed property, else null
}

internal sealed record RelationalColumnTraits(
    string Column, RelationalColumnFamily Family,
    bool Equatable, bool Rangeable, bool Orderable, bool Aggregable, bool CollectionQueryable,
    string? Caveat);
```

`RelationalEntityPlan` addition (set once before publication):

```csharp
internal RelationalColumnsBinding? Columns { get; private set; }
internal void AttachColumns(RelationalColumnsBinding binding)
{
    if (Columns is not null) throw new InvalidOperationException("Columns binding is attached once.");
    Columns = binding;
}
```

## 6. Column resolution (`RelationalColumnsMapping.Resolve`) [T3a, R18 in T3b]

**Input** `RelationalColumnsRequest`: `EntityType`, `KeyType`, `Source`, `Address`, `RelationalTableShape? Catalog`,
`RelationalForeignValueRules Rules`, `bool JsonTextQueryable`, `DataSubjectScope Scope` (`DataScopePlan.For(Type)`,
`DataScopePlan.cs:30`), `RelationalSchemaMatchingMode Matching`, `bool ReportMode`.

**Output** `RelationalColumnsResolution(MappingPlan? Mapping, RelationalColumnsBinding? Binding,
IReadOnlyList<SchemaPropertyBinding> Properties, IReadOnlyList<SchemaPhysicalColumn> Columns,
IReadOnlyList<SchemaInvestigationFinding> Findings, string? SuggestedEntitySource)`.

**Modes.** Non-report mode throws `SchemaMismatchException` carrying every refusal found so far (each a
`RelationalSchemaFinding { Code = ... }`, `Kind = Drift`, `Corrective = true`, table = `CatalogTable`,
`ddlAllowed: false`). Report mode never throws and leaves `Mapping`/`Binding` null when any refusal exists.

Notation: `Cols` = `Catalog.Columns.Keys` (stored spelling); `State(c)` = `Catalog.Columns[c]`;
`Fold(s)` = `s` without `_` and spaces, `ToLowerInvariant()`.

- **R1 Table.** `Catalog is null` gives `table-absent`. Stop.
- **R2 Entity-level refusals** (all collected): managed fields (`ManagedFieldRegistry.ForType(EntityType).Count != 0 ||
  Scope.HasLogicalFields`) `managed-fields-unsupported`; a polymorphic family (`EntityRootDescriptor.TryFor` and
  `IsVariant || EntityTypeCatalog.HasVariants`) `polymorphism-unsupported`; `TtlAttribute` or `ExpiresAfterAttribute`
  `ttl-unsupported`. After R16 compiles: `plan.Lexical is not null` gives `lexical-unsupported`; a required non-primary
  index gives `required-index-unsupported`.
- **R3 Key property.** `[Identifier]`, else `Id` (the lookup of `MappingPlanCompiler.Convention`, `:21-25`).
- **R4 Primary key.** `Pk = Catalog.Identity`: empty gives `no-primary-key`; more than one gives `composite-key`.
- **R5 Key column**, first match: (a) declared (`ProjectionResolver.TryExplicitColumnName(key)`): Ordinal, else unique
  OrdinalIgnoreCase, else `key-unresolved`; (b) `key.Name` through T1-T3; (c) `Fold(EntityType.Name + key.Name)` by T3
  only; (d) `Pk[0]` (rule `primary-key`). Then a column that is not `Pk[0]` gives `key-not-primary`, and a family
  incompatible with `KeyType` per section 7 gives `key-type-mismatch`.
- **R6 Key generation (trap 5).** `KeyGenerated = State(col)?.IsGenerated == true` (for SQLite this includes the rowid
  alias, 03b L.1). `KeyGenerated` with a non-integral `KeyType` gives `generated-key-type`. Key binding:
  `Generation = KeyGenerated ? Provider : Application`, `Direction = ReadWrite`. `KeyIntegral` = `KeyType` is
  `byte`..`ulong`.
- **R7 Name tiers** for a candidate `n` over unclaimed `Cols`: T1 Ordinal; T2 OrdinalIgnoreCase; T3 `Fold(c) == Fold(n)`.
  The first tier with a candidate decides; two or more candidates give `ambiguous-column`.
- **R8 Persisted properties.** `GetProperties(Instance | Public)`, no index parameters, `GetMethod` present, not
  `ProjectionResolver.IsExcludedFromStorage`, ordered by `DeclarationOrder.Of(p)` (`src/Koan.Core/Reflection/DeclarationOrder.cs`;
  never `MetadataToken`), key excluded. No setter gives state `NotPersisted`. In T3b, a property in the converter's
  `ClaimedProperties` is removed here and reported `Converted`.
- **R9 Each persisted property** `p`: (a) declared: Ordinal, else unique OrdinalIgnoreCase (rule `declared`), else
  `declared-column-absent`; (b) T1-T3 on `p.Name`; (c) each prior name from
  `EntityShape.For(EntityType).RenamedAliases` (`EntityShape.cs:842`) through T1-T3: rule `renamed-from`, state
  `BoundByAlias`, Info `renamed-from`; the canonical name always beats a prior name; (d) `unresolved-property`, with up to
  three nearest unclaimed columns and `[NotMapped]` in the correction.
- **R10 One claim per column.** Two claimants give `duplicate-column`.
- **R11 Value choice.** `Choose(p, State(col), Rules, JsonTextQueryable)` (section 7; in T3b first section 8) returns
  `(Shape, Codec?, Traits)` or a refusal code. `IsScalarValue` copies `MappingPlanCompiler.IsScalar` (`:366-374`) and
  `IsCollection` (`:375-381`) verbatim.
- **R12 Read-only columns.** A non-key `IsGenerated` or `IsProjected` column binds `Direction = ReadOnly,
  Generation = Provider` with Info `column-store-computed`.
- **R13 Descriptors.** Scalar and JSON-value Object descriptors, with catalog-spelling physical names:

```csharp
new MappingBindingDescriptor($"Column:{p.Name}->{col}", MappingPath.Of(p.Name), MappingRole.Property, p.PropertyType,
    new PhysicalPath(col), shape, direction, generation, MappingAuthority.Canonical, codec);
new MappingBindingDescriptor($"Object:{p.Name}->{col}", MappingPath.Of(p.Name), MappingRole.Property, p.PropertyType,
    new PhysicalPath(col), MappingValueShape.Object, direction, generation, MappingAuthority.Canonical, codec: null);
```

- **R14 Unmapped columns.** `Cols` minus claimed (T3b: minus converter columns). `RequiredUnmapped` = NOT NULL, `HasDefault == false`,
  not generated, not projected. `HasDefault == null` on such a column gives Warning `column-default-unknown` and no fence.
  Each unmapped column gets Info `column-unmapped` with a suggested property ([05](05-investigation.md) section 4).
- **R15 Nullability.** A non-nullable value type on a nullable column gives Warning `nullable-mismatch`.
- **R15a Writable column (trap 8).** `HasWritableColumn` = any non-key binding with `Direction != ReadOnly` (T3b: or any
  converter `WriteColumns`). False gives Info `no-writable-column`; Save then refuses W6.
- **R16 Compile.** `MappingPlanCompiler.Compile(new MappingDescriptor(Source, EntityType, Address,
  new MappingIdentityDescriptor(MappingPath.Of(key.Name), key.PropertyType, [keyBinding]), [keyBinding, ..propertyBindings]))`
  (shape of `RelationalManagedMapping.Compile`, `:38-43`). `MappingCompilationException` becomes `type-incompatible`.
- **R17 Fingerprint and suggestion.** sha256 of `name|family|nullable|default|gen|proj;` in catalog order; in report mode
  `SuggestedEntitySource`.
- **Strict matching.** `Matching == Strict` promotes `nullable-mismatch`, `column-unmapped` and `column-default-unknown`
  to refusals.
- **R18 Row converter [T3b].** Section 9.

## 7. Automatic codec table (`Choose`, T3a): CLR type x column family

`F` = `State?.Family ?? Unknown`; `E` = CLR type with `Nullable<>` unwrapped. **pass** = no codec: the value reaches the
driver untouched, because foreign plans skip `EncodeScalar` (03b D11). Traits: Eq, Rg, Or, Ag (Sum/Avg/Min/Max);
`Ag(Min/Max)` means Sum/Avg refused. Count is always allowed. Rules: SQLite `DriverWritesTextScalars`; Npgsql
`TimestampTzRequiresUtc`; DuckDb, MySql, SqlServer, Firebird neither.

| E | F accepted | Shape / codec | Traits | Refused F (code) |
|---|---|---|---|---|
| string | Text, Json, Unknown | Scalar, pass | Eq Rg Or Ag(Min/Max) | others (`type-incompatible`) |
| string + `[Classified]` | Text, Json, Unknown | Scalar, pass (ciphertext from the existing transform) | **none** (trap 7: ciphertext is not deterministic); Caveat `classified-foreign-readers` | others (`classified-requires-text`) |
| bool | Boolean, Unknown | pass | Eq | Text, Real, Binary (`type-incompatible`) |
| bool | Integer | codec `bool-integer` (true 1L, false 0L; decode 0/1, else throws) | Eq | - |
| sbyte..ulong | Integer, Decimal, Unknown | pass | Eq Rg Or Ag | others |
| float, double | Real, Decimal, Unknown | pass | Eq Rg Or Ag | Integer, Text |
| decimal | Decimal, Unknown | pass | Eq Rg Or Ag | - |
| decimal | Real | pass; Caveat `decimal-on-real` | Eq Rg Or Ag | - |
| decimal | Text | `DriverWritesTextScalars` ? pass : refuse | Eq; Caveat `text-scalar-driver-form` | Text elsewhere (`text-scalar-unsupported`) |
| enum | Integer, Decimal | codec `enum-integer` (trap 9 below); disables the Rank CASE | Eq Rg Or | enum backed by `ulong` (`type-incompatible`) |
| enum | Text | no codec (Koan name via `EnumStorageEncoding`; Rank CASE keeps declared order) | Eq Rg Or | - |
| enum | Unknown, others | - | - | `enum-storage-unknown` / `type-incompatible` |
| Guid (primary key) | Uuid, Text, Unknown | as the non-key rows | Eq Rg Or; Caveat `guid-key-store-order` (trap 6) | Binary |
| Guid | Uuid, Unknown | pass | Eq | Binary (`guid-binary-unsupported`) |
| Guid | Text | `DriverWritesTextScalars` ? pass : codec `guid-text` (lower "D"; decode `Guid.Parse`) | Eq; Caveat `guid-text-form` | - |
| DateTime | Timestamp, Unknown | pass | Eq Rg Or Ag(Min/Max) | Integer (`temporal-integer-ambiguous`) |
| DateTime | TimestampTz | `TimestampTzRequiresUtc` ? codec `datetime-utc` : pass | Eq Rg Or Ag(Min/Max) | - |
| DateTime | Date | pass; Caveat `date-drops-time` | Eq Rg Or | - |
| DateTime | Text | `DriverWritesTextScalars` ? pass : refuse | Eq Rg Or Ag(Min/Max) | `text-scalar-unsupported` |
| DateTimeOffset | TimestampTz | `TimestampTzRequiresUtc` ? codec `dto-utc` : pass | Eq Rg Or Ag(Min/Max) | - |
| DateTimeOffset | **Timestamp** | **refused (ruling Q3)** in T3a; T3b: codec `stored-zone` when `[Stored(Zone)]` | - | `naive-timestamp-zone-required` |
| DateTimeOffset | Text | `DriverWritesTextScalars` ? pass : refuse | **none** | `text-scalar-unsupported` |
| DateTimeOffset | Unknown | **refused (ruling Q3)**: a column with no declared type gives no offset guarantee, and a driver `DateTime` would otherwise read as `+00:00`; T3b: codec `stored-zone` when `[Stored(Zone)]` | - | `naive-timestamp-zone-required` |
| DateOnly | Date, Timestamp | codec `dateonly-datetime` | Eq Rg Or Ag(Min/Max) | - |
| DateOnly | Text | `DriverWritesTextScalars` ? pass : refuse | Eq Rg Or Ag(Min/Max) | - |
| TimeOnly | Time | codec `timeonly-timespan` | Eq Rg Or Ag(Min/Max) | - |
| TimeOnly | Text | `DriverWritesTextScalars` ? pass : refuse | Eq Rg Or Ag(Min/Max) | - |
| TimeSpan | Time, Interval, Unknown | pass | Eq Rg Or Ag(Min/Max) | Integer (`timespan-unit-ambiguous`) |
| TimeSpan | Text | `DriverWritesTextScalars` ? pass : refuse | Eq | - |
| byte[] | Binary, Unknown | pass | Eq | others |
| complex or collection | Json | Object binding (canonical, non-root) | collection operators for string/number/bool/Guid elements | - |
| complex or collection | Text | `JsonTextQueryable` ? Object : Scalar + codec `json-text` | Object: as Json. json-text: none | - |
| complex or collection | Unknown | Scalar + codec `json-text` | none | others |
| char, Half, BigInteger, Uri, other | - | - | - | `type-incompatible` |

**`enum-integer` codec (trap 9).** Constructed with the exact enum property type. Encode: `Convert.ToInt64(value,
CultureInfo.InvariantCulture)`. Decode:

```csharp
var underlying = Enum.GetUnderlyingType(_enumType);
object raw;
try { raw = Convert.ChangeType(physical, underlying, CultureInfo.InvariantCulture); }
catch (Exception error) when (error is OverflowException or FormatException or InvalidCastException)
{ throw new InvalidCastException($"The column value is not a defined {_enumType.Name} value."); } // no inner: .NET's FormatException quotes its input
if (!_flags && !Enum.IsDefined(_enumType, raw)) throw new InvalidCastException($"The column value is not a defined {_enumType.Name} value.");
if (_flags && (Convert.ToUInt64(raw, CultureInfo.InvariantCulture) & ~_definedBits) != 0) throw new InvalidCastException(...);
return Enum.ToObject(_enumType, raw);
```

`Enum.IsDefined(Type, object)` throws `ArgumentException` when the boxed value is not of the underlying type (a driver
`long` for an `int` enum); converting first is the fix. `_flags` and `_definedBits` are computed once in the codec
constructor.

**Other rules.** DuckDb TIMESTAMPTZ `pass` is UNVERIFIED (does DuckDB.NET bind `DateTimeOffset`?):
`DuckDbColumnsNativeTypesSpec` decides; if it does not, T3a-4 sets `DuckDbDialect.ForeignValues = new() {
TimestampTzRequiresUtc = true }`, and if DuckDB.NET rejects the type entirely it adds one rule flag. Objects in JSON
columns are written through `RelationalStructuredValueCodec`; nested JSON scalars are never pushed down
(`RelationalFilterSupport.NestedPaths = false`); Info `json-member-koan-encoding`.

**Codec classes** (`Mapping/RelationalColumnCodecs.cs`): one `internal sealed class` per kind implementing
`IDataMappingCodec`, non-generic, constructed with the exact property type (so `LogicalType == binding.LogicalType`;
`MappingPlanCompiler.ValidateBinding`, `:212-241`, throws otherwise), `Id = $"koan.relational.columns.{kind}.v1"`,
`Encode(null) => null`, `Decode(null)` null for a nullable type else `InvalidCastException`. **No codec exception message
carries the physical value** (04 section 2): inner exceptions reach `ToString()` and therefore every log that records the
exception. No `Expression.Compile`;
no reflection beyond `Enum.ToObject`, `Enum.GetUnderlyingType` and `Enum.IsDefined`.

**Core read conversions** (`src/Koan.Data.Core/Mapping/Runtime/MappingValueConversion.cs`), inserted before the line
`if (value is IConvertible && typeof(IConvertible).IsAssignableFrom(effective))` (`:33`): DateTime to DateTimeOffset
**only when `Kind == DateTimeKind.Utc`** (offset 0); a `DateTime` of `Kind` `Unspecified` or `Local` falls through and keeps
throwing `InvalidCastException` (ruling Q3: Koan never assumes a zone, and this conversion also serves explicit-map and
Document reads); DateTime to DateOnly, TimeSpan to TimeOnly, DateTimeOffset to DateTime (`UtcDateTime`). Each throws
`InvalidCastException` today, so no behaviour changes. A `TimestampTz` driver that returns `DateTime` (Npgsql returns
`Kind = Utc`) is served by the Utc case; anything naive reaches a `DateTimeOffset` property only through T3b's
`stored-zone` codec, which builds the offset from the declared zone.

## 8. Declared encodings [T3b] (`Mapping/RelationalStoredCodecs.cs`)

`Choose` first reads `p.GetCustomAttribute<StoredAttribute>(inherit: true)` and, for an enum, its members'
`[StoredValue]`. A declaration replaces the automatic row of section 7.

**Combination rules** (else `stored-declaration-invalid`, naming the property and the conflicting members): at most one of
{`True`/`False`, `Format`, `Epoch != None`, `EnumForm != Automatic` or any `[StoredValue]`, `Codec`}; `True` and `False`
together and only on bool; `Format` only on DateTime, DateOnly, TimeOnly, DateTimeOffset (DateTimeOffset only when the
format contains `zzz`, `zz`, `z` or `K`); `Epoch` only on DateTime and DateTimeOffset; `EnumForm` and `[StoredValue]`
only on an enum; `Zone` only on DateTimeOffset and only on a Timestamp or Unknown column; `Null` and `Trim` combine with any
built-in form; `Fallback` only with a bool pair or an enum, and must equal `True`, `False`, a `[StoredValue]` or a member
name (else `stored-fallback-invalid`); `CodecPreservesOrder` only with `Codec`.

| Declaration | CLR | Families | Codec id | Traits |
|---|---|---|---|---|
| `True`/`False` | bool | Text, Unknown | `stored-bool-text` | Eq |
| `True`/`False` (tokens parse as `long`) | bool | Integer | `stored-bool-integer` | Eq |
| `Format` | temporal | Text, Unknown | `stored-format` | Eq; Rg Or Ag(Min/Max) iff order-preserving |
| `Format` (digits only) | DateTime, DateOnly | Integer | `stored-format-integer` | as above |
| `Epoch` | DateTime (Utc), DateTimeOffset | Integer, Decimal | `stored-epoch` | Eq Rg Or Ag(Min/Max) |
| `EnumForm = Name` | enum | Text | (name formatting) | Eq Rg Or (Rank CASE) |
| `EnumForm = Number` | enum | Integer, Decimal | `enum-integer` | Eq Rg Or |
| `EnumForm = Number` | enum | Text | `stored-enum-number-text` | Eq |
| `EnumForm = Code` or any `[StoredValue]` | enum | Text, Integer | `stored-enum-code` | Eq |
| `Zone` | DateTimeOffset | Timestamp | `stored-zone` | Eq; Rg Or Ag(Min/Max) iff the zone has no daylight saving |
| `Zone` | DateTimeOffset | Unknown | `stored-zone` | Eq (the stored form of an untyped column does not order reliably) |
| `Null` | any built-in | per base | wraps the base | base traits; comparisons with null (`Eq null`, `Ne null`, `Exists`) refused F1 |
| `Trim` | string, enum code/name | Text | wraps the base | StartsWith only; Eq Rg Or refused (padding differs by store) |
| `Codec = typeof(T)` | `T.LogicalType` | by `T.PhysicalType`: string Text/Json/Unknown; integral Integer/Decimal; floating Real; decimal Decimal; bool Boolean; byte[] Binary; Guid Uuid; DateTime Timestamp | `T.Id` | Eq; Rg Or iff `CodecPreservesOrder` |

- A family outside the row gives `stored-encoding-family`, naming property, column, family and encoding.
- **Order-preserving format:** remove the literal separators `-`, `/`, `:`, `.`, `T` and space; the rest must be a prefix of
  `yyyyMMddHHmmssfffffff` with fixed-width tokens. `yyyyMMdd` and `yyyy-MM-dd HH:mm` preserve order; `dd/MM/yyyy` does not.
- **Zone:** `TimeZoneInfo.FindSystemTimeZoneById(Zone)`; `TimeZoneNotFoundException` gives `stored-zone-unknown`. Encode:
  `TimeZoneInfo.ConvertTime(value, zone).DateTime` with `DateTimeKind.Unspecified`. Decode: `new DateTimeOffset(dt,
  zone.GetUtcOffset(dt))`; an ambiguous wall time takes `GetUtcOffset`'s standard offset and the binding records Caveat
  `zone-ambiguous-hour`. On an Unknown column the physical value may be text: decode accepts a `DateTime` (wall time) or a
  string parsed with `DateTime.ParseExact(s, StoredZoneTextForms, CultureInfo.InvariantCulture, DateTimeStyles.None)`
  (`private static readonly string[] StoredZoneTextForms = ["yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"]`,
  offset-free forms only); anything else throws `StoredValueDecodeException`. Encode writes the Unspecified `DateTime`.
- **Custom codec:** the type must implement `IDataMappingCodec`, have a public parameterless constructor (read through
  `[DynamicallyAccessedMembers(PublicParameterlessConstructor)]` on `StoredAttribute.Codec`), report
  `LogicalType == p.PropertyType` and `CanEncode && CanDecode`; else `codec-type-invalid`. It is created once per bound plan.
- **Fallback:** a stored value no token or code matches decodes as the fallback's logical value; nothing is logged per row.
- **Decode failure:** every stored codec throws the internal `StoredValueDecodeException(object? raw)`, whose message is the
  constant "The stored value is not recognized by the declared encoding." and which keeps `raw` in a property only; T3a's automatic
  `bool-integer` and `enum-integer` are upgraded to throw it too. 03b section N turns it into `StoredValueException`.
- **On the Document layout** `[Stored]` is inert: no binding exists. The investigation reports Info `stored-not-applicable`.

## 9. Row converter binding [T3b] (R18)

1. `var attribute = EntityType.GetCustomAttribute<RowConverterAttribute>(inherit: false);` null means no converter.
2. `attribute.CreateConverter() as EntityRowConverter<TEntity>`; null gives `converter-type-invalid`.
3. `ClaimedProperties`: each must be an R8 persisted property, else `converter-property-unknown`; each is removed from
   R9 and its report state is `Converted`.
4. `ReadColumns` and `WriteColumns`: each resolves by T1, then T2, against `Cols` (catalog spelling), else
   `converter-column-absent`; a column also claimed by the key or by an R9 binding gives `converter-column-claimed`; a
   `WriteColumns` entry that is `IsGenerated` or `IsProjected` gives `converter-column-computed`.
5. R14 treats both lists as claimed; `RequiredUnmapped` excludes `WriteColumns`; R15a counts `WriteColumns`.
6. The binding stores `ClaimedProperties`; the plan gets a `RelationalRowTransform<TEntity>` (03b section M).
7. The lists are copied when bound and never read again (ruling Q5).
8. On the Document layout a converter is inert: `StorageFacts` records 04 section 9's converter fact, and the
   investigation reports Info `converter-not-applicable`.

## 10. Report mode reuse

`RelationalRepositoryBase.Schema.cs` (05 section 3) calls `Resolve` with `ReportMode: true` for Columns entities and as a
dry run for Document entities, so the binder and the investigator are the same function.
