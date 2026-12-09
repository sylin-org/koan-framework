# Key-value adapter playbook

Authority: [adapter standards](../../../../docs/engineering/adapter-standards.md) and the code. The record-store sequence, gates and failure rules are in [data.md](data.md). Exemplars: **InMemory** (`src/Connectors/Data/InMemory/`), **Json** (`Json/`, file-backed), **Redis** (`Redis/`, over `Koan.Redis`) and **DynamoDb** (`DynamoDb/`, SDK client per route, `Koan.Aws.Shared`).

## What a key-value store is

There is no key-value layer. A key-value adapter implements the five primitives of `IDataStore<TEntity, TKey>` and nothing above them; `PrimitivePath` runs operations, scope, batching, paging and streaming, and filters and orders through the one read executor in the framework (the store has no query engine, so it declares no `IStoreQuery` and no window). The adapter's own code is the store's commands: keys in, `StoredRecord<TEntity>` out.

```csharp
sealed class RedisStore<TEntity, TKey> : IDataStore<TEntity, TKey>,
    IBulkRead<TEntity, TKey>, IBulkWrite<TEntity, TKey>, IBulkRemove<TKey>,   // limits as members
    IInsertOnly<TEntity, TKey>, IRevisionedWrite<TEntity, TKey>,             // native conditions
    INativeExpiry<TEntity, TKey>, IFastClear;                                // expiry and clear
```

| Primitive | Rule |
|---|---|
| `Read(RecordKey<TKey>, ContainerName)` | one record or `null` |
| `Write(key, StoredRecord<TEntity>, container)` | upsert; the record carries the body, its revision and its managed values |
| `Remove(key, container)` | `true` when a record existed |
| `Scan(ScanRequest, container)` | lazy; honours the batch-size hint and the keys-only flag (Redis answers keys-only from the members set, DynamoDB with a projection of the identity); the pipeline stops it at its bound |
| `Clear(container)` | `Task<long?>`: the count when known |

Capabilities, each a real native feature with its limit as a member: `IBulkRead<TEntity, TKey>` (`MaxKeys`: Redis the route's `MaxBulkEntries`, DynamoDB its batch-get limit), `IBulkWrite<TEntity, TKey>` and `IBulkRemove<TKey>` (`MaxItems`: Redis the route's `MaxBulkEntries`, DynamoDB its batch-write limit), `IInsertOnly<TEntity, TKey>` (Redis `NX`, DynamoDB `attribute_not_exists`), `IRevisionedWrite<TEntity, TKey>` (a native compare-and-set), `INativeExpiry<TEntity, TKey>` (Redis expiry on write), `IFastClear`. A capability the store lacks is not declared; the framework supplies it or warns once.

## Declare what is true

- `StoreProfile`: `MaxKeyBytes` from the store's key limit (at least 72), `SingleWriterProcess: true` for a process-local or single-file store (InMemory, Json) so the in-process gates are real guards, `MemoryResident: true` for InMemory, and the `FailureMap` of native codes.
- A store whose writes are revisioned satisfies isolation by a revisioned write; a single-writer store by its process gate.
- Keys arrive as `RecordKey<TKey>` and containers as issued `ContainerName` values; compose the physical key from them and never rebuild a name.

## Source node

- Redis takes its connection from `Koan.Redis` (`IRedisConnectionProvider`, source-aware routing); the node's probe asks the server and returns `ProbeResult`. DynamoDB builds one SDK client per route in a `BoundedMemo`, adopts a local emulator only through `AwsEmulatorDiscovery` and a named `KoanMagic`, and provisions a table only through `ProvisioningGate` under the source's consent.
- Json and InMemory are `LocalRoute` nodes (a file or directory path, `auto` resolved by the graph) with no network probe.

## Failure by code

DynamoDB maps `AmazonServiceException.ErrorCode` strings (`DynamoDbAdapterFactory`); Redis and Json extend a `FailureMap` in their factory (`NativeFailures`), which also maps `NodeNotReadyException` so a source that is not ready answers by its reason. A key-shape refusal or a schema mismatch is a corrective exception that reaches the caller unchanged. Never match message text.

## Oracle

Derive `DataAdapterConformance<TFixture>` (`InMemoryConformance`, `JsonConformance`, `RedisConformance`, `DynamoDbConformance`). The kit's capability specs run each declared capability against the real store. A key-value store hosts the convergence and residual-honesty cells; because it reads by scan it records the query-fallback fact and does not host the pushdown guard. Run `pwsh scripts/forge-verify.ps1 -Adapter <Name> -Plane record`; the Docker-free adapters (InMemory, Json) run with `-DockerFree`.
