---
type: GUIDE
domain: framework
title: "T3 implementation contract 06 - cutover"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a under accepted DATA-0183; not implemented; anchors verified at 0aae5ab73
---

# 06 - Cutover [T3a]: what changes and the proof

## 1. Why Cutover must change

- **The DATA-0111 conflict.** DATA-0111 rejects roots with an explicit compatibility mapping
  (`DefaultRouteTransitionService.cs:286-292`). A Columns binding is a compatibility mapping, so letting it pass because it is
  not registered in `IDataMappingPlans` would be evasion by naming. DATA-0183 amends DATA-0111's mapping clause: a Columns
  root is a cutover **source** when every source column is bound or acknowledged, the binding refuses nothing, and the proof
  asserts against **raw seed literals** (a lossy decode would verify green Koan-to-Koan).
- **The target.** A Columns target is refused: targets must be empty (`:237-242`) and Columns never creates tables.
- **The legacy inventory.** Every EF database has `__EFMigrationsHistory`, which blocks `source-inventory` (`:262-272`) today.
- **Read-only (ruling Q2).** A legacy Entity declared `[Storage(ReadOnly = true)]` stays read-only on the legacy source and is
  made writable on the target with `Koan:Data:Sources:{target}:ReadOnly=false`, recorded as the `writable-source-setting`
  election. The copy itself goes through the raw typed repository (`DataApplicationManifest.cs:215-216`), which bypasses the
  pipeline: it is a migration operation governed by the target's `Access` ceiling (DATA-0111 already requires Managed +
  ReadWrite), not by the Entity's overlay.

## 2. Code changes

### 2.1 Core accessor (`src/Koan.Data.Core/Composition/DataApplicationManifest.cs`; T3a-2)

`internal interface IDataEntityRootAccessor` (`:179-192`) gains
`Task<SchemaInvestigationReport?> Investigate(IDataAdapterFactory factory, string source, CancellationToken ct);`.
`DataEntityRootAccessor<TEntity>` (`:198`) implements it:

```csharp
public async Task<SchemaInvestigationReport?> Investigate(IDataAdapterFactory factory, string source, CancellationToken ct)
{
    var repository = factory.Create<TEntity, string>(services, source);
    var capabilities = DataCaps.Describe(repository, factory.Provider);
    return capabilities.Has(DataCaps.Schema.Investigation) && repository is IInstructionExecutor<TEntity> exec
        ? await exec.ExecuteAsync<SchemaInvestigationReport>(new Instruction(DataInstructions.SchemaInvestigate), ct).ConfigureAwait(false)
        : null;
}
```

The raw repository bypasses the pipeline, as `Open` does; the relational `ExecuteAsync` case still demands Read.
`Koan.Data.Cutover` has `InternalsVisibleTo` from Core (`src/Koan.Data.Core/AssemblyInfo.cs:10`).

### 2.2 Options (`src/Koan.Data.Cutover/Options/DataCutoverOptions.cs`)

`AcknowledgedSourceContainers` and `AcknowledgedUnmappedColumns` ([02](02-public-surface.md) section 10), bound from
`Koan:Data:Cutover:*` by the existing `services.AddKoanOptions<DataCutoverOptions>(Constants.ConfigurationSection)`
(`DataCutoverModule.cs:17`); `ConfigurationBinder` fills get-only `List<string>` properties.

### 2.3 Codes (`src/Koan.Data.Cutover/Infrastructure/Constants.cs`, `FailureCodes`)

```csharp
internal const string ColumnsBinding  = "koan.data.cutover.columns-binding";
internal const string ColumnsUnmapped = "koan.data.cutover.columns-unmapped";
internal const string ColumnsTarget   = "koan.data.cutover.columns-target";
```

### 2.4 `DefaultRouteTransitionService.Prepare` (`src/Koan.Data.Cutover/Runtime/DefaultRouteTransitionService.cs`)

**(a) Source inventory** (`:262-272`): skip the `SourceInventory` blocker for a container whose `DisplayPath` or address last
segment is in `AcknowledgedSourceContainers` (OrdinalIgnoreCase); collect those into `acknowledgedContainers`.

**(b) Per-root checks**, inside `if (root.RouteScope == DataEntityRouteScope.Default)` (`:279-307`), after the mapping blocker,
when `root.Accessor is not null`:

