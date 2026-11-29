---
type: GUIDE
domain: framework
title: "T3 implementation contract 05 - schema investigation"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a (T3b additions marked) under accepted DATA-0183; not implemented; anchors verified at 0aae5ab73
---

# 05 - Schema investigation: report, cross-adapter mechanism, Studio and MCP

**Catalog-only (ruling Q4).** Investigation reads catalog metadata and nothing else: no row, no sample, no count, no DDL,
no readiness, no provisioning. Every step below honours that; a spec asserts zero row I/O.

## 1. Report types [T3a] (namespace `Koan.Data.Abstractions.Diagnostics`, one file per type)

Rules: `required`/`init` members only (never positional); strings rather than `Type` (System.Text.Json refuses `Type`);
never a row value, connection string or server name.

```csharp
public sealed record SchemaInvestigationReport
{
    public required string Entity { get; init; }                 // Type.FullName
    public required string Source { get; init; }
    public required string Provider { get; init; }
    public required SchemaParadigm Paradigm { get; init; }
    public string? Layout { get; init; }                         // "document" | "columns" | "declared-map" | null
    public string? LayoutReason { get; init; }                   // StoragePolicyCodes layout reason
    public bool ReadOnly { get; init; }                          // EffectiveStoragePolicy.ReadOnly
    public string? ReadOnlyReason { get; init; }
    public string? Container { get; init; }                      // catalog spelling, "schema.table" when qualified
    public bool? ContainerExists { get; init; }
    public IReadOnlyList<string> PrimaryKey { get; init; } = [];
    public IReadOnlyList<SchemaPropertyBinding> Properties { get; init; } = [];
    public IReadOnlyList<SchemaPhysicalColumn> Columns { get; init; } = [];
    public IReadOnlyList<SchemaInvestigationFinding> Findings { get; init; } = [];
    public bool ReadsServiceable { get; init; }
    public bool WritesServiceable { get; init; }
    public string? SuggestedEntitySource { get; init; }
}

public enum SchemaParadigm { Unknown = 0, Absent = 1, RelationalDocument = 2, RelationalFlatColumns = 3, DocumentStore = 4, KeyValue = 5 }

public enum SchemaBindingState { Bound = 0, BoundByAlias = 1, ReadOnly = 2, Unbound = 3, Ambiguous = 4, NotPersisted = 5, InDocument = 6 }
// T3b appends: Converted = 7 (a property a row converter claims)

public sealed record SchemaPropertyBinding
{
    public required string Property { get; init; }
    public required string ClrType { get; init; }
    public required SchemaBindingState State { get; init; }
    public string? Column { get; init; }
    public string? Rule { get; init; }        // declared | exact | case | fold | renamed-from | primary-key | converter (T3b)
    public string? NativeType { get; init; }
    public string? Family { get; init; }
    public string? Encoding { get; init; }    // codec id, "driver", or (T3b) the stored codec id or "converter:{type}"
    public bool Filterable { get; init; }
    public bool Rangeable { get; init; }
    public bool Orderable { get; init; }
    public string? Caveat { get; init; }
}

public sealed record SchemaPhysicalColumn
{
    public required string Name { get; init; }
    public string? NativeType { get; init; }
    public string? Family { get; init; }
    public bool? Nullable { get; init; }
    public bool? HasDefault { get; init; }
    public bool IsGenerated { get; init; }
    public bool IsComputed { get; init; }
    public bool IsKey { get; init; }
    public string? BoundTo { get; init; }            // property, "converter:{type}" (T3b), or null when unmapped
    public string? SuggestedProperty { get; init; }
}

public enum SchemaFindingSeverity { Info = 0, Warning = 1, Refusal = 2 }

public sealed record SchemaInvestigationFinding
{
    public required string Code { get; init; }
    public required SchemaFindingSeverity Severity { get; init; }
    public required string Subject { get; init; }    // property, column, "Table", "Entity"
    public required string Detail { get; init; }
    public string? Correction { get; init; }
}
```

## 2. Cross-adapter mechanism [T3a]

- `Customer.Schema.Investigate(ct)` calls `EntitySchemaStatics<TEntity>.Investigate`, which calls
  `IEntityTransitionOps<TEntity>.InvestigateSchema(ct)` (added to the internal interface at `EntityShape.cs:172`, implemented in
  `EntityOperations<TEntity, TKey>` at `:180` as `=> Data<TEntity, TKey>.InvestigateSchema(ct)`; not added to the public
  `IEntityOperations<TEntity>`). The lookup copies `Backfill`'s: `shape.Ops as IEntityTransitionOps<TEntity> ?? throw ...`.
- `Data<TEntity, TKey>.InvestigateSchema(ct)` (`src/Koan.Data.Core/Data.Schema.cs`):

