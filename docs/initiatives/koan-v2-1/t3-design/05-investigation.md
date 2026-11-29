---
type: GUIDE
domain: framework
title: "T3 design contract 05 - schema investigation"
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

# 05 — SchemaInvestigationReport: records, cross-adapter mechanism, Studio and MCP

## 1. Record definitions

File: `src/Koan.Data.Abstractions/Diagnostics/SchemaInvestigationReport.cs`, namespace `Koan.Data.Abstractions.Diagnostics`.

**Rules for the report types:**
- Use `required`/`init` members only, never positional, so the types can grow additively.
- Use strings rather than `Type`. System.Text.Json refuses `System.Type`, and the report must serialize for Studio and MCP.
- Never carry row values, connection strings or server names.

```csharp
public sealed record SchemaInvestigationReport
{
    public required string Entity { get; init; }                 // Type.FullName
    public required string Source { get; init; }                 // route source name
    public required string Provider { get; init; }               // adapter provider id, e.g. "sqlite"
    public required SchemaParadigm Paradigm { get; init; }       // what the store holds
    public string? Layout { get; init; }                         // "document" | "columns" | "declared-map" | null (non-relational)
    public string? LayoutReason { get; init; }                   // layout-* reason code from 03a §1
    public string? Container { get; init; }                      // catalog spelling, "schema.table" when qualified
    public bool? ContainerExists { get; init; }                  // null when the store cannot say
    public IReadOnlyList<string> PrimaryKey { get; init; } = [];
    public IReadOnlyList<SchemaPropertyBinding> Properties { get; init; } = [];
    public IReadOnlyList<SchemaPhysicalColumn> Columns { get; init; } = [];
    public IReadOnlyList<SchemaInvestigationFinding> Findings { get; init; } = [];
    public bool ReadsServiceable { get; init; }
    public bool WritesServiceable { get; init; }
    public string? SuggestedEntitySource { get; init; }          // C#; present for flat tables and dry runs
}

public enum SchemaParadigm { Unknown = 0, Absent = 1, RelationalDocument = 2, RelationalFlatColumns = 3, DocumentStore = 4, KeyValue = 5 }

public enum SchemaBindingState { Bound = 0, BoundByAlias = 1, ReadOnly = 2, Unbound = 3, Ambiguous = 4, NotPersisted = 5, InDocument = 6 }

public sealed record SchemaPropertyBinding
{
    public required string Property { get; init; }
    public required string ClrType { get; init; }                // Type.ToString() of the property type
    public required SchemaBindingState State { get; init; }
    public string? Column { get; init; }
    public string? Rule { get; init; }                           // declared | exact | case | fold | renamed-from | primary-key
    public string? NativeType { get; init; }
    public string? Family { get; init; }                         // RelationalColumnFamily name
    public string? Encoding { get; init; }                       // codec id or "driver"
    public bool Filterable { get; init; }                        // Eq
    public bool Rangeable { get; init; }
    public bool Orderable { get; init; }
    public string? Caveat { get; init; }                         // caveat code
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
    public string? BoundTo { get; init; }                        // property name, or null when unmapped
    public string? SuggestedProperty { get; init; }              // C# line for an unmapped column
}

public enum SchemaFindingSeverity { Info = 0, Warning = 1, Refusal = 2 }

public sealed record SchemaInvestigationFinding
{
    public required string Code { get; init; }                   // SchemaInvestigationCodes
    public required SchemaFindingSeverity Severity { get; init; }
    public required string Subject { get; init; }                // property, column, "Table", "Entity"
    public required string Detail { get; init; }                 // 04 text
    public string? Correction { get; init; }
}
```

## 2. Cross-adapter mechanism

**Verbs.**
- `Customer.Schema.Investigate(ct)` calls `EntitySchemaStatics<TEntity>.Investigate`, which calls `IEntityTransitionOps<TEntity>.InvestigateSchema(ct)`.
- The internal interface (`EntityShape.cs:172`) gains `Task<SchemaInvestigationReport> InvestigateSchema(CancellationToken ct);`.
- It is implemented by `EntityOperations<TEntity, TKey>` (`:180`) as `=> Data<TEntity, TKey>.InvestigateSchema(ct)`.
- It is **not** added to the public `IEntityOperations<TEntity>`.
- `EntitySchemaStatics.Investigate` copies the existing `Backfill` lookup: `shape.Ops as IEntityTransitionOps<TEntity> ?? throw new InvalidOperationException(...)`.

**`Data<TEntity, TKey>.InvestigateSchema(ct)`** (`src/Koan.Data.Core/Data.Schema.cs`):

