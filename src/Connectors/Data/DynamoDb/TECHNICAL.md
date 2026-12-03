# DynamoDB adapter — provider contract and operations

Technical reference for maintainers. Status: **not assessed** — no product claim; merging grants no
maturity (ARCH-0120). Driver: the official AWS SDK for .NET low-level client, `AWSSDK.DynamoDBv2`
(version pinned centrally). Behavioral proof target: the official AWS Emulator through
`Koan.Testing.Containers.AwsEmulatorFixture`. The adapter implements the record repository contracts
directly (the document/key-value seam has no shared substrate), shaped after the CouchDB document
exemplar and the Redis key/value exemplar.

## Selection rationale

| Criterion | Finding |
|---|---|
| Family | key/value-document record plane (one item per Entity) |
| Gap | DynamoDB is absent from the connector matrix; no shipped connector reaches it |
| Alternatives checked | Redis (a different store, not a DynamoDB alias); an application-owned SDK integration (bypasses Entity semantics, isolation, and readiness); the SDK object-persistence model `DynamoDBContext` (reflection-driven — rejected for NativeAOT) |
| .NET driver | official `AWSSDK.DynamoDBv2`, low-level `AmazonDynamoDBClient` only |
| Runnable for tests | the official AWS Emulator, built from AWS's documented Dockerfile (no prebuilt image exists) |
| NativeAOT | low-level request/response types and plain `AttributeValue` strings; no SDK document model, no `dynamic`, no emit — AOT publish not yet attempted (see Evidence) |
| License | the AWS SDK for .NET is Apache-2.0; the store is a managed AWS service |

## Provider facts this adapter relies on

| Fact | Consequence in the adapter |
|---|---|
| Table names: `[a-zA-Z0-9_.-]`, 3–255 characters | `DynamoDbTableNaming.TableFor` sanitizes and appends a digest of the exact (prefix, container) pair |
| `BatchWriteItem` ≤ 25 requests, `BatchGetItem` ≤ 100 keys, no duplicate key per call | `DynamoDbBatching` chunks with an asserted bound, de-duplicates (last write wins), retries `UnprocessedItems`/`UnprocessedKeys` with bounded backoff, then fails |
| `Scan` pages via `LastEvaluatedKey` | every scan follows it to exhaustion; `ConsistentRead` on every read |
| `CreateTable` is asynchronous | provisioning waits for `ACTIVE` (bounded); a concurrent creator's `ResourceInUseException` converges |
| Item size ≤ 400 KB | not worked around; the store's error surfaces |
| AWS Emulator: HTTPS only, SigV4 required, per-run keys and per-run CA | the shared `Koan.Aws.Shared.AwsPrivateTrust` handler is installed through `AmazonDynamoDBConfig.HttpClientFactory` when a CA path is configured |
| .NET ignores `AWS_CA_BUNDLE` | trust is configured in code, never by disabling validation |
| SDK v4 leaves empty response collections `null` | every response collection is null-checked |

## Runtime map

| Concern | Owner |
|---|---|
| Connection grammar (`auto`, bare URL, shared key/value form) | `DynamoDbConnection` |
| Route resolution (connection, typed options, emulator, SDK chain; prefix; policy) | `DynamoDbAdapterFactory.ResolveRoute` |
| Gated AWS Emulator adoption (`KoanEnv.Gate` + `KoanMagic`) | `Runtime/DynamoDbEmulatorAdoption` over the shared `AwsEmulatorDiscovery` |
| SDK clients (one per distinct connection, host-owned, bounded) and HTTPS trust | `Runtime/DynamoDbClientManager`, `Runtime/DynamoDbHttpClientFactory` |
| Entity ↔ item (canonical document serialization, managed fields, fence token) | `Runtime/DynamoDbEntityPlan`, `Runtime/DynamoDbItems` |
| Filter evaluation over scanned records (entity + managed paths) | `Runtime/DynamoDbFilter` |
| Table readiness (describe, provision, wait `ACTIVE`, key-shape validation) | `Runtime/DynamoDbTables` as the table's child-node steps (`DataSourceNodes`) |
| Capability declaration | `Runtime/DynamoDbFeatures` |
| Repository surface | `DynamoDbRepository` |
| Health | `DynamoDbHealthContributor` (one signed `ListTables`, limit 1) |