```csharp
var sourceReport = await root.Accessor.Investigate(sourceFactory, current.Plan.Source, ct).ConfigureAwait(false);
if (sourceReport is { Layout: ColumnsLayoutName })        // const "columns", shared with the report writer
{
    if (!sourceReport.ReadsServiceable)
        rootBlockers.Add(Block(FailureCodes.ColumnsBinding, root.RootIdentity,
            $"The root binds native columns on the source and the binding refuses: {FirstRefusal(sourceReport)}.",
            "Run <Entity>.Schema.Investigate() and resolve every refusal before planning promotion."));
    var unmapped = sourceReport.Columns.Where(c => c.BoundTo is null)
        .Select(c => $"{sourceReport.Container}.{c.Name}")
        .Where(q => !_options.AcknowledgedUnmappedColumns.Contains(q, StringComparer.OrdinalIgnoreCase))
        .ToArray();
    if (unmapped.Length != 0)
        rootBlockers.Add(Block(FailureCodes.ColumnsUnmapped, root.RootIdentity,
            $"Source columns [{string.Join(", ", unmapped)}] have no Entity property and would be left behind by promotion.",
            "Map them on the Entity, or list them in Koan:Data:Cutover:AcknowledgedUnmappedColumns to accept leaving them behind."));
    acknowledgedColumns.AddRange(/* this root's acknowledged qualified names */);
}
var targetReport = await root.Accessor.Investigate(targetFactory, targetPlan.Source, ct).ConfigureAwait(false);
if (targetReport is { Layout: ColumnsLayoutName })
    rootBlockers.Add(Block(FailureCodes.ColumnsTarget, root.RootIdentity,
        "The root resolves to the Columns layout on the target; Koan never creates a flat table, and the target must be empty.",
        $"Set Koan:Data:Sources:{targetPlan.Source}:Layout=Document so the target holds Koan's document layout."));
```

`ColumnsLayoutName` is the report's layout word; it is a `public const string` on `SchemaInvestigationCodes`
(`LayoutColumns = "columns"`, with `LayoutDocument = "document"` and `LayoutDeclaredMap = "declared-map"`), written by
`RelationalRepositoryBase.Schema.cs` and read here. Bind `acknowledgedContainers` and `acknowledgedColumns` into the plan with
`with { AcknowledgedContainers = ..., AcknowledgedColumns = ... }` (`:328-334`) and copy them to the receipt.

**(c) Unchanged:** the mapping blocker, the key-type blocker, provider-envelope paging and the DATA-0148 marker. `ReadPage`
(`DataApplicationManifest.cs:237-262`) sorts by `Id` and seeks `Id > after`; a Text key pushes both down. Cutover roots are
`string`-keyed (`:83-87`), so the Guid-key rule of trap 6 does not arise here. The DATA-0148 marker is created only on a
Managed source; the recipe mandates `StorageLifecycle=External` for a legacy source.

## 3. Docker-free proof (`tests/Suites/Data/Cutover/Koan.Data.Cutover.Tests/ColumnsSourceCutoverSpec.cs`)

The project references Sqlite and InMemory and does not match the container-lane pattern.

**Fixture.** Temporary `legacy-{guid}.db` and `next-{guid}.db`, deleted in `finally`; `legacy` seeded with raw
`Microsoft.Data.Sqlite`:

```sql
CREATE TABLE "__EFMigrationsHistory" ("MigrationId" TEXT NOT NULL PRIMARY KEY, "ProductVersion" TEXT NOT NULL);
INSERT INTO "__EFMigrationsHistory" VALUES ('20240101000000_Init', '8.0.0');
CREATE TABLE "customers" (
  "customer_no"  TEXT NOT NULL PRIMARY KEY,
  "display_name" TEXT NOT NULL,
  "tier"         INTEGER NOT NULL,
  "bal_cents"    INTEGER NULL,
  "created_utc"  TEXT NOT NULL,          -- EF form: yyyy-MM-dd HH:mm:ss.FFFFFFF
  "tags"         TEXT NULL,              -- JSON array
  "legacy_flag"  INTEGER NULL);
CREATE TRIGGER "customers_audit" AFTER UPDATE ON "customers" BEGIN SELECT 1; END;
INSERT INTO "customers" VALUES ('C-001','Ada Lovelace',2,150000,'2024-03-01 10:15:00.5','["vip","early"]',1);
INSERT INTO "customers" VALUES ('C-002','Grace Hopper',0,NULL,'2023-11-20 08:00:00','[]',NULL);
```

