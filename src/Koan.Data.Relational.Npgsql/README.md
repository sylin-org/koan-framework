# Sylin.Koan.Data.Relational.Npgsql

Shared PostgreSQL-wire dialect rules, DDL helpers, connection management, and optional native capabilities
used by `Koan.Data.Connector.Postgres`, `Koan.Data.Connector.Cockroach`, and vector extensions (`PgVector`).

## Meaningful result

Concrete PostgreSQL-wire providers return `RelationalStore<TEntity, TKey>` from `Koan.Data.Relational` and delegate
to the sub-layer implementations here:

- **`NpgsqlConnector` (`IRelationalConnector`)**: owns one pooled `NpgsqlDataSource` per route through Core's
  `RouteHolder<TClient>`, opens shared (pooled) and dedicated/read-only (unpooled) connections, runs `OnOpen` hooks
  shared with paired vector stores (`PgVector`), exposes identifier quoting (`Quote`), redacted route display, and
  provides the shared maintenance-database server reach probe (`ProbeMaintenance`).
- **`NpgsqlDialectHelper`**: SQLSTATE `FailureMap` (`23505`, `40001`, `40P01`, `55P03`, `28000`/`28P01`, `3D000`,
  `08*`/`57P*`), `StoreProfile` (65,535 parameters), typed array membership (`= ANY` / `<> ALL`), `jsonb` path
  queries/patching, `TRUNCATE TABLE`, and database existence/creation against the maintenance database.
- **`NpgsqlDdl` & `NpgsqlDdlExecutor`**: catalog inspection (`Describe` with Cockroach hidden-`rowid` filtering),
  DDL generation, stamp storage, and optional schema-wide index conflict attribution.
- **Optional helpers**: `NpgsqlAdvisoryLock` (`pg_advisory_xact_lock` + `lock_timeout`), `NpgsqlXmaxOutcome`
  (`(xmax = 0)`), and `NpgsqlFullText` (`tsvector`/`GIN`/`ts_rank_cd`/`ts_headline`).

## Guarantees and limits

- This package contains no `KoanModule`, discovery adapter, provider election, health contributor, or startup report.
- Referencing it alone activates no Data provider and opens no connection.
- Concrete providers own configuration, source routing, node declaration, store identity, and discovery.

See [TECHNICAL.md](TECHNICAL.md) for the ownership boundary.
