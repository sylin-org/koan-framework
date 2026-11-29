---
type: GUIDE
domain: framework
title: "T3 design contract 02 - public surface"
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

# 02 — Public surface

**Rule for every item below.**
- Use only new types, new members, `init` properties on existing types, or default interface members (DIMs).
- Never add an optional parameter to an existing member or constructor.
- Never use `Async` suffixes, `MetadataToken`, `dynamic`, `MakeGenericType` or `Expression.Compile` in new code.

Paths are relative to the repository root.

## 1. Application-facing expression

```csharp
using System.ComponentModel.DataAnnotations.Schema;   // BCL [Column]
using Koan.Data.Abstractions.Annotations;

[Storage(Name = "customers")]                    // existing container owner; never guessed
[StorageLayout(RelationalLayout.Columns)]         // NEW
public class Customer : Entity                    // string Id binds the table's single-column PK
{
    public string DisplayName { get; set; } = "";             // display_name   (fold tier)
    public Tier Tier { get; set; }                            // tier INTEGER   (enum as its integer)
    [Column("bal_cents")] public long Balance { get; set; }   // declared tier
    public DateTime CreatedUtc { get; set; }                  // created_utc
    public List<string> Tags { get; set; } = [];              // tags TEXT/json (JSON-value member)
}

var report = await Customer.Schema.Investigate(ct);           // NEW verb on the existing facade
```

**Source form** (no attribute; also how unannotatable TestKit types and Cutover targets are steered):

```json
"Koan": { "Data": { "Sources": {
  "Legacy": { "Adapter": "sqlite", "ConnectionString": "Data Source=legacy.db",
              "StorageLifecycle": "External", "Layout": "Columns" },
  "Next":   { "Adapter": "sqlite", "ConnectionString": "Data Source=next.db", "Layout": "Document" } } } }
```

**`Layout` key** (`Koan:Data:Sources:{name}:Layout`):
- Values: `Document` or `Columns`, matched case-insensitively.
- Absent means "honour the entity attribute".
- Any other value fails boot (§04 F0).

## 2. `Koan.Data.Abstractions` (`src/Koan.Data.Abstractions/`)

### 2.1 `Annotations/RelationalLayout.cs` (new), namespace `Koan.Data.Abstractions.Annotations`

```csharp
/// <summary>How a relational store holds an Entity. Non-relational stores ignore it.</summary>
public enum RelationalLayout
{
    /// <summary>Koan's table: identity column plus one structured document column (today's behaviour).</summary>
    Document = 0,
    /// <summary>A table the application does not let Koan shape: each property binds one native column.</summary>
    Columns = 1
}
```

### 2.2 `Annotations/StorageLayoutAttribute.cs` (new), namespace `Koan.Data.Abstractions.Annotations`

```csharp
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class StorageLayoutAttribute(RelationalLayout layout) : Attribute
{
    public RelationalLayout Layout { get; } = layout;
}
```

- It is read reflectively with `GetCustomAttribute<StorageLayoutAttribute>(inherit: false)`, like `[StorageNaming]`.
- `Inherited = false` so a derived entity never silently binds native columns.

### 2.3 `Diagnostics/SchemaInvestigationReport.cs` (new), namespace `Koan.Data.Abstractions.Diagnostics`

The full definitions are in §05. Five records and three enums go in this one file:
- records: `SchemaInvestigationReport`, `SchemaPropertyBinding`, `SchemaPhysicalColumn`, `SchemaInvestigationFinding`;
- enums: `SchemaParadigm`, `SchemaBindingState`, `SchemaFindingSeverity`.

The codes go in a second new file, `Diagnostics/SchemaInvestigationCodes.cs`: `public static class SchemaInvestigationCodes` of `const string` (§04).

### 2.4 `Instructions/DataInstructions.cs` (edit)

```csharp
public const string SchemaInvestigate = "data.schema.investigate";
```

### 2.5 `Instructions/InstructionEffect.cs` (edit)

Add `DataInstructions.SchemaInvestigate => DataOperationEffect.Read,` to the switch.

### 2.6 `Capabilities/DataCaps.cs` (edit)

Add a new nested class:

