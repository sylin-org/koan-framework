---
type: GUIDE
domain: framework
title: "T3 design contract 06 - cutover"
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

# 06 — Cutover: what changes and the proof

## 1. Why Cutover must change, not merely "already work"

**The DATA-0111 conflict.** DATA-0111 rejects roots with an explicit compatibility mapping (`DefaultRouteTransitionService.cs:286-292`). A Columns binding *is* a compatibility mapping, so letting it pass because it is not registered in `IDataMappingPlans` would be evasion by naming. DATA-0183 therefore **amends DATA-0111's mapping clause explicitly**. A Columns root is admitted as a cutover **source** under three conditions:
- Every source column is either bound or explicitly acknowledged as left behind.
- The binding refuses nothing, so reads are serviceable.
- The proof asserts equivalence against **raw seed literals**, not only Koan-to-Koan equality. Canonical verification compares decoded entities on both sides, so a lossy decode (an EF text DTO, an unspecified DateTime Kind, an enum integer) would verify green while the data is wrong.

**The target side.** A Columns **target** is refused:
- The target must be empty (`:237-242`), and Columns never creates tables (v1).
- Document-to-flat ("vice versa") is deferred; see §01.

**The legacy inventory problem.** Every EF database has `__EFMigrationsHistory`, which today blocks `source-inventory` (`:262-272`). DATA-0111's own correction text names the remedy: "graduate an explicit physical-slice inventory".

## 2. Code changes

### 2.1 Core accessor (`src/Koan.Data.Core/Composition/DataApplicationManifest.cs`; WP3 owns this file)

`internal interface IDataEntityRootAccessor` (`:179-185`) gains:

```csharp
Task<SchemaInvestigationReport?> Investigate(IDataAdapterFactory factory, string source, CancellationToken ct);
```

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

This raw repository bypasses the pipeline, exactly as `Open` does (`:215-216`). The relational `ExecuteAsync` case
still applies `SourcePlan.Demand(Read)`.

### 2.2 Options (`src/Koan.Data.Cutover/Options/DataCutoverOptions.cs`)

Add `AcknowledgedSourceContainers` and `AcknowledgedUnmappedColumns` (§02 §6). They bind from `Koan:Data:Cutover:*` with no module change, through the binding verified at `DataCutoverModule.cs:17`: `services.AddKoanOptions<DataCutoverOptions>(Constants.ConfigurationSection)`.

`ConfigurationBinder` fills get-only `List<string>` properties. The spec enum is `public enum CustomerTier { Free = 0, Silver = 1, Gold = 2 }`.

### 2.3 Codes (`src/Koan.Data.Cutover/Infrastructure/Constants.cs`, `FailureCodes`)

```csharp
internal const string ColumnsBinding  = "koan.data.cutover.columns-binding";
internal const string ColumnsUnmapped = "koan.data.cutover.columns-unmapped";
internal const string ColumnsTarget   = "koan.data.cutover.columns-target";
```

### 2.4 `DefaultRouteTransitionService.Prepare` (`src/Koan.Data.Cutover/Runtime/DefaultRouteTransitionService.cs`)

**(a) Source inventory** (`:262-272`). Before adding the `SourceInventory` blocker for a container, skip it when `_options.AcknowledgedSourceContainers` contains (OrdinalIgnoreCase) either `container.DisplayPath` or the container address's last segment. Collect the acknowledged ones into a list `acknowledgedContainers`.

**(b) Per-root checks**, inside the `if (root.RouteScope == DataEntityRouteScope.Default)` block (`:279-307`), after the mapping blocker, and only when `root.Accessor is not null`:

```csharp
var sourceReport = await root.Accessor.Investigate(sourceFactory, current.Plan.Source, ct).ConfigureAwait(false);
if (sourceReport is { Layout: "columns" })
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
    acknowledgedColumns.AddRange(/* the acknowledged qualified names of this root */);
}
var targetReport = await root.Accessor.Investigate(targetFactory, targetPlan.Source, ct).ConfigureAwait(false);
if (targetReport is { Layout: "columns" })
    rootBlockers.Add(Block(FailureCodes.ColumnsTarget, root.RootIdentity,
        "The root resolves to the Columns layout on the target; Koan never creates a flat table, and the target must be empty.",
        $"Set Koan:Data:Sources:{targetPlan.Source}:Layout=Document so the target holds Koan's document layout."));
```

`Prepare` is already `async` (it awaits `StoreMarkers.Compare` and `Inspect`). Bind `acknowledgedContainers` and `acknowledgedColumns` into `DefaultRouteTransitionPlan` via `with { AcknowledgedContainers = ..., AcknowledgedColumns = ... }` at `:328-334`. Copy them to the receipt where the receipt is constructed.

**(c) Unchanged.** The mapping blocker, the key-type blocker, provider-envelope paging and the DATA-0148 marker logic stay as they are.
- **Copy and verification need no change.** `Open` uses the raw typed repository (`factory.Create<TEntity,string>`), which binds Columns through `BoundPlan`.
- **Paging stays honest.** `ReadPage` (`DataApplicationManifest.cs:234-262`) sorts by `Id` and seeks `Id > after`. For a Columns plan the key is a Text/Integer/Uuid column:
  - **Text key:** Eq and Rg hold, so the sort and seek push down and the receipts are honest.
  - **Uuid key or Guid-as-text key:** Rg is false, so the seek filter is refused with F1. That is loud. Cutover roots must be string keys anyway (`DataApplicationManifest.cs:83-87`), so a Guid property never reaches here.