```csharp
public static Task<SchemaInvestigationReport> InvestigateSchema(CancellationToken ct = default)
{
    var repo = Repo;
    var caps = DataCaps.Describe(repo, repo.GetType().Name);
    if (caps.Has(DataCaps.Schema.Investigation) && repo is IInstructionExecutor<TEntity> exec)
        return exec.ExecuteAsync<SchemaInvestigationReport>(
            new Instruction(DataInstructions.SchemaInvestigate), ct);
    return Task.FromResult(SchemaInvestigationFallback.Compose(typeof(TEntity), SourceName(repo), ProviderName(caps, repo)));
}
```

- `SourceName(repo)` is `(repo as EntityInterceptorPipeline<TEntity,TKey>)?.RouteBinding?.Plan.Source ?? "Default"`. This is verified: `DataRouteBinding(DataSourcePlan Plan, ...)` is at `Routing/DataRouteBinding.cs:15`, and `Data.cs:55-58` reads `RouteBinding` the same way.
- `ProviderName` is the provider id `DataCaps.Describe` was given; otherwise `repo.GetType().Name`.
- **There is no exception catch.** The capability token is the gate. MEMORY: "a defensive catch wider than its comment".

**Fallback** (`src/Koan.Data.Core/Diagnostics/SchemaInvestigationFallback.cs`, internal static) returns:
- `Paradigm = Unknown`, `Layout = null`, `ReadsServiceable = false`, `WritesServiceable = false`;
- one Info finding:
  - Code `koan.data.schema.investigation-unsupported`;
  - Subject `"Entity"`;
  - Detail "The {provider} adapter on source '{source}' does not answer schema investigation; Koan reports nothing it has not read.";
  - Correction "Use Data.Source(\"{source}\").Inspect() for container-level inspection."

It does no I/O and invents no shape. Mongo, Couchbase, CouchDb, DynamoDb, Redis, InMemory and Json land here in v1. `DocumentStore`/`KeyValue` paradigm answers are deferred: they are adapter-declared, and the enum values ship now so adding them later is additive.

**Pipeline carve-outs** (`src/Koan.Data.Core/Pipeline/Interceptors/EntityInterceptorPipeline.Facets.cs`):
1. `:130`: the scope guard condition `!_scope.IsEmpty && instruction.Name != DataInstructions.EnsureCreated` gains `&& instruction.Name != DataInstructions.SchemaInvestigate`. The instruction reads catalog only and no rows, so there is no scope guarantee to preserve.
2. `InstructionCarriesNoRows` (`:166-167`) adds `or DataInstructions.SchemaInvestigate`. It then runs under `SchemaInstructionOperation` and skips `GuardRawAgainstActiveScope`.
3. The lifecycle guard (`:124-128`) already passes Read-effect instructions, and `_sourcePlan.Demand(Read)` already applies. Neither needs an edit.

`CachedRepository` needs **no edit**: `ChangesRows` (`:123-126`) excludes Read-effect instructions.

Capability forwarding is verified on both layers:
- `EntityInterceptorPipeline` implements `IDescribesCapabilities` (`EntityInterceptorPipeline.cs:46`) and forwards the inner repository's capabilities (`:427`).
- `CachedRepository` does the same (`:128`).

So `DataCaps.Describe(Repo, ...)` sees the adapter's token, exactly as `Data.Capabilities` (`Data.cs:70-77`) does.

**Non-generic entry** (`src/Koan.Data.Core/EntitySchemaInvestigation.cs`):
- `TryResolve(entity, out type)`:
  - Candidates are `KoanRegistry.GetDiscoveredImplementors(typeof(IEntity))`, filtered to `IsClass && !IsAbstract && !ContainsGenericParameters` (the same filter as `DataApplicationManifest.cs:46-50`).
  - Try an exact `FullName` Ordinal match first.
  - Otherwise accept a unique `Name` OrdinalIgnoreCase match.
  - Otherwise return false.
- `Investigate(type, ct)` → `EntityShape.For(type).InvestigateSchemaUntyped(ct)`.
  - New `internal abstract Task<SchemaInvestigationReport> InvestigateSchemaUntyped(CancellationToken ct);` on `EntityShape` (beside `GetBoxedUntyped`, `:1184`).
  - It is overridden in `EntityShape<TEntity>` as `EntityShape<TEntity>.Current`-free: `=> ((IEntityTransitionOps<TEntity>)Ops).InvestigateSchema(ct)`, following the `GetBoxedUntyped` override at `:1477`.
  - There is no `MakeGenericType`.

## 3. Relational answer (`src/Koan.Data.Relational/Execution/RelationalRepositoryBase.Schema.cs`, new partial)

`internal async Task<SchemaInvestigationReport> InvestigateCore(CancellationToken ct)` is invoked from the `ExecuteAsync` case (03b §B). Its invariants:
- **It never calls `Ready`, never calls `Plan()` for Columns, and never issues DDL or a row read.**
- It never binds and never fills `_columnsPlan`. Investigation is side-effect free.