```csharp
/// <summary>Schema investigation tokens.</summary>
public static class Schema
{
    /// <summary>The repository answers <see cref="Instructions.DataInstructions.SchemaInvestigate"/> with a
    /// <see cref="Diagnostics.SchemaInvestigationReport"/> without provisioning and without reading rows.</summary>
    public static readonly Capability Investigation = new("data.schema.investigation");
}
```

## 3. `Koan.Data.Relational.Abstractions` (`src/Koan.Data.Relational.Abstractions/`)

### 3.1 `Orchestration/RelationalColumnFamily.cs` (new), namespace `Koan.Data.Relational.Orchestration`

```csharp
/// <summary>The coarse family of a column a store already holds, judged by the adapter from its own type
/// spelling. Report-grade: chooses an encoding, never fed to ColumnMatches.</summary>
public enum RelationalColumnFamily
{
    Unknown = 0, Text, Integer, Real, Decimal, Boolean, Binary, Uuid,
    Date, Time, Timestamp, TimestampTz, Interval, Json
}
```

### 3.2 `Orchestration/RelationalColumnState.cs` (edit)

Two init properties go on the existing positional record. The primary constructor is unchanged.

```csharp
/// <summary>The adapter's coarse family for this column; Unknown when it cannot say. Report-grade only.</summary>
public RelationalColumnFamily Family { get; init; }
/// <summary>Whether the store supplies a value when an insert omits the column; null when it cannot say.</summary>
public bool? HasDefault { get; init; }
```

The existing `IsGenerated` and `IsProjected` keep their meaning:
- `IsGenerated` covers identity, autoincrement, serial, the SQLite rowid alias, and rowversion;
- `IsProjected` covers computed columns.

### 3.3 `Orchestration/RelationalTableOwnership.cs` (new)

```csharp
/// <summary>Who decides a table's shape. Set by the relational repository, never by configuration.</summary>
public enum RelationalTableOwnership
{
    /// <summary>Today's behaviour exactly: explicit maps and policies constructed directly.</summary>
    Unspecified = 0,
    /// <summary>Koan's Id+Json convention. An existing table missing its document column is refused.</summary>
    Framework = 1,
    /// <summary>A table bound under the Columns layout. Koan never creates, alters, indexes or rebuilds it.</summary>
    Foreign = 2
}
```

### 3.4 `Orchestration/RelationalSchemaPolicy.cs` (edit)

```csharp
public RelationalTableOwnership TableOwnership { get; init; } = RelationalTableOwnership.Unspecified;
```

### 3.5 `Orchestration/IRelationalDdlExecutor.cs` (edit)

Add a DIM:

```csharp
/// <summary>
/// The table as the store holds it, described as fully as the store can, for binding a table Koan did not
/// create. Report-grade: never compared by ColumnMatches. Null when the store does not hold the table.
/// The default answers Describe, whose undescribed columns arrive as null states (Family Unknown).
/// </summary>
Task<RelationalTableShape?> DescribeCatalog(RelationalTableDefinition table, CancellationToken ct = default)
    => Describe(table, ct);
```

`table` carries only Schema and Name; callers pass empty `Columns`/`Identity`. An override must not read them.

### 3.6 `Mapping/RelationalForeignValueRules.cs` (new), namespace `Koan.Data.Relational.Mapping`

```csharp
/// <summary>How this store's ADO driver binds CLR values into columns Koan did not create. Adapter mechanics.</summary>
public sealed record RelationalForeignValueRules
{
    public static RelationalForeignValueRules Default { get; } = new();
    /// <summary>The driver itself writes Guid, decimal, DateTime, DateTimeOffset, DateOnly, TimeOnly and TimeSpan
    /// into TEXT columns in the form the dominant foreign writer reads (Microsoft.Data.Sqlite / EF Core).</summary>
    public bool DriverWritesTextScalars { get; init; }
    /// <summary>A timestamp-with-time-zone parameter must be UTC (Npgsql 6+).</summary>
    public bool TimestampTzRequiresUtc { get; init; }
}
```

### 3.7 `Mapping/IRelationalMappingDialect.cs` (edit)

Add a DIM:

