---
type: REFERENCE
domain: data
title: "Brownfield flat tables and read-only storage"
audience: [ai-agents, developers]
status: current
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: docs/capabilities/data/brownfield-columns.md - verified against StorageAttribute.cs, StorageLayout.cs, FrameworkEntityAttribute.cs, EffectiveStoragePolicy.cs, EntityStoragePolicies.cs, Data.Schema.cs, EntitySchemaStatics.cs, RelationalColumnsMapping.cs, and RelationalRepositoryBase.Schema.cs
---

# Brownfield flat tables and read-only storage

Bind an `Entity` directly to an existing relational table without a `Json` column using
`[Storage(Layout = StorageLayout.Columns)]`, enforce `[Storage(ReadOnly = true)]` across every
Koan surface, and inspect catalog bindings with `TEntity.Schema.Investigate(ct)` without reading
any row data.

## You need

| Piece | Package | Note |
|---|---|---|
| `[Storage(Layout, ReadOnly)]`, `StorageLayout`, `TEntity.Schema.Investigate` | `Sylin.Koan.Data.Core` (built-in via `Sylin.Koan` / `Sylin.Koan.App`) | owns `EffectiveStoragePolicy`, read-only chokepoint, and investigation entry points |
| `[Column]` and `[NotMapped]` | `System.ComponentModel.DataAnnotations.Schema` (BCL) | overrides physical column names or excludes transient properties |
| One relational connector | `Sylin.Koan.Data.Connector.Sqlite`, `DuckDb`, `Postgres`, `Cockroach`, `MySql`, `SqlServer`, or `Firebird` | only relational adapters honour `StorageLayout.Columns`; non-relational adapters store `Document` |
| Read-only Web / OpenAPI / MCP projections (optional) | `Sylin.Koan.Web`, `Sylin.Koan.Web.OpenApi`, `Sylin.Koan.Mcp` | projects `ReadOnly` as HTTP `405`, OpenAPI exclusion, `/_koan/client.mjs`, and hidden MCP tools |

## The constraint box

> **The constraint:** `StorageLayout.Columns` binds tables Koan does not own
> (`RelationalTableOwnership.Foreign`): Koan never creates, alters, indexes, or truncates them.
> Binding resolves catalog metadata once per `(entity, source)` on first use and caches only
> successful plans. Read-only posture is resolved once per `(entity, source)` by
> `EffectiveStoragePolicy` (`Access=ReadOnly` ceiling, then `[FrameworkEntity]` shield, then source
> `Koan:Data:Sources:{s}:ReadOnly`, then `[Storage(ReadOnly = true)]`, then writable) without
> constructing a repository.

## Bind, protect, and investigate

```csharp
using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Model;

[Storage(Name = "customers", Layout = StorageLayout.Columns, ReadOnly = true)]
public class Customer : Entity
{
    public string DisplayName { get; set; } = "";            // fold tier -> display_name
    [Column("bal_cents")] public long? Balance { get; set; } // declared tier -> bal_cents
    public DateTime CreatedUtc { get; set; }                 // fold tier -> created_utc
}

// Catalog-only inspection: never reads rows, counts, or issues DDL.
SchemaInvestigationReport report = await Customer.Schema.Investigate(ct);
```

## How binding and policy work

- **Column name resolution:** `[Column("...")]` or property `[StorageName("...")]`, then exact CLR
  name, then case-insensitive match, then snake/Pascal fold, then `[RenamedFrom("...")]`. The
  primary key (`Id` on `Entity` or `Entity<TKey>`) binds the table's single-column primary key.
- **Source overlays:** set `Koan:Data:Sources:{source}:Layout` (`Document` or `Columns`) and
  `Koan:Data:Sources:{source}:ReadOnly` (`true` or `false`) in configuration. Both keys are ignored
  by `[FrameworkEntity]` infrastructure types (`KoanOutboxEntry`, `JobRecord`, and siblings), while
  `Access=ReadOnly` remains the absolute ceiling.
- **Read-only enforcement across surfaces:**
  - **Data pipeline:** throws `StorageReadOnlyException` (`koan.data.storage.read-only-refused`)
    before validation, write-stamps, or identity generation; cascades to read-only children refuse;
    `[Ttl]` purge skips read-only entities.
  - **HTTP / `client.mjs` / OpenAPI:** write routes return `405 Method Not Allowed` with
    `Allow: GET, HEAD`; `Koan-Access` and `/_koan/client.mjs` omit write capabilities; OpenAPI
    excludes write operations.
  - **MCP:** mutation tools are hidden from `tools/list` (including STDIO) and direct calls return
    `read_only`.
- **Diagnostics:** `TEntity.Schema.Investigate(ct)` returns `SchemaInvestigationReport` (with
  `Paradigm`, `Properties`, `Columns`, `Findings`, `ReadsServiceable`, `WritesServiceable`, and
  `SuggestedEntitySource`). The same report powers `GET /_koan/studio/schema?entity=...` in
  Development and the opt-in `koan_schema_investigate` MCP tool (`Koan:Mcp:Operations:Schema=true`,
  grant `@ops:schema`).

## Do not, on `StorageLayout.Columns`

- Do not expect DDL creation, migrations, or `RemoveAll(RemoveStrategy.Fast)` — Koan refuses DDL on
  foreign tables and requires row-by-row `RemoveAll()`.
- Do not attach `[Timestamp]`, `[CreatedAt]`, `[UpdatedAt]`, `[Ttl]`/`[ExpiresAfter]`,
  `[Searchable]`, `[Required]` indexes, polymorphic families, ambient partitions, or
  `Sylin.Koan.Data.Analytics` — all are refused on `Columns`.
- Do not map a naive `TIMESTAMP` (no offset) or `Unknown`-family column to `DateTimeOffset` — Koan
  refuses `koan.data.columns.naive-timestamp-zone-required`; use `DateTime` or a timezone-aware
  column (`timestamptz`).

## Leaves

- **Full walkthrough and cutover:** [adopt and migrate legacy SQL databases](../../recipes/adopt-and-migrate-legacy-databases.md)
- **Source configuration keys:** [named sources](named-sources.md)
- **Cutover to a Document store:** [store cutover](store-cutover.md) · [default-route cutover guide](../../guides/data/default-route-cutover.md)
