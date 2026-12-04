---
type: ENGINEERING
domain: data
title: "Adapter standards"
audience: [maintainers, framework-authors, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: verified
  scope: standards marked Enforced are proved by the named spec on the stores listed; standards marked
    Target are not yet met by every adapter and name the plan row that closes the gap
---

# Adapter standards

What every adapter in a family must do, and the owner it must do it through. An adapter that needs a rule or
an algorithm a sibling also needs does not write it; it calls the owner. The gaps between this page and the
code are the rows of the [adapter convergence findings](../initiatives/adapter-convergence/FINDINGS.md).

The model these standards are moving to is [ARCH-0151](../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md):
each layer in an adapter's chain publishes tools the adapter must use and specs it must pass, and a
capability is an interface the adapter implements. That record is accepted and not yet implemented; this page
describes what holds today and is updated as each layer lands.

`Enforced` means a shared spec fails when an adapter does not conform. `Target` means the standard is decided
and the findings row in brackets names the gap. When a row is closed, its standard here becomes `Enforced` and
names the spec.

## Every adapter

| Standard | Owner | State |
|---|---|---|
| No Koan-owned member carries the `Async` suffix. | `AsyncSuffixConformanceSpec` | Enforced |
| Environment posture is a named decision, never a raw environment read. | `KoanEnv.Gate`; `EnvironmentGateConformanceSpec` | Enforced |
| Options bind through `AdapterOptionsConfigurator<TOptions>`, so readiness policy, timeout and gating keys apply to every provider. | `Koan.Data.Core` | Target (D7, R11) |
| Connection settings resolve through `AdapterConnectionResolver`. The value `auto` means "discover" on every adapter. | `Koan.Data.Core` | Target (R11) |
| Discovery probes go through `ServiceDiscoveryAdapterBase`. A credential is sent only to an endpoint the application configured, never to a discovered candidate. | `Koan.Core.Orchestration` | Target (A4) |
| Health and readiness use the family's contributor base; an adapter supplies only its probe. | `DataAdapterHealthContributorBase`, `VectorAdapterHealthContributorBase` | Enforced by use; probe duplication is Target (R16) |
| A failure reaches the caller as the family's classified failure type. An adapter maps native codes; it does not classify by message text. | `IDataFailureClassifier`, `AiFailure` | Target (R7, A1) |
| Logs and facts never carry an upstream body, a credential or a connection secret. | `Redactor` (core), `ProvenanceModuleExtensions` | Target (A1) |
| Caller-influenced text never enters a query, expression, path or literal by concatenation. It goes through the family's escaping owner, or is bound as a parameter. | see each family | Target (R1, R2, D1) |
| Every capability an adapter declares is proved by the family test kit on that store. A capability the kit cannot prove is declared unsupported. | family test kits | Target |

## Relational adapters

| Standard | Owner | State |
|---|---|---|
| A JSON path or any text placed in a SQL literal goes through `RelationalJsonPath` (`Literal`, `SqlLiteral`). A dialect never writes `'...'` around text itself. | `Koan.Data.Relational` | Enforced for JSON paths by `DictionaryKeyConvergence` (SQLite, DuckDB, PostgreSQL, SQL Server, MySQL); other literals Target (R1) |
| An identifier is quoted by the dialect's `Quote`. No private copy. | dialect | Target (R1, R15) |
| SQL is built with its qualifier; finished SQL is never rewritten by text replacement. | dialect and plan | Target (R2) |
| `IRelationalDdlExecutor.ColumnMatches` answers the type question only. Nullability, generation and projection are compared by the orchestrator: a key column is `NOT NULL`; a non-key column's nullability is never drift. | `RelationalSchemaOrchestrator.Matches` | Enforced by the legacy-mapping specs (PostgreSQL, SQL Server, MySQL) |
| Which key types can be store-generated is decided at mapping compile time, the same on every store. | `MappingPlanCompiler` | Target (R3) |
| A repository exposes its `StoreFeatures`; the base passes them to the schema owner and the query builder. | `RelationalRepositoryBase` | Target (R5) |
| An unreachable database is reported as unreachable, never as an absent table. | `IRelationalDdlExecutor` | Target (R4) |
| Index names come from `RelationalIndexNames`; an existing index is verified by one shared rule and the orchestrator decides the outcome. | `Koan.Data.Relational` | Target (R9) |
| A raw read inside a unit of work sees the same thing on every store. | `RelationalRepositoryBase.OpenReadOnlySession` | Target (R6) |
| An adapter repository contains statements and spellings. Insert, upsert, conflict outcome and identity checks are base templates. | `RelationalRepositoryBase` | Target (R10, R12, R13, R14) |

## Document and key-value adapters

| Standard | Owner | State |
|---|---|---|
| A field path is built once: member naming applies to CLR segments, a dictionary key passes through verbatim, and the adapter supplies one quote function for its query language. | `Koan.Data.Core` (to be added) | Target (D1) |
| Literal pattern escaping for `Contains`, `StartsWith` and `EndsWith` comes from one owner. | `FilterPatterns` (to be added) | Target (D2) |
| A scan-based store filters, sorts and pages through the key-value owner, with an identity tie-break so pages are stable. | `KeyValueStore`, `KvFilterEvaluator` | Enforced for Json and InMemory; Target for Redis and DynamoDB (D3) |
| Document serialisation options come from `ComparableScalarEncoding`; a managed write guard is compared with the same options the document was stored with. | `Koan.Data.Core` | Target (D4, D5) |

## Vector adapters

| Standard | Owner | State |
|---|---|---|
| Metadata filter meaning is the oracle's (`DictionaryFilterEvaluator`): null, missing key, array membership, set and range semantics are the same on every store. | `VectorFilterCoordinator`, `VectorMetadataTerms` (to be added) | Target (V2) |
| A metadata scalar is normalised once, the same way on write and on filter. | `VectorMetadata` | Target (V1) |
| Embedding and request validation, and similarity normalisation, are framework rules. The adapter converts its native score to raw cosine, L2 or dot. | `Vector`, `VectorSimilarity` (to be added) | Target (V4, V6) |
| A REST store retries reads only. A write is never retried on a transport or gateway error. | `VectorRestClient` (to be lifted from `SearchEngineClient`) | Enforced for Elasticsearch and OpenSearch; Target elsewhere (V3) |
| Collection and index names come from `VectorAdapterNaming`. | `Koan.Data.Vector` | Enforced by use |
| A filter the store cannot answer is refused with `VectorFilterUnsupportedException`, never answered approximately. | `VectorFilterCoordinator.Gate` | Enforced by use; Chroma `Ne`/`Nin` is Target (V2) |

## AI adapters

| Standard | Owner | State |
|---|---|---|
| A non-success response becomes an `AdapterFailureException` through `AiFailure`. The log line carries status, kind and code, never the body. | `Koan.AI.Resilience` | Enforced for Anthropic, Gemini, OpenAI, GLM; Target elsewhere (A1) |
| Every HTTP client is a core `AdapterHttp` from the AI profile (`AiFailure.Profile`): a timeout, retry by scope and kind, pooled connections, redacted capture. | `Koan.Core.Http`, `Koan.AI.Resilience` | Enforced for Anthropic, Gemini, OpenAI, GLM; Target elsewhere (A1, A10) |
| An error event inside a successful stream ends the stream with a classified failure. | `AiFailure.TryCreateFromStreamEvent` | Target (A1, A6) |
| `FinishReason` is the normalised vocabulary. A structured-output call whose response was truncated or refused throws; it never returns partial JSON. | `AiFinishReason` (to be added), the `Ai.Chat<T>` path | Target (A3) |
| Token usage is reported on chat and on stream. | adapter, required by the contract | Target (A3) |
| Message parts and attachments are resolved by one function; the adapter supplies the vendor block shape. | `AiPartContent` (to be added) | Target (A5) |
| A CLI adapter runs chat and stream through the concurrency gate, redacts stderr, and declares a profile instead of re-implementing the base. | `CliAdapterBase` | Target (A2, A11) |
| An OpenAI-compatible provider is a dialect row (`OpenAiWireDialect`) on the one OpenAI wire. | `OpenAiWireAdapter` | Enforced for LM Studio, llama.cpp; Target for OpenAI, GLM (A6) |
| Credentials resolve through one function: configured value, then the provider's environment variables, whitespace treated as unset. | `AiCredential` (to be added) | Target (A8) |

## Storage, messaging and auth adapters

| Standard | Owner | State |
|---|---|---|
| A storage key is normalised and validated once, before routing; every provider accepts and refuses the same keys. | `Koan.Storage` | Target (S1) |
| A provider keeps only its physical containment check. | provider | Enforced by use |
| PKCE, state and nonce checks come from the auth server's implementation, compared in constant time. | `Koan.Web.Auth.Server` | Target (W1) |
| Payload limits, ingress trust and routing are decided in `Koan.Communication`; a broker adapter owns topology, signing and settlement. | `Koan.Communication` | Enforced by use |

## Adding or changing an adapter

1. Find the sibling adapters and the family owner before writing anything.
2. If a sibling already does what you need, the logic moves to the owner in the same change.
3. Run the family test kit on the store. A standard marked Enforced that the store fails is a defect in the
   adapter, not a reason to weaken the kit.