```csharp
/// <summary>Driver facts for binding columns Koan did not create (DATA-0183). The default claims none.</summary>
RelationalForeignValueRules ForeignValues => RelationalForeignValueRules.Default;
```

Overridden only by:
- `SqliteDialect`: `new() { DriverWritesTextScalars = true }`;
- `NpgsqlDialect`: `new() { TimestampTzRequiresUtc = true }`.

## 4. `Koan.Data.Relational` (`src/Koan.Data.Relational/`)

### 4.1 `Orchestration/RelationalSchemaFinding.cs` (edit)

Add `public string? Code { get; init; }`, a stable code from `SchemaInvestigationCodes`.

### 4.2 `Execution/RelationalRepositoryBase.cs` (edit)

New protected members, with signatures exact:

```csharp
/// <summary>The layout decided once for this (source, entity) when the repository was built.</summary>
protected RelationalLayout EffectiveLayout { get; }

/// <summary>The plan for this operation. Document and explicit maps: Plan(), synchronously completed.
/// Columns: the catalog-bound plan, compiled once per repository (single-flight; a failure is not cached).</summary>
protected ValueTask<RelationalEntityPlan<TEntity, TKey>> BoundPlan(CancellationToken ct);

/// <summary>Reads the catalog of the plan's table for Columns binding and schema investigation. Never DDL,
/// never Ready. Null when the table (or, for SQLite, the database) is absent. The default refuses.</summary>
protected virtual Task<RelationalTableShape?> DescribeCatalog(
    RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct) =>
    throw new NotSupportedException(
        $"{ProviderName} cannot describe its catalog, so the Columns layout and schema investigation are unavailable.");

/// <summary>The table definition DescribeCatalog passes to the executor: schema and name, no columns.</summary>
protected RelationalTableDefinition CatalogTable(RelationalEntityPlan<TEntity, TKey> plan);

/// <summary>Whether this store's JSON functions accept a TEXT operand, so a JSON-value member stored in a text
/// column stays queryable. Store mechanics; false keeps such members stored-and-hydrated only.</summary>
protected virtual bool JsonTextColumnsQueryable => false;

/// <summary>Throws when an insert-only call must not insert under the Columns binding (generated key given
/// explicitly, unmapped required column, default integral key). No-op for Document and explicit maps.</summary>
protected void GuardForeignInsert(RelationalEntityPlan<TEntity, TKey> plan, TEntity model);

/// <summary>True when a Save of this model must update the existing row in place rather than upsert
/// (generated key with a non-default value, or a table whose unmapped NOT NULL columns forbid inserts).
/// Throws the corrective refusal when the model can be neither inserted nor updated. False for Document.</summary>
protected bool SaveUpdatesInPlace(RelationalEntityPlan<TEntity, TKey> plan, TEntity model);

/// <summary>UPDATE ... SET (mapped columns) WHERE identity. Throws the corrective refusal on zero rows.</summary>
protected Task UpdateInPlace(
    RelationalSession session, RelationalEntityPlan<TEntity, TKey> plan, TEntity model, CancellationToken ct);
```

`EnsureReady` keeps its signature `public Task EnsureReady(CancellationToken ct = default)`; its body becomes async.

### 4.3 `RelationalEntityPlan.cs` (edit)

The public signatures are unchanged. An internal `Columns` member is added (§03).

### 4.4 `Linq/SqlFilterTranslator.cs` (edit)

Add an **internal** constructor overload with one extra trailing parameter. The public constructors are unchanged.

```csharp
internal SqlFilterTranslator(
    IRelationalMappingDialect dialect,
    MappingPlan mapping,
    Func<ResolvedField, string>? managedResolver,
    Func<object?, object?> encodeColumn,
    Func<MappingBindingPlan, FilterOperator, string?> refusal)
    : this(dialect, mapping, managedResolver, encodeColumn)
    => _refusal = refusal;
```

This was verified against the tree. It appends one parameter to the existing public 4-argument constructor (`SqlFilterTranslator.cs:71-77`), and adds a field `private readonly Func<MappingBindingPlan, FilterOperator, string?>? _refusal;`.

## 5. `Koan.Data.Core` (`src/Koan.Data.Core/`)

