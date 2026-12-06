# Sylin.Koan.Data.Relational.Abstractions technical notes

This assembly is a module-free boundary shared by the functional relational owner and physical providers. It contains
only SQL-dialect hooks, schema-executor/store-feature contracts, immutable per-route schema policy, and column/index
descriptions. It references Data abstractions for Entity constraints, physical paths, mapping receipts, and query
intent.

The lowering boundary is exact:

- the Framework compiles logical mapping and codec authority;
- the Relational Family emits `RelationalCommandPlan`, column definitions, and index definitions;
- an adapter implements `IRelationalDialect`, `IRelationalDdl`, and `IRelationalDdlExecutor`, maps abstract
  scalar/structured shape to native types and SQL, owns resources/dispatch, and classifies exact native failures.

Feature flags for definition validation, mapped indexes, rewrite-free expressions, and native TTL are executable
claims. Default interface values are false so an older provider cannot gain a stronger profile by package upgrade.

It owns no configuration, DI registration, provider election, connection, schema state, or runtime cache. Those
decisions remain with the functional relational owner and the selected provider/source route.

## Foreign tables (DATA-0183)

- `RelationalTableOwnership` names the schema law for a route: `Unspecified` (an explicit map, today's behaviour),
  `Framework` (Koan's identity plus document convention) or `Foreign` (the Columns layout: never created, altered,
  indexed, rebuilt or truncated). It is an `init` member of `RelationalSchemaPolicy`, default `Unspecified`, set by the
  functional relational owner.
- `IRelationalDdl.Describe`, `QualifyTable`, `CreateTable`, `AddColumn`, `CreateIndex`, and `DropIndex` (with
  `IRelationalDdlExecutor` delegating to them and reading/writing `__koan_store` stamps via `ReadStamps`/`WriteStamp`)
  describe existing tables at one depth — presence, `NativeType`, `Family`, nullability, `HasDefault`, generation,
  projection, key membership, and declared indexes (`RelationalTableShape.Indexes`) — and issue uniform DDL. `Describe`
  returns null when the table or database is absent and never creates either. For `RelationalTableOwnership.Foreign`,
  the orchestrator skips column-by-column family comparison because types belong to the foreign writer.
- `RelationalColumnState.Family` (`RelationalColumnFamily`, default `Unknown`) and `HasDefault` (`bool?`, null when
  unknown) are `init` members; the positional constructor is unchanged. An unknown default never fences a write.
- `IRelationalDialect.ForeignValues` returns a `RelationalForeignValueRules`: `DriverWritesTextScalars` for a
  driver that writes decimal, Guid and temporal values into text columns in its own canonical form, and
  `TimestampTzRequiresUtc` for a driver that accepts only UTC values in a timestamp-with-zone column. The default
  interface member answers `RelationalForeignValueRules.Default`, where neither applies.