**Entity** (in the spec project; `public enum CustomerTier { Free = 0, Silver = 1, Gold = 2 }`):

```csharp
[Storage(Name = "customers", Layout = StorageLayout.Columns, ReadOnly = true)]
public class CutoverCustomer : Entity
{
    public string DisplayName { get; set; } = "";
    public CustomerTier Tier { get; set; }
    [Column("bal_cents")] public long? Balance { get; set; }
    public DateTime CreatedUtc { get; set; }
    public List<string> Tags { get; set; } = [];
}
```

**Settings.** `Default`: sqlite, `legacy`, `StorageLifecycle=External`, `Access=ReadWrite`. `Next`: sqlite, `next`, Managed,
ReadWrite, `Layout=Document`, `ReadOnly=false`. `Koan:Data:Cutover:WriterOwnership=HostExclusiveOrExternallyQuiesced`.

**Facts asserted.**
1. **Read-only on the legacy source.** `new CutoverCustomer { ... }.Save()` throws `StorageReadOnlyException` with reason
   `read-only-entity`; the raw `customers` row count is unchanged.
2. **Blocked by inventory.** `Plan("Next")` blocks with `koan.data.cutover.source-inventory` for `__EFMigrationsHistory` and with
   `koan.data.cutover.columns-unmapped` naming `customers.legacy_flag`; no `mapping` blocker appears.
3. **Unblocked by acknowledgement.** With both acknowledgements, `Plan` has zero blockers and the plan carries both values.
4. **Run.** `Run` returns a verified receipt listing both acknowledgements.
5. **Values match the raw literals after a restart** against the same settings (Default resolves to Next): `Get("C-001")` gives
   `"Ada Lovelace"`, `CustomerTier.Gold`, `150000`, `new DateTime(2024, 3, 1, 10, 15, 0, 500)`, `["vip","early"]`; C-002
   likewise. Every expected value is a seed literal.
6. **Writable on the target.** On the restarted host `Save` of a changed C-002 succeeds, and the facts include
   `koan.data.storage.read-only` with reason `writable-source-setting` for `CutoverCustomer` at `Next`.
7. **The target holds the document layout.** Raw `PRAGMA table_info("customers")` on `next` lists exactly `Id` and `Json`.
8. **The legacy file is untouched.** `SELECT name, sql FROM sqlite_master ORDER BY name` and `SELECT * FROM customers ORDER BY
   customer_no` are byte-identical before and after; no `__koan_store` table exists in `legacy`.
9. **A Columns target is blocked.** With `Koan:Data:Sources:Next:Layout=Columns`, `Plan` blocks `koan.data.cutover.columns-target`.
10. **The key-type blocker is unchanged.** An `Entity<long>` root over an INTEGER key blocks `koan.data.cutover.key-unsupported`.

**How it fails (production reverts).** Removing the `columns-unmapped` check reddens 2; ignoring the acknowledgement lists
reddens 3; any DDL or write on the legacy file reddens 8; a lossy decode reddens 5; resolving `ReadOnly` with
`inherit: true` or ignoring the source `ReadOnly` key reddens 6; dropping `DemandWritable` reddens 1.

## 4. Container lane (written in T3a, certified only by the Docker lane)

`tests/Suites/Data/Cutover/Koan.Data.Cutover.CrossProvider.Tests/ColumnsToDocumentCrossProviderSpec.cs` (excluded from CoreOnly
by `CrossProvider`): SQLite(Columns, External) to Mongo and to Postgres (`Layout=Document`) with the same literal assertions,
and a 7-fractional-digit `created_utc` that must make the Mongo verification **refuse activation** (Mongo keeps milliseconds).

## 5. Claims

CoreOnly proves only SQLite(Columns) to SQLite(Document). "Cutover to a document store / PostgreSQL" is recorded in
`docs/initiatives/koan-v2-1/PROGRESS.md` and `product/claims.json` as a Docker-lane claim, unpromoted. SQL Server is not a
Cutover source in this release (no `IDataSourceStatusInspector`); the recipe says so.
