---
type: GUIDE
domain: framework
title: "T3 implementation contract 02 - public surface"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a and T3b under accepted DATA-0183; not implemented; anchors verified at 0aae5ab73
---

# 02 - Public surface

**Rules for every item below.**
- New types, new members, `init` properties on existing types, overloads, or default interface members only.
  Never add an optional parameter to an existing public member or constructor.
- No `Async` suffix on a new member, no `MetadataToken`, no `dynamic`, no `MakeGenericType`, no `Expression.Compile`,
  no reflection emit in new code.
- One public top-level type per file. XML docs on every public member (the repository builds with documentation
  warnings).
- Every literal that names a code, key or reason is a `const` in the code classes of section 2.9.

Each heading says which commit owns it: **[T3a]** or **[T3b]**. Paths are relative to the repository root.

## 1. Application-facing expression

```csharp
using System.ComponentModel.DataAnnotations.Schema;   // BCL [Column]
using Koan.Data.Abstractions.Annotations;

// T3a
[Storage(Name = "customers", Layout = StorageLayout.Columns)]
public class Customer : Entity                            // string Id binds the single-column primary key
{
    public string DisplayName { get; set; } = "";             // display_name   (fold tier)
    public Tier Tier { get; set; }                            // tier INTEGER   (automatic enum-integer codec)
    [Column("bal_cents")] public long Balance { get; set; }   // declared tier
    public DateTime CreatedUtc { get; set; }                  // created_utc
    public List<string> Tags { get; set; } = [];              // tags TEXT holding JSON
}

[Storage(Name = "countries", ReadOnly = true)]          // read-only reference data on any adapter
public class Country : Entity { public string Name { get; set; } = ""; }

var report = await Customer.Schema.Investigate(ct);     // catalog only

// T3b
public class LegacyAccount : Entity<int>
{
    [Column("ACTIVE"), Stored(True = "Y", False = "N", Fallback = "N")] public bool Active { get; set; }
    [Column("OPENED"), Stored(Format = "yyyyMMdd")] public DateOnly Opened { get; set; }
    [Column("SEEN"), Stored(Zone = "Europe/Paris")] public DateTimeOffset Seen { get; set; }
}

[Storage(Name = "people", Layout = StorageLayout.Columns)]
[RowConverter<PersonRow>]
public class Person : Entity { public string FullName { get; set; } = ""; }

public sealed class PersonRow : EntityRowConverter<Person>, IRowConverterColumns
{
    public static IReadOnlyList<string> ReadColumns { get; } = ["first_name", "last_name"];
    public static IReadOnlyList<string> WriteColumns { get; } = ["first_name", "last_name"];
    public static IReadOnlyList<string> ClaimedProperties { get; } = [nameof(Person.FullName)];
    public override void Read(IReadOnlyDictionary<string, object?> row, Person entity) =>
        entity.FullName = $"{row["first_name"]} {row["last_name"]}".Trim();
    public override void Write(Person entity, IDictionary<string, object?> row)
    {
        var parts = entity.FullName.Split(' ', 2);
        row["first_name"] = parts[0];
        row["last_name"] = parts.Length > 1 ? parts[1] : "";
    }
}
```

**Source keys [T3a]** (`Koan:Data:Sources:{name}:...`):

| Key | Values | Absent means | Owner |
|---|---|---|---|
| `Layout` | `Document`, `Columns` (case-insensitive) | honour each entity's `[Storage(Layout)]` | `DataSourceRegistry.DiscoverFromConfiguration` |
| `ReadOnly` | `true`, `false` (case-insensitive) | honour each entity's `[Storage(ReadOnly)]` | same |
| `Access` (existing) | `ReadWrite`, `ReadOnly` | `ReadWrite` | unchanged; the ceiling |

Any other value fails boot with the existing `ReadPolicyValue` message form (04 section 3). Both keys are framework
keys: `IsFrameworkSourceKey` excludes them from `DataSourcePlan.Settings`. Neither applies to a `[FrameworkEntity]`.

```json
"Koan": { "Data": { "Sources": {
  "Legacy": { "Adapter": "sqlite", "ConnectionString": "Data Source=legacy.db",
              "StorageLifecycle": "External", "Layout": "Columns" },
  "Next":   { "Adapter": "sqlite", "ConnectionString": "Data Source=next.db",
              "Layout": "Document", "ReadOnly": "false" } } } }
```