### 5.1 `Model/EntitySchemaStatics.cs` (edit)

Add to the struct:

```csharp
/// <summary>What the store holds for this entity on its current route, against what the entity declares.
/// Reads the catalog only: never provisions, never reads a row.</summary>
public Task<SchemaInvestigationReport> Investigate(CancellationToken ct = default);
```

### 5.2 `Data.Schema.cs` (new)

`public static partial class Data<TEntity, TKey>`. This is verified: `Data.cs:27`, `Data.Lexical.cs:12` and `Data.Search.cs:15` declare it the same way. Copy `Data.Lexical.cs`'s header and its generic constraints verbatim.

```csharp
public static Task<SchemaInvestigationReport> InvestigateSchema(CancellationToken ct = default);
```

### 5.3 `EntitySchemaInvestigation.cs` (new), namespace `Koan.Data.Core`

```csharp
/// <summary>The non-generic entry Studio and MCP use, for callers that hold only a Type or a name.</summary>
public static class EntitySchemaInvestigation
{
    public static Task<SchemaInvestigationReport> Investigate(Type entityType, CancellationToken ct = default);
    /// <summary>Exact full name, else a unique short name, among discovered concrete Entity types.</summary>
    public static bool TryResolve(string entity, [NotNullWhen(true)] out Type? entityType);
}
```

### 5.4 `ProjectionResolver.cs` (edit)

Add the member below. `ColumnNameOf` stays untouched, because it is the AES-GCM AAD source.

```csharp
/// <summary>The explicitly declared column name: [Column] ?? property [StorageName]. False when neither.</summary>
public static bool TryExplicitColumnName(PropertyInfo p, [NotNullWhen(true)] out string? name);
```

Also fix the stale class comment, which says the orchestrator uses this resolver.

## 6. `Koan.Data.Cutover` (`src/Koan.Data.Cutover/`)

**`Options/DataCutoverOptions.cs` (edit):**

```csharp
/// <summary>Source containers (table display paths, OrdinalIgnoreCase) the operator accepts leaving behind.</summary>
public List<string> AcknowledgedSourceContainers { get; } = [];
/// <summary>Unmapped source columns ("table.column", OrdinalIgnoreCase) the operator accepts leaving behind.</summary>
public List<string> AcknowledgedUnmappedColumns { get; } = [];
```

**`Models/DefaultRouteTransitionPlan.cs` and `Models/DefaultRouteTransitionReceipt.cs` (edit)** each get two init properties:

```csharp
public IReadOnlyList<string> AcknowledgedContainers { get; init; } = [];
public IReadOnlyList<string> AcknowledgedColumns { get; init; } = [];
```

## 7. `Koan.Web.Admin` (`src/Koan.Web.Admin/`)

**`Contracts/KoanStudioContextResponse.cs` (edit):** `KoanStudioEndpoints` gains `public string? SchemaUrl { get; init; }`.

**`Controllers/KoanStudioController.cs` (edit)** gains a new action:

```csharp
[HttpGet("studio/schema")]
public async Task<ActionResult<SchemaInvestigationReport>> GetSchema(
    [FromQuery] string? entity, CancellationToken cancellationToken);
```

## 8. `Koan.Mcp.Operations` (`src/Koan.Mcp.Operations/`)

**`SchemaToolset.cs` (new):**

```csharp
[McpOperationalToolset("schema")]
public sealed class SchemaToolset : Toolset
{
    [McpTool(Name = "koan_schema_investigate",
        Description = "Investigate how one Entity binds its store's schema (read-only; catalog only, no rows). Requires an @ops:schema grant.")]
    [McpReadOnly]
    public Task<object> Investigate(string entity, ClaimsPrincipal? user, CancellationToken ct);
}
```

## 9. Why each concept exists

