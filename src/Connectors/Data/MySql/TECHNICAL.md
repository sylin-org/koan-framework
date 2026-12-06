# MySQL connector technical notes

## Ownership boundary

`Koan.Data.Relational` owns mapping plans, managed mapping, structured-value encoding, `SqlFilterSpelling`, `RelationalStore`, `RelationalTransactionManager`, `RelationalReadOnlySession`, `RelationalProbe`, `RelationalSchemaOrchestrator`, and relational source integration. This connector owns `MySqlRelationalConnector` connection lifetime, endpoint normalization (`UseAffectedRows=false`), MySQL-protocol SQL and DDL, `FailureMap` classification, `JSON_TABLE` set binding, D9 source-node declaration, and inspection for the supported MySQL and MariaDB server lines.

Applications continue to use `Entity<T>` operations. The adapter key is `mysql`; package-reference discovery registers `MySqlModule`, `MySqlRelationalConnector`, and `MySqlProvider`.

## Routing and discovery

Resolved source routes come from `AdapterConnectionResolver`. Concrete connections normalize through `MySqlRelationalConnector.Build`, mapping both key-value strings and `mysql://` URIs while forcing `UseAffectedRows=false` (found rows). An `auto` route defers endpoint resolution to the D9 source node discovery/reach pipeline (`MySqlDiscoveryAdapter.Probe` -> `MySqlRelationalConnector.ProbeMaintenance`).

## Storage shape

Managed Entities use one InnoDB table per resolved container:

- `Id` is a native primary-key column. String identities use `varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin`.
- `Json` is a native MySQL `JSON` column or MariaDB's `JSON` alias (validated `LONGTEXT`) containing the Entity body and framework-managed fields.
- Provider-generated integer identities use `AUTO_INCREMENT` and `LAST_INSERT_ID()` on the same connection.
- Structured patches use `JSON_SET`; reads and filters use `JSON_EXTRACT` / `JSON_UNQUOTE` with type-aware casts. Projected `DateTime`/`TimeOnly` columns use `varchar` so tick precision and ISO-8601 suffixes are preserved without truncation or conversion errors.

Provisioning checks `information_schema.schemata` and creates a missing database only when source lifecycle and DDL policy allow it; production also requires explicit `AllowProductionDdl` consent (`ProvisioningGate`). External mappings keep their declared database, table, bindings, and lifecycle policy.

## Query execution

Filters lower through `SqlFilterSpelling` and `MySqlProvider` (`IRelationalDialect`, `IRelationalSetParameter`, `IRelationalJsonPaths`, `IRelationalFullText`). `PreferInlineSetsUntilLimit` keeps small `In`/`Nin` lists as inline parameters while the statement stays under 10,000 parameters, lowering only the largest movable lists to `MySqlJsonSet` (`JSON_TABLE` with explicit `utf8mb4_bin` for text) when needed. `Has`/`HasAny`/`HasAll`/`HasNone` compare JSON array elements identically via `JSON_TABLE` and `RelationalDocumentText`.

`GetMany` and `DeleteMany` slice up to 10,000 parameters per statement. Provider-bounded paging uses `LIMIT` / `OFFSET`.

## Writes and isolation

Ordinary upserts use `INSERT ... ON DUPLICATE KEY UPDATE` when no secondary unique indexes or nested partial-path mappings exist, and fall back to transactional `UpdateThenInsert` via `RelationalGuardedWrite` when secondary unique indexes, nested path merges, or managed row scopes apply. Conditional replacement relies on `UseAffectedRows=false` so matching unchanged rows report `1` affected row. Held transactions coordinate across processes using 64-character SHA-256 `GET_LOCK` / `RELEASE_LOCK` keys via `RelationalTransactionManager`.

## Enum storage contract

Default Entity storage preserves enum names as strings, including nullable values, nested values, collections, and declared `EnumMember` aliases. Ordinary enum ordering uses declared ordinal ranks in native expressions while the stored value stays a string.