- **The DATA-0148 marker.** It is created only on a Managed source, and the recipe mandates `StorageLifecycle=External` for a legacy source. DATA-0183 states that a Managed source hosting Columns roots can receive the marker table. This is a documented exception to "Koan creates nothing in a database it binds foreign tables in": the guarantee is scoped to the bound tables.

## 3. CoreOnly proof (`tests/Suites/Data/Cutover/Koan.Data.Cutover.Tests/ColumnsSourceCutoverSpec.cs`)

The project is `Koan.Data.Cutover.Tests`. It already references Sqlite and InMemory, and its name does not match the container-lane pattern.

### Fixture

Create a temporary `legacy-{guid}.db` and `next-{guid}.db` and delete both in `finally`. Seed `legacy` with **raw SQL**: `Microsoft.Data.Sqlite`, with no Koan involved.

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

### Entity (in the spec project)

```csharp
[Storage(Name = "customers")] [StorageLayout(RelationalLayout.Columns)]
public class CutoverCustomer : Entity
{
    public string DisplayName { get; set; } = "";
    public CustomerTier Tier { get; set; }
    [Column("bal_cents")] public long? Balance { get; set; }
    public DateTime CreatedUtc { get; set; }
    public List<string> Tags { get; set; } = [];
}
```

### Settings

- `Default`:
  - Adapter `sqlite`; `legacy` connection string;
  - `StorageLifecycle=External`, `Access=ReadWrite`.
- `Next`:
  - Adapter `sqlite`; `next` connection string;
  - Managed, ReadWrite, `Layout=Document`.
- `Koan:Data:Cutover:WriterOwnership=HostExclusiveOrExternallyQuiesced`.

### Facts asserted

1. **Blocked by inventory.** `Plan("Next")` blocks with `koan.data.cutover.source-inventory` for `__EFMigrationsHistory` and with `koan.data.cutover.columns-unmapped` naming `customers.legacy_flag`. No `mapping` blocker appears.
2. **Unblocked by acknowledgement.** With `AcknowledgedSourceContainers=["__EFMigrationsHistory"]` and `AcknowledgedUnmappedColumns=["customers.legacy_flag"]`, `Plan` has zero blockers, and `plan.AcknowledgedContainers`/`AcknowledgedColumns` carry both values.
3. **Run.** `Run` returns a verified receipt listing both acknowledgements.
4. **Values match the raw literals after a restart.** On a host restarted against the same settings (Default now resolves to Next per DATA-0111), `CutoverCustomer.Get("C-001")` returns `DisplayName == "Ada Lovelace"`, `Tier == CustomerTier.Gold` (value 2), `Balance == 150000`, `CreatedUtc == new DateTime(2024, 3, 1, 10, 15, 0, 500)`, and `Tags` equal to `["vip","early"]`. C-002 likewise. Every expected value is a **literal from the seed**, never a Koan read.
5. **The target holds the document layout.** Raw on `next`: `PRAGMA table_info("customers")` lists exactly `Id` and `Json`.
   - **Check before writing:** the target table name is `factory.ResolveStorage(typeof(CutoverCustomer))`, i.e. `customers`, because `[Storage(Name)]` is honoured by both layouts.
6. **The legacy file is untouched.**
   - `SELECT name, sql FROM sqlite_master ORDER BY name` on `legacy` is byte-identical before and after.
   - `SELECT * FROM customers ORDER BY customer_no` is byte-identical, `legacy_flag` included.
   - No `__koan_store` (the DATA-0148 marker) exists in `legacy`.
7. **A Columns target is blocked.** With `Koan:Data:Sources:Next:Layout=Columns`, `Plan` blocks `koan.data.cutover.columns-target`.
8. **The key-type blocker is unchanged.** An `Entity<long>` root over an INTEGER key blocks `koan.data.cutover.key-unsupported`.

### How it fails

- If Columns writes or alters the legacy file, (6) goes red.
- If the decode is lossy (for example DateTime parsed with the wrong Kind or format), (4) goes red against the literal.
- If the acknowledgement were ignored, (2) goes red.
- **Removal check.** Remove the `columns-unmapped` check; (1) must go red, and the Verifier performs this removal once (MEMORY 2026-08-22).

## 4. Docker lane (written in this commit, certified only by the container lane)

`tests/Suites/Data/Cutover/Koan.Data.Cutover.CrossProvider.Tests/ColumnsToDocumentCrossProviderSpec.cs` is excluded from CoreOnly by the `CrossProvider` name.

| Case | What it proves |
|---|---|
| SQLite(Columns, External) → Mongo | Same seed, same literal assertions |
| SQLite(Columns, External) → Postgres (`Layout=Document`) | Same seed, same literal assertions |
| Sub-millisecond precision | A `created_utc` with 7 fractional digits must make the **Mongo** verification **refuse activation**, because Mongo keeps milliseconds. Canonical inequality has to surface; it must not be hidden by whole-second seeds. |

## 5. Claims and PROGRESS

- **CoreOnly proves only SQLite(Columns) → SQLite(Document).**
- "Cutover to a document store / PostgreSQL" is recorded in `docs/initiatives/koan-v2-1/PROGRESS.md` and in the `product/claims.json` evidence as a **Docker-lane** claim, unpromoted until that lane runs.
- **SQL Server is not a Cutover source in this release.** It needs an `IDataSourceStatusInspector`. The recipe says so.