## 2. `Koan.Data.Abstractions` [T3a] (`src/Koan.Data.Abstractions/`)

### 2.1 `Annotations/StorageLayout.cs` (new)

```csharp
namespace Koan.Data.Abstractions.Annotations;
/// <summary>How a store holds an Entity (DATA-0183). Only relational adapters honour Columns.</summary>
public enum StorageLayout
{
    /// <summary>Koan's shape: identity plus one structured document (today's behaviour).</summary>
    Document = 0,
    /// <summary>A table Koan does not shape: each persisted property binds one native column.</summary>
    Columns = 1
}
```

### 2.2 `Annotations/StorageAttribute.cs` (edit)

`AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)` is **unchanged**. Add:

```csharp
/// <summary>The physical layout (DATA-0183). Read without inheritance: an Entity root derived from an abstract base
/// does not take it from the base. A family variant is stored with its root and takes the root's layout.</summary>
public StorageLayout Layout { get; init; }
/// <summary>Whether Koan refuses every write of this Entity. Read without inheritance; a family variant takes its
/// root's value. A source's ReadOnly setting may override it; Access=ReadOnly always wins.</summary>
public bool ReadOnly { get; init; }
```

Readers of `Layout` and `ReadOnly` use `GetCustomAttribute<StorageAttribute>(inherit: false)` (ADR rule 1); the readers
are `EffectiveStoragePolicy.Resolve` (section 6.1) and `EntityStoragePolicies.RefuseVariantDeclaration` (F0e: a variant may
not declare either, because it shares its root's table and pipeline). Existing readers of `Name`/`Namespace`
(`EntityShape.cs:727`, `StorageNameResolver.cs:25`) stay inherited and unchanged.

### 2.3 `Annotations/ReadOnlyAttribute.cs` (deleted, ruling Q7)

Verified references at 0aae5ab73 (`git grep -n "ReadOnlyAttribute\|\[ReadOnly\]"`): no C# reference in `src/`,
`tests/`, `samples/` or `tools/` (every hit is `McpReadOnlyAttribute` or a builder method named `ReadOnly()`).
Markdown mentions remain in dated records that are not edited: `docs/decisions/DATA-0046-*.md`,
`docs/decisions/DATA-0105-*.md`, `docs/archive/**`, `docs/assessment/**`. The generated
`docs/reference/product-surface.md` is regenerated by the gatekeeper.

### 2.4 `Annotations/FrameworkEntityAttribute.cs` (new)

```csharp
namespace Koan.Data.Abstractions.Annotations;
/// <summary>Marks an Entity a Koan package owns as infrastructure (a ledger, an outbox, an audit trail). A source's
/// Layout or ReadOnly setting does not apply to it; only its own declaration does (DATA-0183).</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class FrameworkEntityAttribute : Attribute;
```

Applied to the 44 types listed in [08](08-work-packages.md) section T3a-2 (and `AgentAction` in T3a-5). Not applied to
the application base classes `StorageEntity`, `MediaEntity` and `CanonEntity`.

### 2.5 `Sources/DataSourcePlan.cs` (edit)

```csharp
/// <summary>Koan:Data:Sources:{s}:Layout; null honours each Entity's declaration.</summary>
public StorageLayout? Layout { get; init; }
/// <summary>Koan:Data:Sources:{s}:ReadOnly; null honours each Entity's declaration. Never loosens Access.</summary>
public bool? EntityReadOnly { get; init; }
```

The constructor, `Default`, `Demand` and `ToString` are unchanged.

### 2.6 `Sources/StorageReadOnlyException.cs` (new)

```csharp
namespace Koan.Data.Abstractions.Sources;
/// <summary>A write refused because the Entity is read-only on its route (DATA-0183). Raised before any write.
/// Derives from InvalidOperationException, never NotSupportedException: transition dispatch catches the latter.</summary>
public sealed class StorageReadOnlyException : InvalidOperationException
{
    public StorageReadOnlyException(string entity, string source, string operation, string reasonCode, string reason, string correction);
    public string Entity { get; }
    public string SourceName { get; }
    public string Operation { get; }
    public string ReasonCode { get; }
    public string Correction { get; }
    public string Code => StoragePolicyCodes.ReadOnlyRefused;
}
```

The message is fixed in 04 section 4.

### 2.7 `IStoreGeneratedIdentity.cs` (new, namespace `Koan.Data.Abstractions`)

```csharp
/// <summary>A repository whose store may assign the identity (a SQLite rowid, an identity column).</summary>
public interface IStoreGeneratedIdentity
{
    /// <summary>Whether the store, not the application, assigns this Entity's identity on this route. May read the
    /// catalog to bind its plan; never writes and never provisions.</summary>
    ValueTask<bool> IdentityIsStoreGenerated(CancellationToken ct);
}
```

### 2.8 Investigation report types (new, namespace `Koan.Data.Abstractions.Diagnostics`)

One file per type under `Diagnostics/`: `SchemaInvestigationReport.cs`, `SchemaPropertyBinding.cs`,
`SchemaPhysicalColumn.cs`, `SchemaInvestigationFinding.cs`, `SchemaParadigm.cs`, `SchemaBindingState.cs`,
`SchemaFindingSeverity.cs`. Definitions are in [05](05-investigation.md) section 1.

### 2.9 Codes (new): `Diagnostics/SchemaInvestigationCodes.cs` and `Diagnostics/StoragePolicyCodes.cs`

Both are `public static class` of `public const string`. Every value is listed in [04](04-failures-and-facts.md).
`StoragePolicyCodes` holds the layout and read-only codes and reasons; `SchemaInvestigationCodes` holds the binding,
query, write and investigation codes.

### 2.10 Instructions and capabilities (edits)

- `Instructions/DataInstructions.cs`: `public const string SchemaInvestigate = "data.schema.investigate";`
- `Instructions/InstructionEffect.cs`: add `DataInstructions.SchemaInvestigate => DataOperationEffect.Read,` to the switch.
- `Capabilities/DataCaps.cs`: a new nested class beside `Query`, `Write`, `Isolation`, `Retention`:

```csharp
/// <summary>Schema binding and investigation tokens (DATA-0183).</summary>
public static class Schema
{
    /// <summary>The repository answers DataInstructions.SchemaInvestigate without provisioning and without reading rows.</summary>
    public static readonly Capability Investigation = new("schema.investigation");
    /// <summary>The repository binds StorageLayout.Columns. An adapter without it stores such an Entity as a document.</summary>
    public static readonly Capability ColumnsLayout = new("schema.columnsLayout");
}
```

## 3. `Koan.Data.Abstractions` [T3b]

### 3.1 `Annotations/StoredAttribute.cs` (new)

```csharp
/// <summary>How a column Koan did not write encodes this property's value (DATA-0183). Honoured by the Columns layout.</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class StoredAttribute : Attribute
{
    public string? True { get; init; }            // the stored token for true
    public string? False { get; init; }           // the stored token for false
    public string? Format { get; init; }          // invariant-culture date/time format
    public StoredEpoch Epoch { get; init; }       // integral epoch unit
    public StoredEnumForm EnumForm { get; init; } // how an enum is stored
    public string? Null { get; init; }            // a stored token that means null
    public bool Trim { get; init; }               // trailing pad of fixed-width text is not part of the value
    public string? Zone { get; init; }            // TimeZoneInfo id for a column without an offset
    public string? Fallback { get; init; }        // a declared token an unrecognized value decodes as
    public Type? Codec { get; init; }             // a custom IDataMappingCodec
    public bool CodecPreservesOrder { get; init; }// the custom codec's physical order equals the logical order
}
```

The combination rules and the encoding table are in [03a](03a-internal-seam-binding.md) section 8.

### 3.2 `Annotations/StoredEpoch.cs`, `Annotations/StoredEnumForm.cs` (new)

```csharp
public enum StoredEpoch { None = 0, Seconds = 1, Milliseconds = 2 }
public enum StoredEnumForm { Automatic = 0, Name = 1, Number = 2, Code = 3 }
```

### 3.3 `Annotations/StoredValueAttribute.cs` (new)

```csharp
/// <summary>The code a legacy column stores for this enum member.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
public sealed class StoredValueAttribute(string value) : Attribute
{
    public string Value { get; } = value;
}
```

Primary-constructor attributes are house style (`StorageNamingAttribute` and siblings; the T3b contracts package
confirms one neighbour before writing, else uses a classic constructor).

### 3.4 Row converter (new, namespace `Koan.Data.Abstractions`, folder `Mapping/`)

`Mapping/EntityRowConverter.cs`:

```csharp
/// <summary>Translates between an Entity and the raw row for the properties it claims (DATA-0183). Koan creates one
/// instance per bound plan; it must be stateless and thread-safe.</summary>
public abstract class EntityRowConverter<TEntity> where TEntity : class
{
    /// <summary>Fills claimed properties. The row holds exactly ReadColumns, catalog spelling, raw driver values, null for NULL.</summary>
    public abstract void Read(IReadOnlyDictionary<string, object?> row, TEntity entity);
    /// <summary>Sets every WriteColumns entry from the entity. Values reach the driver untouched by any codec.</summary>
    public abstract void Write(TEntity entity, IDictionary<string, object?> row);
}
```

`Mapping/IRowConverterColumns.cs`:

```csharp
/// <summary>The bind-time declaration of a row converter: static, so it can never come from configuration (ruling Q5).</summary>
public interface IRowConverterColumns
{
    static abstract IReadOnlyList<string> ReadColumns { get; }
    static abstract IReadOnlyList<string> WriteColumns { get; }
    static abstract IReadOnlyList<string> ClaimedProperties { get; }
}
```

`Annotations/RowConverterAttribute.cs` and `Annotations/RowConverterAttributeOfT.cs` (two public types, two files):

```csharp
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public abstract class RowConverterAttribute : Attribute
{
    private protected RowConverterAttribute() { }
    public abstract Type ConverterType { get; }
    public abstract IReadOnlyList<string> ReadColumns { get; }
    public abstract IReadOnlyList<string> WriteColumns { get; }
    public abstract IReadOnlyList<string> ClaimedProperties { get; }
    public abstract object CreateConverter();
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RowConverterAttribute<TConverter> : RowConverterAttribute
    where TConverter : class, IRowConverterColumns, new()
{
    public override Type ConverterType => typeof(TConverter);
    public override IReadOnlyList<string> ReadColumns => TConverter.ReadColumns;
    public override IReadOnlyList<string> WriteColumns => TConverter.WriteColumns;
    public override IReadOnlyList<string> ClaimedProperties => TConverter.ClaimedProperties;
    public override object CreateConverter() => new TConverter();
}
```

The statics are read through the closed generic attribute, so no `MakeGenericType`, `MakeGenericMethod` or
`Activator.CreateInstance(Type)` is needed. The binder reads `GetCustomAttribute<RowConverterAttribute>(inherit: false)`
and casts `CreateConverter()` to `EntityRowConverter<TEntity>`; a failed cast is refusal `converter-type-invalid`.

### 3.5 `Mapping/StoredValueException.cs` (new, namespace `Koan.Data.Abstractions`)

```csharp
/// <summary>A row value the binding's encoding does not recognize (DATA-0183).</summary>
public sealed class StoredValueException : InvalidOperationException
{
    public const int MaximumValueLength = 64;
    public StoredValueException(string entity, string source, string rowKey, string property, string column, string storedValue, Exception? inner);
    public string Entity { get; }
    public string SourceName { get; }
    public string RowKey { get; }
    public string Property { get; }
    public string Column { get; }
    public string StoredValue { get; }   // truncated to MaximumValueLength, control characters escaped; never in Message
    public string Code => SchemaInvestigationCodes.StoredValueUnrecognized;
}
```

The message (04 section 8) names entity, source, row key, property and column, never the value; `ToString()` is not
overridden. Koan.Web copies an `InvalidOperationException` message into a Problem and Koan.Mcp into `execution_error`, so
keeping the value out of `Message` is the enforcement (04 section 2).

## 4. `Koan.Data.Relational.Abstractions` [T3a] (`src/Koan.Data.Relational.Abstractions/`)

- `Orchestration/RelationalColumnFamily.cs` (new, namespace `Koan.Data.Relational.Orchestration`): `Unknown = 0, Text,
  Integer, Real, Decimal, Boolean, Binary, Uuid, Date, Time, Timestamp, TimestampTz, Interval, Json`.
- `Orchestration/RelationalColumnState.cs` (edit): init properties only, positional constructor unchanged:
  `public RelationalColumnFamily Family { get; init; }` and `public bool? HasDefault { get; init; }`.
- `Orchestration/RelationalTableOwnership.cs` (new): `Unspecified = 0` (explicit maps; today's behaviour),
  `Framework = 1` (Koan's Id+Json convention), `Foreign = 2` (Columns layout).
- `Orchestration/RelationalSchemaPolicy.cs` (edit): `public RelationalTableOwnership TableOwnership { get; init; } = RelationalTableOwnership.Unspecified;`
- `Orchestration/IRelationalDdlExecutor.cs` (edit): a DIM with a body:

```csharp
/// <summary>The table as the store holds it, as fully as the store can say, for binding a table Koan did not create.
/// Report-grade: never compared by ColumnMatches. Null when the table (or database) is absent. Never creates.</summary>
Task<RelationalTableShape?> DescribeCatalog(RelationalTableDefinition table, CancellationToken ct = default)
    => Describe(table, ct);
```

- `Mapping/RelationalForeignValueRules.cs` (new, namespace `Koan.Data.Relational.Mapping`): `sealed record` with
  `static Default`, `bool DriverWritesTextScalars { get; init; }`, `bool TimestampTzRequiresUtc { get; init; }`.
- `Mapping/IRelationalMappingDialect.cs` (edit): DIM `RelationalForeignValueRules ForeignValues => RelationalForeignValueRules.Default;`
  Overridden by `SqliteDialect` (`DriverWritesTextScalars = true`) and `NpgsqlDialect` (`TimestampTzRequiresUtc = true`),
  each with a `static readonly` instance.

## 5. `Koan.Data.Relational` (`src/Koan.Data.Relational/`)

### 5.1 [T3a] `Execution/RelationalRepositoryBase.cs` (edit)

The base class gains `IStoreGeneratedIdentity` (section 2.7) in its interface list. New protected members:

```csharp
protected StorageLayout EffectiveLayout { get; }
protected ValueTask<RelationalEntityPlan<TEntity, TKey>> BoundPlan(CancellationToken ct);
protected virtual Task<RelationalTableShape?> DescribeCatalog(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct);  // default throws NotSupportedException
protected RelationalTableDefinition CatalogTable(RelationalEntityPlan<TEntity, TKey> plan);
protected virtual bool JsonTextColumnsQueryable => false;
protected void GuardForeignInsert(RelationalEntityPlan<TEntity, TKey> plan, TEntity model);
protected bool SaveUpdatesInPlace(RelationalEntityPlan<TEntity, TKey> plan, TEntity model);
protected Task UpdateInPlace(RelationalSession session, RelationalEntityPlan<TEntity, TKey> plan, TEntity model, CancellationToken ct);
public ValueTask<bool> IdentityIsStoreGenerated(CancellationToken ct);
```

`EnsureReady` keeps `public Task EnsureReady(CancellationToken ct = default)`; its body becomes async. Semantics: 03a, 03b.

### 5.2 [T3a] Other edits

- `RelationalEntityPlan.cs`: public signatures unchanged; internal `Columns` member (03a section 4); `_generatedSetter`
  rebuilt without `Expression.Compile` (03b D15).
- `Linq/SqlFilterTranslator.cs`: one **internal** constructor overload (03b D13); public constructors unchanged.
- `Orchestration/RelationalSchemaFinding.cs`: `public string? Code { get; init; }`.

### 5.3 [T3b] Edits

- `Mapping/RelationalCommandPlanner.cs`: public signatures unchanged; an internal `AttachRowWriter` (03b section M).
- `RelationalPlanGuard.cs`: an **internal** overload `Validate(MappingPlan, RelationalCommandPlan, IReadOnlySet<string>)`;
  the public overloads unchanged.

## 6. `Koan.Data.Core` [T3a] (`src/Koan.Data.Core/`)

### 6.1 `Storage/EffectiveStoragePolicy.cs` (new, namespace `Koan.Data.Core`)

```csharp
/// <summary>How one Entity is stored on one source (DATA-0183): its layout and whether it is read-only, with the
/// reason for each. The one resolution every pipeline, adapter and outward surface reads.</summary>
public sealed record EffectiveStoragePolicy
{
    public required StorageLayout Layout { get; init; }
    public required string LayoutReason { get; init; }     // StoragePolicyCodes.Layout*
    public required bool ReadOnly { get; init; }
    public required string ReadOnlyReason { get; init; }   // StoragePolicyCodes.ReadOnly* / Writable*
    public required string Source { get; init; }
    public bool IsDefault => LayoutReason == StoragePolicyCodes.LayoutDefault && ReadOnlyReason == StoragePolicyCodes.WritableDefault;
    /// <summary>Pure: reads the Entity's own [Storage] (not inherited), [FrameworkEntity], and the source's Access,
    /// Layout and EntityReadOnly. A null source is resolved as the declarations alone.</summary>
    public static EffectiveStoragePolicy Resolve(Type entityType, DataSourcePlan? source);
}
```

The algorithm is in 03a section 1.

### 6.2 `Storage/EntityStoragePolicies.cs` (new)

```csharp
/// <summary>The policy for callers that hold only a Type (Web, OpenAPI, client.mjs, MCP).</summary>
public static class EntityStoragePolicies
{
    /// <summary>The Entity's policy on its active route under the ambient EntityContext. Pure: resolves the route
    /// decision and constructs no repository. A family variant answers with its root's policy.</summary>
    public static EffectiveStoragePolicy For(Type entityType);
}
```

Implemented in 03a section 1.2 from `AdapterResolver.ResolveDecisionForEntity(Type, ...)` (no repository, no
`MakeGenericType`, no `EntityShape` member). Its internal `RefuseVariantDeclaration(Type)` raises F0e.

### 6.3 `Data.StoragePolicy.cs` (new partial of `Data<TEntity, TKey>`)

```csharp
/// <summary>This Entity's storage policy on the route the ambient context selects.</summary>
public static EffectiveStoragePolicy StoragePolicy { get; }
```

Copy the header and generic constraints of `Data.Lexical.cs` verbatim.

### 6.4 Investigation entry points (unchanged from the earlier contract)

- `Model/EntitySchemaStatics.cs`: `public Task<SchemaInvestigationReport> Investigate(CancellationToken ct = default);`
- `Data.Schema.cs` (new partial): `public static Task<SchemaInvestigationReport> InvestigateSchema(CancellationToken ct = default);`
- `EntitySchemaInvestigation.cs` (new): `public static Task<SchemaInvestigationReport> Investigate(Type entityType, CancellationToken ct = default);`
  and `public static bool TryResolve(string entity, [NotNullWhen(true)] out Type? entityType);`
- `ProjectionResolver.cs`: `public static bool TryExplicitColumnName(PropertyInfo p, [NotNullWhen(true)] out string? name);`
  (`[Column]` ?? property `[StorageName]`; false when neither). `ColumnNameOf` stays byte-identical.

### 6.5 `DataSourceRegistry.cs` (edit)

`SourceDefinition` (public positional record) gains init properties `StorageLayout? Layout` and `bool? ReadOnly`; the
positional parameters are unchanged. Parsing, the framework-key exclusion and `CompilePlan` are in 03a section 1.4.

## 7. `Koan.Jobs` [T3a]

`KoanJobsModule.cs` gains `public override Task Start(IServiceProvider services, CancellationToken ct)` (the
`KoanModule.Start` hook, `src/Koan.Core/KoanModule.cs:60`). No new public type.

## 8. `Koan.Web` [T3a] (`src/Koan.Web/`)

`Endpoints/EntityWriteSurface.cs` (new):

```csharp
/// <summary>Which MVC actions write an Entity, and whether its storage policy refuses them (DATA-0183). The one
/// predicate the 405 filter, OpenAPI and client.mjs share.</summary>
public static class EntityWriteSurface
{
    /// <summary>The Entity an inherited entity write action or a projected transition writes; otherwise null.</summary>
    public static Type? WrittenEntity(ActionDescriptor action);
    /// <summary>True when WrittenEntity is non-null and EntityStoragePolicies.For(it).ReadOnly.</summary>
    public static bool IsRefused(ActionDescriptor action);
}
```

`Filters/ReadOnlyStorageFilter.cs` is internal. `Infrastructure/KoanWebConstants.cs` gains no code: the Problem
word is `StoragePolicyCodes.ReadOnlyRefused`.

## 9. `Koan.Web.OpenApi`, `Koan.Mcp` [T3a]

No new public type. `Koan.Mcp/Execution/McpErrorCodes.cs` gains `public const string ReadOnly = "read_only";`.

## 10. `Koan.Data.Cutover`, `Koan.Web.Admin`, `Koan.Mcp.Operations` [T3a]

- `Options/DataCutoverOptions.cs`: `public List<string> AcknowledgedSourceContainers { get; } = [];` and
  `public List<string> AcknowledgedUnmappedColumns { get; } = [];`
- `Models/DefaultRouteTransitionPlan.cs`, `Models/DefaultRouteTransitionReceipt.cs`: `IReadOnlyList<string> AcknowledgedContainers`
  and `AcknowledgedColumns`, `init`, default `[]`.
- `Contracts/KoanStudioContextResponse.cs`: `KoanStudioEndpoints.SchemaUrl` (`string?`, `init`).
- `Controllers/KoanStudioController.cs`: `[HttpGet("studio/schema")] public async Task<ActionResult<SchemaInvestigationReport>> GetSchema([FromQuery] string? entity, CancellationToken cancellationToken)`.
- `src/Koan.Mcp.Operations/SchemaToolset.cs` (new): `[McpOperationalToolset("schema")] public sealed class SchemaToolset : Toolset`
  with `[McpTool(Name = "koan_schema_investigate", ...)] [McpReadOnly] public Task<object> Investigate(string entity, ClaimsPrincipal? user, CancellationToken ct)`.

## 11. Why each concept exists

| Concept | Why | Why the existing owner cannot serve |
|---|---|---|
| `StorageLayout`, `[Storage(Layout)]` | The Entity-grammar declaration | No attribute expresses "bind native columns" |
| `[Storage(ReadOnly)]` | A guarantee declared in code, on any adapter | `[ReadOnly]` had no consumer and no precedence rule |
| `EffectiveStoragePolicy` | One resolution for pipeline, adapters and five surfaces (Q2) | Each surface deciding alone would drift |
| `[FrameworkEntity]` | A source overlay must not reshape the outbox or ledger | No marker distinguishes framework entities; `IAmbientExempt` means something else and is not on all of them |
| `StorageReadOnlyException` | A refusal with entity, source, reason and correction | `DataSourcePolicyException` describes the source ceiling, not the Entity overlay |
| `IStoreGeneratedIdentity` | Validation must skip Id rules for catalog-generated keys (rule 5) | `IDataMappingPlans` knows only explicit maps |
| `DataCaps.Schema.ColumnsLayout` | The pipeline must know whether the adapter honours Columns | No token says so |
| `RelationalColumnFamily`, `Family`, `HasDefault` | Codec choice and write fences | `RelationalColumnState` has neither |
| `DescribeCatalog` | A full description without changing `Describe`'s null-state contract | `Describe` returns null states on five of six stores |
| `RelationalTableOwnership` | Three schema laws without new entry points | `StorageLifecycle` has no "convention" state |
| `BoundPlan` | A catalog read is async and `Plan()` is synchronous | - |
| `[Stored]`, `[StoredValue]`, custom codec | The catalog cannot say what values mean | Explicit maps need a codec class per column |
| `EntityRowConverter<TEntity>`, `IRowConverterColumns`, `[RowConverter<T>]` | Split, merged and packed columns | No per-binding codec spans several columns |
| `StoredValueException` | The read failure names row key and column in its message and the value in a typed property (owner decision 9), so no Problem, MCP result or log carries the value | `MappingValueException` names only plan and binding |
| `EntityWriteSurface` | One predicate for three Web surfaces | - |
| Report types, `SchemaInvestigate`, `DataCaps.Schema.Investigation` | Typed evidence through a gate, not a catch | `SchemaValidate` returns an untyped dictionary |
| Cutover acknowledgements | `__EFMigrationsHistory` and unmapped columns are normal in legacy databases | DATA-0111 names the remedy |