```csharp
public static Task<SchemaInvestigationReport> InvestigateSchema(CancellationToken ct = default)
{
    var repo = Repo;
    var caps = DataCaps.Describe(repo, repo.GetType().Name);
    if (caps.Has(DataCaps.Schema.Investigation) && repo is IInstructionExecutor<TEntity> exec)
        return exec.ExecuteAsync<SchemaInvestigationReport>(new Instruction(DataInstructions.SchemaInvestigate), ct);
    return Task.FromResult(SchemaInvestigationFallback.Compose(typeof(TEntity), StoragePolicy, ProviderName(caps, repo)));
}
```

  No exception catch: the capability token is the gate. `EntityInterceptorPipeline` and `CachedRepository` forward the inner
  repository's capabilities (`EntityInterceptorPipeline.cs:427`, `CachedRepository.cs:128`).
- **Fallback** (`src/Koan.Data.Core/Diagnostics/SchemaInvestigationFallback.cs`, internal static): `Paradigm = Unknown`,
  `Layout = null`, `ReadOnly`/`ReadOnlyReason` from the policy, `ReadsServiceable = WritesServiceable = false`, one Info
  `koan.data.schema.investigation-unsupported` ("The {provider} adapter on source '{source}' does not answer schema
  investigation; Koan reports nothing it has not read.", correction "Use Data.Source(\"{source}\").Inspect() for
  container-level inspection."). No I/O. Mongo, Couchbase, CouchDb, DynamoDb, Redis, InMemory and Json land here.
- **Pipeline carve-outs:** 03b P5.
- **Non-generic entry** (`src/Koan.Data.Core/EntitySchemaInvestigation.cs`): `TryResolve` over
  `KoanRegistry.GetDiscoveredImplementors(typeof(IEntity))` filtered `IsClass && !IsAbstract && !ContainsGenericParameters`
  (the filter of `DataApplicationManifest.cs:47-48`): exact `FullName` Ordinal, else a unique `Name` OrdinalIgnoreCase.
  `Investigate(type, ct)` is `EntityShape.For(type).InvestigateSchemaUntyped(ct)`, a new
  `internal abstract Task<SchemaInvestigationReport> InvestigateSchemaUntyped(CancellationToken ct);` beside
  `GetBoxedUntyped` (`:1184`), overridden beside `:1477`. No `MakeGenericType`.

## 3. Relational answer [T3a] (`src/Koan.Data.Relational/Execution/RelationalRepositoryBase.Schema.cs`, new partial)

The partial declares `public abstract partial class RelationalRepositoryBase<TEntity, TKey>` and omits the base list and
constraints, as `RelationalRepositoryBase.Lexical.cs` does. `internal async Task<SchemaInvestigationReport> InvestigateCore(CancellationToken ct)`:

- **Invariants.** Never `Ready`, never `Plan()` for Columns, never DDL, **never a row read**; never binds and never fills
  `_columnsPlan`.
1. **Address.** Explicit map: `DeclaredMapping.Container`; otherwise `DefaultStorageAddress(ResolveTableName())`. An ambient
   partition is honoured for Document and refused (F4) for Columns.
2. **Probe.** `CreateEntityPlan(RelationalColumnsMapping.Probe(...))`.
3. **Catalog.** `await DescribeCatalog(probe, ct)`. Catch **only** `System.Data.Common.DbException`: add Warning
   `koan.data.schema.catalog-unreachable` ("Catalog of {T} could not be read ({exceptionTypeName}).", no message text) and stop
   with `Paradigm = Unknown`.
4. **Paradigm.** `null` gives `Absent`; a column equal (OrdinalIgnoreCase) to the document column (`"Json"`, or an explicit
   map's root Object binding name) with `Identity` exactly `["Id"]` gives `RelationalDocument`; else `RelationalFlatColumns`.
5. **Layout and findings.**
   - Explicit map: `Layout = "declared-map"`; map `ValidateSchema(Plan(), ct)` findings (`Code ?? "koan.data.schema.validation"`,
     `Corrective` to Refusal).
   - Columns: `Layout = "columns"`; `RelationalColumnsMapping.Resolve(... ReportMode: true)`.
   - Document: `Layout = "document"`; (a) `RelationalFlatColumns`: Warning `layout-detected-columns` ("Table {T} has no Koan
     document column; {E} is configured for the Document layout.", correction "Declare [Storage(Layout =
     StorageLayout.Columns)] on {E} or set Koan:Data:Sources:{S}:Layout=Columns."), then the dry run (`Resolve` in report mode;
     findings prefixed by Info `koan.data.schema.dry-run`); (b) `RelationalDocument`: every persisted property `InDocument`;
     extra columns give Info `unowned-columns` (Firebird shadow columns or another writer's data); (c) `Absent`: Info "Table {T}
     does not exist; Koan creates it on first use" when `SourcePlan.UsesLegacyProvisioningReadiness`, else the `table-absent`
     text adapted to Document.
   - [T3b] Each declared `[Stored]` on a Document entity adds Info `stored-not-applicable`; a `[RowConverter<T>]` on a Document
     entity adds Info `converter-not-applicable`; on Columns, claimed properties are `Converted` with `Rule = "converter"`.
6. **Serviceability.** `ReadsServiceable`: Columns, no Refusal; Document, `RelationalDocument` or `Absent` under Managed+ReadWrite;
   explicit map, `validation.IsServiceable`. `WritesServiceable = ReadsServiceable && !_layout.Policy.ReadOnly && SourcePlan.Access == ReadWrite`,
   and for Columns also `!InsertsRefused` (adding the W3 text as a Warning) and `HasWritableColumn`.
7. **Identity fields.** `Provider = ProviderName`, `Source = SourcePlan.Source`, `Entity = typeof(TEntity).FullName`,
   `Container` in catalog spelling (else `CatalogTable(probe)` as `schema.table`), `LayoutReason`, `ReadOnly`, `ReadOnlyReason`
   from `_layout`.

## 4. Suggestion rules (report mode)

**`SuggestedProperty`** for an unmapped column `c`: split on `_`, `-` and space and PascalCase each part (an all-upper part is
lowered then capitalised); a separator-free all-lower or all-upper name is capitalised once (`EMAIL` and `email` give `Email`);
otherwise the first letter is upper-cased. Type by family: Text `string`; Integer `int` for `int`/`integer`/`int4`/`INT`, `short`
for `smallint`/`int2`, else `long`; Real `double`; Decimal `decimal`; Boolean `bool`; Binary `byte[]`; Uuid `Guid`; Date
`DateOnly`; Time `TimeOnly`; Timestamp `DateTime`; TimestampTz `DateTimeOffset`; Interval `TimeSpan`; Json `string` with
`// JSON: replace string with a class to bind it structurally`; Unknown `string`. `?` when nullable. `[Column("{c}")] ` only
when `Fold(name) != Fold(c)`. Example: `[Column("x")] public long? LegacyFlag { get; set; }`.

**`SuggestedEntitySource`** (flat tables and dry runs):

```csharp
using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;

[Storage(Name = "{table}", Layout = StorageLayout.Columns)]
public class {EntityName} : {Entity | Entity<int> | Entity<long> | Entity<Guid>}   // by key family; "// key is store-generated" when IsGenerated
{
    // one line per non-key column, per SuggestedProperty, in catalog order
}
```

A suggestion never proposes `DateTimeOffset` for a Timestamp (no offset) column (ruling Q3); it proposes `DateTime`.

## 5. Studio route [T3a]

The action on `KoanStudioController` (`src/Koan.Web.Admin/Controllers/KoanStudioController.cs`), so the
`KoanAdminAuthorizationFilter` exact-type `isStudio` check and the admin policy apply:

```csharp
[HttpGet("studio/schema")]
public async Task<ActionResult<SchemaInvestigationReport>> GetSchema([FromQuery] string? entity, CancellationToken cancellationToken)
{
    if (!IsActive()) return NotFound();             // KoanEnv.Gate.DevelopmentOnly && Enabled && StudioEnabled (:113-116)
    if (string.IsNullOrWhiteSpace(entity) || !EntitySchemaInvestigation.TryResolve(entity, out var type)) return NotFound();
    var report = await EntitySchemaInvestigation.Investigate(type, cancellationToken);
    Response.Headers.CacheControl = "no-store";
    return Ok(report);
}
```

`GET {studio-root}/studio/schema?entity=...` (default root `_koan`); the literal segment outranks `studio/{**asset}`, as
`studio/context` does. `GetContext` sets `SchemaUrl = $"/{studioRoute}/studio/schema"` on `KoanStudioEndpoints` with an
object initializer. This is the first Studio action that does store I/O; it is catalog-only. The UI tab is T4.

## 6. MCP tool [T3a] (`src/Koan.Mcp.Operations/SchemaToolset.cs`)

Tool `koan_schema_investigate`, toolset key `schema`, flag `Koan:Mcp:Operations:Schema=true` (default off;
`McpServerOptions.Operations` is a `Dictionary<string,bool>`, `src/Koan.Mcp/Options/McpServerOptions.cs:101`), grant `@ops:schema`.

```csharp
[McpTool(Name = "koan_schema_investigate", Description = "Investigate how one Entity binds its store's schema (read-only; catalog only, no rows). Requires an @ops:schema grant.")]
[McpReadOnly]
public async Task<object> Investigate(string entity, ClaimsPrincipal? user, CancellationToken ct)
{
    await OpsGate.RequireGrant(user, ToolsetKey, ct);
    if (!EntitySchemaInvestigation.TryResolve(entity, out var type))
        return new { error = SchemaInvestigationCodes.EntityUnknown, entity,
                     correction = "Pass an Entity's full type name or a unique short name." };
    return await EntitySchemaInvestigation.Investigate(type, ct);
}
```

Anonymous and STDIO callers are refused by `OpsGate` (`OpsGate.RequireGrant`, used the same way at `CacheToolset.cs:34`); no
STDIO exemption. Accompanying edits: `McpOperationsModule.Report` lists `jobs,cache,schema`; the `Koan:Mcp:Operations:{Jobs,Cache}`
doc comment becomes `{Jobs,Cache,Schema}`; the README and TECHNICAL toolset tables; the csproj `Description`; an explicit
`ProjectReference` to `..\Koan.Data.Core\Koan.Data.Core.csproj`. The toolset key is one `internal const string ToolsetKey = "schema";`
on `SchemaToolset`, used by both the attribute and the `RequireGrant` call (the siblings repeat their literals; this one does not).
