# Sylin.Koan.Data.Connector.DynamoDb

Amazon DynamoDB storage for Koan. Reference the package, call `AddKoan()`, and `Entity<T>`
persistence runs against DynamoDB through the official AWS SDK for .NET low-level client
(`AWSSDK.DynamoDBv2`) — one table per entity container, one item per Entity.

> **Not assessed.** This connector has not been through a maturity assessment and carries no product
> claim. Its behavior is proven only by its own test project against the official AWS Emulator; treat
> the Limits below as the contract.

## Install

```powershell
dotnet add package Sylin.Koan.Data.Connector.DynamoDb
```

Real AWS needs no Koan-specific connection setting: with nothing configured, the AWS SDK's own region
and credential chain applies (`AWS_REGION`, `AWS_PROFILE`, instance or container roles). To pin a
region or an endpoint explicitly:

```json
{ "Koan": { "Data": { "Sources": { "Default": {
  "Adapter": "dynamodb",
  "ConnectionString": "Region=eu-west-1" } } } } }
```

Against the AWS Emulator (or any custom HTTPS endpoint), use the shared key/value form:

```json
{ "Koan": { "Data": { "Sources": { "Default": {
  "Adapter": "dynamodb",
  "ConnectionString": "Endpoint=https://127.0.0.1:9297;AccessKey=EMULATOR...;SecretKey=...;Region=us-east-1;CaCertificatePath=C:/Users/me/.aws/emulator/9297/ca.pem" } } } } }
```

The same values are available as typed options under `Koan:Data:DynamoDb` (`Endpoint`, `AccessKey`,
`SecretKey`, `Region`, `CaCertificatePath`, `TablePrefix`, `MaxScanItems`).

## Zero configuration with the AWS Emulator

When no connection string, endpoint, keys, or region are configured and no explicit `AWS_*` identity
or endpoint variable is set, the adapter looks for a running AWS Emulator in `~/.aws/emulator/<port>/`
and adopts it: endpoint on `127.0.0.1:<port>`, the per-run keys from `emulator_credentials`, and the
per-run `ca.pem` trusted in code (.NET does not read `AWS_CA_BUNDLE`). Adoption is silent in
Development, announced in Staging/Test/CI, and refused in Production unless
`Koan:Data:DynamoDb:AllowEmulatorDiscoveryInProduction` is set. Turn it off with
`Koan:Data:DynamoDb:DiscoverEmulator=false`. The decision is reported in the boot facts with the
endpoint and port only — never a key.

AWS publishes no prebuilt emulator image; the test project builds one from AWS's documented Dockerfile.

## Shape

- One entity container is one table, named `<prefix>_<container>_<hash>` (prefix defaults to `koan`),
  mapped onto DynamoDB's `[a-zA-Z0-9_.-]` table grammar; the hash keeps distinct containers distinct.
  Container-scoped partitions resolve to distinct tables; database-scoped routing selects the prefix
  (or a different endpoint) per source.
- Each item carries `id` (S, partition key — the Entity identity), `doc` (S — the whole Entity as
  canonical JSON, framework-managed isolation fields included), and `rev` (S — a fresh fence token per
  write).
- Under managed lifecycle a missing table is created on first use (`PAY_PER_REQUEST`, waits for
  `ACTIVE`); under `StorageLifecycle: External` or read-only access the adapter never creates anything
  and a missing table is reported with the schema to create.

## What it adds

| Capability | State |
|---|---|
| Keyed reads and writes (`Get`, `GetMany`, `Save`, `Remove`) | declared; native `GetItem`/`BatchGetItem`/`PutItem`/`DeleteItem`, consistent reads |
| Bulk upsert / delete | declared; `BatchWriteItem` in chunks of 25, unprocessed items retried with backoff |
| Filters (full operator set) | declared as **Scan** execution: the adapter reads the whole table and evaluates with the framework's evaluator — DynamoDB filters nothing, and every such read records a `koan.data.query.fallback` fact ("not bounded") |
| Sort and paging | performed by Koan over the scanned set (the read is recorded as materialised), not by DynamoDB |
| Row, container, and database isolation | declared; the managed isolation predicate is evaluated inside the adapter, guarded writes are conditional on the item fence |
| Conditional replace | declared; compare-and-set on the item fence |
| Atomic batch | **not declared** — `BatchWriteItem` commits per item; outcomes are complete |
| Provider-bounded paging (streams) | **not declared** — a stream is served by Koan over one read of the candidates (the `koan-judged` read-plan fact), and refused only when the caller marks bounded paging `Required` |
| Explicit mapping plans | **refused** at construction |

## Limits

- Every query and count is a full consistent `Scan` of the entity's table. It is bounded by
  `MaxScanItems` (default 100000) and refuses beyond it; DynamoDB is a key/value store, so prefer
  known-key access for large tables or choose a query-oriented provider.
- A single item is limited to DynamoDB's 400 KB item size; a larger Entity fails the write with the
  store's own error.
- Batches are not atomic. A batch that still has unprocessed items after bounded retries fails rather
  than reporting a partial success.
- Writes under a managed scope read the stored item first and write conditionally on its fence; a
  write that loses the race twice fails with a named concurrency error (conditional replace included).
  Scoped bulk writes and deletes go item by item for that reason, so they are slower than off-scope ones.
- A scoped delete issued through the Entity facade is checked first and then deleted by identity (no
  store-side conditional delete yet), so a row that changes scope between the two can be removed.
- The AWS Emulator implements a subset of DynamoDB. A failure seen only on the emulator may be an
  emulator gap and is surfaced, never papered over.
