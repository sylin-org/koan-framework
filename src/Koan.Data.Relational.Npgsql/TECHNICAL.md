# Technical notes

Concrete providers (`PostgresProvider`, `CockroachProvider`) own discovery, configuration, source-node declaration,
store identity, and startup reporting, and execute Entity operations through `RelationalStore<TEntity, TKey>`. This
sub-layer supplies the shared Npgsql/PostgreSQL-wire mechanisms:

- `NpgsqlConnector`: manages pooled `NpgsqlDataSource` instances per route in Core's `RouteHolder<RouteState>`, opens
  `Shared`, `Dedicated`, and `ReadOnly` connections, runs per-route `OnOpen` callbacks, and probes maintenance
  databases (`ProbeMaintenance`) without throwing on timeout/cancellation.
- `NpgsqlDialectHelper`: provides the PostgreSQL-wire `StoreProfile` (65,535 parameters, SQLSTATE `FailureMap`,
  `ColumnsLayout`, `SchemaInvestigation`), identifier quoting, type mapping (`StoreType`/`FamilyOf`), typed array set
  parameters (`= ANY` / `<> ALL`), `jsonb` reads/patches (`PatchFromExcluded`), `TRUNCATE TABLE`, and database
  provisioning (`DatabaseExists` / `CreateDatabase`).
- `NpgsqlDdl` & `NpgsqlDdlExecutor`: inspect `information_schema` and `pg_index`, issue/drop schema objects, and read/write
  `__koan_store` stamps over `RelationalStampStore`.
- Optional PostgreSQL-only helpers (`NpgsqlAdvisoryLock`, `NpgsqlXmaxOutcome`, `NpgsqlFullText`) are composed onto
  `PostgresProvider` explicitly and omitted by `CockroachProvider`.