## Design decisions

- **Low-level client only.** `DynamoDBContext` and the document model reflect over CLR types; the
  adapter builds items from strings instead, so the warm path is reflection-free.
- **One item per Entity, the document as one string attribute.** `doc` carries the framework's
  canonical document (the CouchDB exemplar's serialization: camelCase, `Replace` hydration, DATA-0100
  temporal encodings, Entity-family polymorphism, managed discriminators as top-level fields). DynamoDB
  never needs to understand it, because DynamoDB never filters it.
- **Scan execution, declared.** No `FilterExpression` is pushed. Queries and counts scan the table
  completely and the adapter evaluates the whole filter — managed isolation fields included — with the
  framework's evaluator, then orders and pages with the framework sorter. The receipts say so
  (`FilterExecutionKind.Scan`, `MaterializedAllCandidates`). This is the Redis key/value exemplar's
  posture, and it is what keeps the row-isolation predicate enforced at the adapter rather than in
  caller memory. Bounded by `MaxScanItems`. Because every read materializes all candidates, the framework
  records a `koan.data.query.fallback` fact for it; the filter pushdown guard is therefore not hosted, and a
  residual-honesty spec proves the fact is recorded instead.
- **Fenced writes under a scope.** A write or delete under a managed scope reads the stored item,
  refuses a cross-scope takeover (a delete reports the foreign row as missing), and writes with a
  condition on the item's `rev` token (or `attribute_not_exists(id)`), so a concurrent change is
  detected by the store, not by luck. Conditional replace uses the same fence. `BatchWriteItem` cannot
  carry a condition, so under a managed scope bulk upserts, bulk deletes, batch writes and `DeleteAll`
  go item by item through the same fenced `PutItem`/`DeleteItem` (a bulk upsert still checks the whole
  set first, so a foreign row rejects it before anything is written); off-scope they stay batched.
  A fence lost on every attempt throws the named concurrency error, conditional replace included.
- **Scoped deletes from the facade are check-then-delete.** The adapter does not implement
  `IConditionalDeleteRepository`, so the facade checks visibility with a scoped query and then deletes
  by identity (DATA-0156 `ScopedDeletesAtStore = false`). A row that leaves the caller's scope between
  that check and the delete can be removed; the axis report declares the gap.
- **Emulator adoption is a gated convenience.** It runs only for a route nothing configures and only
  when no explicit `AWS_*` variable is set; it is a `KoanMagic` (refused in Production without
  `AllowEmulatorDiscoveryInProduction`), lazy, decided once per host, and reported redacted.
- **No explicit mapping plans.** A declared map would have to keep managed isolation fields inside a
  mapped item; it refuses at construction with that reason.
- **No service-discovery adapter.** DynamoDB is an external service; the only local discovery is the
  emulator's own files.

## Evidence

- `Koan.Data.Connector.DynamoDb.Tests` — AWS Emulator container lane (AODB conformance, filter and
  sort convergence, Entity conformance for string and Guid keys, capability truth, conditional replace,
  chunk-crossing bulk operations, the declared scoped-delete gap).
- `Koan.Data.Connector.Dynamo.Hermetic.Tests` — Docker-free, no emulator fixture, run by the ratchet's
  `-CoreOnly` lane (its name avoids the container pattern): connection grammar, defaults, table naming,
  batching bounds, emulator adoption, boot provenance.
  Pass counts are recorded by the gatekeeper run; until then the suite is unproven.
- NativeAOT publish: not yet attempted for this package; the AWS SDK's own trimming/AOT annotations are
  an unverified dependency claim.