**Steps:**
1. **Container address.** For an explicit map: `DeclaredMapping.Container`. Otherwise: `DefaultStorageAddress(ResolveTableName())`. An ambient partition is honoured for Document (it names a partition table) and refused for Columns with F4.
2. **Probe.** `probe = CreateEntityPlan(RelationalColumnsMapping.Probe(...))`.
3. **Catalog.** `catalog = await DescribeCatalog(probe, ct)`.
   - Catch **only** `System.Data.Common.DbException`. On that, add a Warning `koan.data.schema.catalog-unreachable` whose Detail is "Catalog of {T} could not be read ({exceptionTypeName})." with no message text (it may carry server names), and stop with `Paradigm = Unknown`.
4. **Paradigm from the catalog:**
   - `catalog is null` → `Absent`;
   - catalog has a column equal (OrdinalIgnoreCase) to `"Json"` **and** `catalog.Identity` is exactly `["Id"]` (OrdinalIgnoreCase) → `RelationalDocument`;
   - otherwise `RelationalFlatColumns`.
   - The `"Json"`/`"Id"` names are the convention defaults in `RelationalManagedMapping.Compile` (`:14-16`).
   - For an explicit map, use its own root Object binding name, if any, instead of `"Json"`.
5. **Layout and findings.**
   - **Explicit map.** `Layout = "declared-map"`. Map `ValidateSchema(Plan(), ct)` findings (which do not provision) into report findings, using `RelationalSchemaFinding.Code ?? "koan.data.schema.validation"` and `Corrective` → `Refusal`.
   - **Columns.** `Layout = "columns"`. Call `RelationalColumnsMapping.Resolve(... ReportMode: true)`. Properties, columns, findings and the suggestion come from it.
   - **Document.** `Layout = "document"`, then:
     - (a) If the paradigm is `RelationalFlatColumns`, add a Warning `koan.data.schema.layout-detected-columns`: "Table {T} has no Koan document column; {E} is configured for the Document layout." Its Correction is "Declare [StorageLayout(RelationalLayout.Columns)] on {E} or set Koan:Data:Sources:{S}:Layout=Columns." Then run `Resolve(... ReportMode: true)` as a **dry run**, and copy its Properties/Columns/Findings and `SuggestedEntitySource` (findings prefixed by the Info "dry run: what the Columns layout would bind").
     - (b) If the paradigm is `RelationalDocument`, Properties are `InDocument` for every persisted property and Columns lists the catalog. Columns other than `Id`, `Json` and the plan's projected columns add one Info `koan.data.schema.unowned-columns`: "{n} column(s) in {T} are not named by Koan's mapping ({list}); they may be adapter-maintained (for example Firebird shadow columns) or another writer's data." It is deliberately not a readiness finding: explain the outlier, do not flatten it.
     - (c) If the paradigm is `Absent`: an Info "Table {T} does not exist; Koan creates it on first use" when `SourcePlan.UsesLegacyProvisioningReadiness`; otherwise the Refusal `table-absent` text adapted to Document.
6. **Serviceability.**
   - `ReadsServiceable`:
     - Columns: no Refusal;
     - Document: `RelationalDocument`, or `Absent` under Managed+ReadWrite;
     - explicit map: `validation.IsServiceable`.
   - `WritesServiceable = ReadsServiceable && SourcePlan.Access == ReadWrite`. For Columns it is also false when `RequiredUnmapped` is non-empty; in that case add the Warning W3 text as a finding.
7. **Identity fields.**
   - `Provider` = `ProviderName`, `Source` = `SourcePlan.Source`, `Entity` = `typeof(TEntity).FullName`.
   - `Container` = the catalog spelling of the table (when present), else `CatalogTable(probe).ToString()` rendered as `schema.table`.

## 4. Suggestion rules (used by `Resolve` in report mode)

**`SuggestedProperty`** for an unmapped column `c`:
- **Name:**
  - Split `c` on `_`, `-` and space, and PascalCase each part. A part that is all upper-case is lowered and then capitalised.
  - A column with no separators that is all lower-case or all upper-case is capitalised once (`EMAIL` → `Email`, `email` → `Email`).
  - Otherwise the original casing is kept, with the first letter upper-cased.
- **Type, by Family:**

  | Family | CLR type |
  |---|---|
  | Text | `string` |
  | Integer | `int` when NativeType is `int`/`integer`/`int4`/`INT`; `short` for `smallint`/`int2`; otherwise `long` |
  | Real | `double` |
  | Decimal | `decimal` |
  | Boolean | `bool` |
  | Binary | `byte[]` |
  | Uuid | `Guid` |
  | Date | `DateOnly` |
  | Time | `TimeOnly` |
  | Timestamp | `DateTime` |
  | TimestampTz | `DateTimeOffset` |
  | Interval | `TimeSpan` |
  | Json | `string` (with trailing comment `// JSON: replace string with a class to bind it structurally`) |
  | Unknown | `string` |

