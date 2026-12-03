# Sylin.Koan.Cache.Adapter.Sqlite

Persistent Local Cache provider for Koan, backed by SQLite. Reference it and keep the normal `AddKoan()` boot;
SQLite automatically wins Local election over the built-in memory floor.

## Install

```powershell
dotnet add package Sylin.Koan.Cache.Adapter.Sqlite
```

```csharp
builder.Services.AddKoan();

[Cacheable(300)]
public sealed class Todo : Entity<Todo>;
```

The reference is the registration. The default database is `.koan/cache/cache.db` under the working directory; `DatabasePath` unset or `auto` takes it, and a relative path resolves against the working directory (`LocalRoute`).

## Meaningful result

Run the application, save and read an Entity, then restart it. The elected Local cache remains queryable from the
SQLite file without changing Entity code.

## Configure only when needed

```json
{
  "Koan": {
    "Cache": {
      "Adapters": {
        "Sqlite": {
          "DatabasePath": "./state/cache.db"
        }
      }
    }
  }
}
```

The provider supports exact case-insensitive tags, binary payloads, bounded stale serving, durable persistence, and
real sliding expiration. The store's node creates the file and its tables; a record past its instant is removed on
a schedule.

## Guarantees and limits

SQLite is a Local tier: it persists across process restarts but is not a shared multi-node cache. Use it when one
process needs durable local caching or offline-friendly behavior. Add a Remote adapter for a shared layer.

Boot reporting exposes the selected provider and database path. The store's node, under the `cache` node, opens the
file, checks the record tables and creates what is missing; while it cannot, the cache is degraded and its reads miss.

See [TECHNICAL.md](TECHNICAL.md) for schema and migration behavior.