| Concept | Why it is needed | Why the existing owner cannot serve |
|---|---|---|
| `RelationalLayout`, `[StorageLayout]` | The Entity-grammar declaration the Epic requires | No attribute expresses "bind native columns" |
| `Layout` source key | Steers a whole legacy source, unannotatable types and Cutover targets | The attribute is global to the type |
| `RelationalColumnFamily`, `Family`, `HasDefault` | The encoding choice needs the column's family; write fences need defaults | `RelationalColumnState` has no family or default |
| `DescribeCatalog` | A full description without changing `Describe`'s null-state contract (which keeps Document validation honest) | `Describe` deliberately returns null on 5 of 6 stores |
| `RelationalTableOwnership` | Lets the orchestrator apply three schema laws without new entry points | `StorageLifecycle` is per source and has no "convention" state |
| `RelationalForeignValueRules` | Two driver facts the spine cannot know | They are adapter mechanics |
| `BoundPlan`, `DescribeCatalog` hook | A catalog read is async, and `Plan()` is synchronous | — |
| Save helpers | Generated keys and write fences need an update-in-place route | Adapter `UpsertCore` always inserts an explicit key |
| Report types | Typed evidence for humans and agents | `SchemaValidate`'s `Report()` is an untyped dictionary |
| `SchemaInvestigate`, `DataCaps.Schema.Investigation` | A cross-adapter route plus a gate instead of a catch | — |
| `EntitySchemaInvestigation` | Studio and MCP hold a Type or a name | — |
| Cutover acknowledgements | `__EFMigrationsHistory` and unmapped columns are normal in a legacy database | DATA-0111's own correction text names "graduate an explicit physical-slice inventory" |
| `TryExplicitColumnName` | The resolver must know declared from defaulted | `ColumnNameOf` returns the CLR name for both |

## 10. Existing files that change

- **`Koan.Data.Abstractions`:** `Instructions/DataInstructions.cs`, `Instructions/InstructionEffect.cs`, `Capabilities/DataCaps.cs`.
- **`Koan.Data.Relational.Abstractions`:** `Orchestration/RelationalColumnState.cs`, `Orchestration/RelationalSchemaPolicy.cs`, `Orchestration/IRelationalDdlExecutor.cs`, `Mapping/IRelationalMappingDialect.cs`.
- **`Koan.Data.Relational`:**
  - `Execution/RelationalRepositoryBase.cs`, `.Queries.cs`, `.Aggregates.cs`, `.Analytics.cs`, `.Batch.cs`, `.Lexical.cs`;
  - `RelationalEntityPlan.cs`, `Linq/SqlFilterTranslator.cs`;
  - `Orchestration/RelationalSchemaOrchestrator.cs`, `Orchestration/RelationalSchemaFinding.cs`;
  - `Initialization/RelationalModule.cs`, `README.md`, `TECHNICAL.md`.
- **`Koan.Data.Core`:** `Model/EntitySchemaStatics.cs`, `Model/EntityShape.cs`, `ProjectionResolver.cs`, `Mapping/Runtime/MappingPlanCompiler.cs`, `Mapping/Runtime/MappingValueConversion.cs`, `Pipeline/Interceptors/EntityInterceptorPipeline.Facets.cs`, `Composition/DataApplicationManifest.cs`.
- **Adapters:**
  - `src/Connectors/Data/{Sqlite,DuckDb,MySql,SqlServer,Firebird}/Runtime/*Repository.cs`, `*DdlExecutor.cs`, `*Features.cs`;
  - `Sqlite/Runtime/SqliteDialect.cs`;
  - `src/Koan.Data.Relational.Npgsql/{NpgsqlRepository.cs,NpgsqlFeatures.cs,Runtime/NpgsqlDdlExecutor.cs,Runtime/NpgsqlDialect.cs}`.
- **Consumers:**
  - `src/Koan.Data.Cutover/Runtime/DefaultRouteTransitionService.cs`, `Infrastructure/Constants.cs`, `Options/DataCutoverOptions.cs`, `Models/*Plan.cs`/`*Receipt.cs`;
  - `src/Koan.Web.Admin/Controllers/KoanStudioController.cs`, `Contracts/KoanStudioContextResponse.cs`;
  - `src/Koan.Mcp.Operations/Initialization/McpOperationsModule.cs`, `README.md`, `TECHNICAL.md`, `Koan.Mcp.Operations.csproj`.

`src/Koan.Cache/Decorators/CachedRepository.cs` is **not** changed. `ChangesRows` (`:123-126`) already exempts any instruction whose `EffectiveEffect()` is `Read`.