- **Nullability:** append `?` when `Nullable == true` (value and reference types alike).
- **Attribute:** prefix `[Column("{c}")] ` only when `Fold(name) != Fold(c)`.
- **Result:** `[Column("x")] public long? LegacyFlag { get; set; }`.

**`SuggestedEntitySource`** (flat tables and dry runs):

```csharp
[Storage(Name = "{table}")]
[StorageLayout(RelationalLayout.Columns)]
public class {EntityName} : {Entity | Entity<int> | Entity<long> | Entity<Guid>}   // by PK family; "// key is store-generated" when IsGenerated
{
    // one line per non-key column, per the SuggestedProperty rule, in catalog order
}
```

- The key column produces no property, because Rule `primary-key` binds `Id`.
- `using System.ComponentModel.DataAnnotations.Schema;` and `using Koan.Data.Abstractions.Annotations;` are emitted first.

## 5. Studio route

**Action** on the existing `KoanStudioController` (`src/Koan.Web.Admin/Controllers/KoanStudioController.cs`). It is the same controller, so the `KoanAdminAuthorizationFilter` exact-type `isStudio` check and the admin policy apply.

```csharp
[HttpGet("studio/schema")]
public async Task<ActionResult<SchemaInvestigationReport>> GetSchema([FromQuery] string? entity, CancellationToken cancellationToken)
{
    if (!IsActive()) return NotFound();                 // KoanEnv.Gate.DevelopmentOnly && Enabled && StudioEnabled (:113-116)
    if (string.IsNullOrWhiteSpace(entity) || !EntitySchemaInvestigation.TryResolve(entity, out var type))
        return NotFound();
    var report = await EntitySchemaInvestigation.Investigate(type, cancellationToken);
    Response.Headers.CacheControl = "no-store";
    return Ok(report);
}
```

**Routing and context:**
- **Route:** `GET {studio-root}/studio/schema?entity={FullName or unique short name}`. The default root is `_koan`, so `GET /_koan/studio/schema?entity=...`. A literal segment outranks the existing `studio/{**asset}` catch-all, just as `studio/context` already does.
- **Context:** `GetContext` sets `SchemaUrl = $"/{studioRoute}/studio/schema"` on `KoanStudioEndpoints` with an object initializer after the positional arguments.
- **First store I/O from Studio.** This is the first Studio action that does store I/O. That I/O is read-only and catalog-only, and DATA-0183 states it.

**Deferred to T4:** the UI tab (`wwwroot/studio/*`).

## 6. MCP tool

**File:** `src/Koan.Mcp.Operations/SchemaToolset.cs`.
- **Tool id:** `koan_schema_investigate`.
- **Toolset key:** `schema`.
- **Config flag:** `Koan:Mcp:Operations:Schema=true`, default OFF. `McpServerOptions.Operations` is a `Dictionary<string,bool>`, so Koan.Mcp needs no change (`src/Koan.Mcp/Options/McpServerOptions.cs:101`).
- **Grant:** `@ops:schema`.

```csharp
[McpTool(Name = "koan_schema_investigate", Description = "...")]
[McpReadOnly]
public async Task<object> Investigate(string entity, ClaimsPrincipal? user, CancellationToken ct)
{
    await OpsGate.RequireGrant(user, "schema", ct);
    if (!EntitySchemaInvestigation.TryResolve(entity, out var type))
        return new { error = SchemaInvestigationCodes.EntityUnknown, entity,
                     correction = "Pass an Entity's full type name or a unique short name." };
    return await EntitySchemaInvestigation.Investigate(type, ct);
}
```

**Gating:**
- **Anonymous and STDIO callers are refused**, by `OpsGate` law. DATA-0183 states it: a local STDIO agent reaches the same report through Studio in Development, or through the authenticated HTTP MCP transport with an `@ops:schema` grant.
- **No STDIO exemption is granted.** Schema metadata of a production database is sensitive.

**Accompanying edits:**
- `McpOperationsModule.Report` (`:31`): `available jobs,cache,schema`.
- The `Koan:Mcp:Operations:{Jobs,Cache}` doc comment becomes `{Jobs,Cache,Schema}`.
- `README.md` and `TECHNICAL.md` toolset tables.
- The csproj `Description`.
- An explicit `ProjectReference` to `..\Koan.Data.Core\Koan.Data.Core.csproj` in `Koan.Mcp.Operations.csproj`. It is already transitive through `Koan.Jobs`; making it explicit documents the dependency.

**New code constant:** `SchemaInvestigationCodes.EntityUnknown = "koan.data.schema.entity-unknown"`.
