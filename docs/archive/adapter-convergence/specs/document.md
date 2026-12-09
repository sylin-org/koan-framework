---
type: GUIDE
domain: data
title: "Layer spec: (document) — no layer"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: proposal under ARCH-0151, the data spec and the core spec; nothing is implemented; facts cite the
    document and key-value inventory (DK), which cites source
---

# Layer spec: (document) — no layer

Method: [README](README.md). Parents: [data](data.md), [core](core.md). Evidence:
[DK](../inventory/document-keyvalue.md) and `raw/dockv-*.md`. Sibling: [key-value](key-value.md).

## 1. Scope and chain

Mongo, CouchDB and Couchbase sit directly beneath data. There is no document layer (data §1, §14): filter walk,
stored body, index plan and revisioned write are data tools and capabilities (data §5, §6).

## 2. What an adapter is, after

An adapter is the five primitives (data §4), the capability interfaces below, its `IFilterSpelling<TNode>`, and
a `StoreProfile` (data §4) and `AdapterProfile`, probe and failure map (core §2) on its factory. Primitives take a
`RecordKey<TKey>` whose text form the pipeline issued within the largest key (data §4).

### 2.1 Primitives today

| Primitive | Mongo | CouchDB | Couchbase |
|---|---|---|---|
| `Read` | `Find` on identity, limit 1 | GET `/{db}/{id}` | KV `GetAsync` |
| `Write` | `ReplaceOne` upsert (`MongoRepository.cs:500-536`) | GET `_rev`, then PUT (`CouchDbRepository.cs:289-316`) | KV `UpsertAsync` (`CouchbaseRepository.cs:260`) |
| `Remove` | `DeleteOne` | GET `_rev`, then DELETE `?rev=` | KV `RemoveAsync` |
| `Scan` | `Find` with empty filter (no method today) | `_find` with empty selector (no method today) | `SELECT RAW doc` (no method today) |
| `Clear` (no bound, data §4) | `DeleteMany {}` (`:219-225`) | all revisions, then `_bulk_docs` tombstones (`:157-172`) | read ids, then delete (`:191-199`) |

### 2.2 Capabilities after

All interfaces and their kinds are from data §5.

| Interface | Mongo | CouchDB | Couchbase |
|---|---|---|---|
| `IQueryRepository` (`FilterSupport`) | ✓ nested paths; `IgnoreCase` false | ✓ nested paths; `IgnoreCase` false; whole sort pushed only when it is `_id` (data §4) | ✓ nested paths; `IgnoreCase` false |
| `IBulkRead` (`MaxKeys`) | ✓ 1,000 (`MongoRepository.cs:122-134`) | ✓ none (`_all_docs`) | — (pipeline fan-out replaces its parallel ×16) |
| `IBulkWrite`, `IBulkRemove` (`MaxItems`, `ReportsItemOutcomes`) | ✓ none, false (one ordered `BulkWrite`) | ✓ none, true (`_bulk_docs` per-document result) | — (pipeline loop) |
| `IConditionalWriteRepository`, `IConditionalDeleteRepository` | ✓ native guarded filter, one call | via the revision retry tool, at most five attempts (data §6) | as CouchDB |
| `IRevisionedWrite` | — | ✓ `_rev` | ✓ CAS |
| `IInsertOnlyRepository` | ✓ `$setOnInsert` | ✓ PUT without `_rev`; 409 → `Conflict` | ✓ `InsertAsync`; exists → `Conflict` |
| `IPartialWrite` | ✓ `$set` | — | — |
| `INativeExpiry` | ✓ TTL index | — | ✓ document expiry (today filtered out, `CouchbaseDocumentPlan.cs:159,168`) |
| `IIndexStore` (`CanIndex`, `SupportsUnique`) | ✓ single, compound, unique, TTL, text | — | ✓ GSI, unique |
| `IFastCount` | ✓ `CountDocuments` | — | ✓ `COUNT(1)` |
| `IAggregateRepository`, `ILexicalSearchRepository`, `ICounterpartQueryRepository` | ✓ `$group`, `$text`, `$lookup` | — | — |
| Registered query binding (`IDataSourceIntegration`, unchanged) | pipeline stages | — | SQL++ |

Each satisfies isolation (data §5) by a conditional or revisioned write.
### 2.3 What each keeps

| Adapter | Keeps (DK "Irreducible") | Lines today → kept |
|---|---|---|
| **Mongo** | client published per route (section 5); BSON leaves and value mapping (`MongoValues.cs`); `$lookup` envelope; index model DDL with collation, text weights, TTL; `$text` and typing regex; `$group`; failure map (11000); `hello` processId store proof; registered pipeline binding with `$out`/`$merge` ban; inspector | 3,966 → ~1,850 |
| **CouchDB** | Mango leaves; `_find` body; `_all_docs`; `_bulk_docs` tombstones; `?rev=`; PUT database with 412 accepted; `error`/`reason` failure map; HTTP calls over core's client | 1,878 → ~550 |
| **Couchbase** | N1QL leaves; `ORDER BY` with `META(doc).id`; KV calls with CAS and durability; RequestPlus; GSI and collections DDL; WaitUntilReady; inspector; neutral reader; SQL++ binding | 2,257 → ~885 |

Kept counts remove control flow, batch classes, filter walks, entity plans, memos, client and route code.

## 3. Filter spelling, body layout, index plan

### 3.1 `IFilterSpelling<TNode>` (data §6)

All three declare the same twelve scalar operators today: `Eq`, `Ne`, `Gt`, `Gte`, `Lt`, `Lte`, `In`, `Nin`,
`StartsWith`, `EndsWith`, `Contains`, `Exists` (`MongoFeatures.cs:10-22`, `CouchDbFeatures.cs:33-48`,
`CouchbaseFeatures.cs:10-22`).

| | Mongo | CouchDB | Couchbase |
|---|---|---|---|
| `TNode` | `BsonDocument` | Mango `JsonNode` | N1QL text; values bound as parameters by the framework |
| Collection operators | `Has`, `HasAny`, `HasAll`, `HasNone`, `Size`, `HasContains`, `Exists` | `Has`, `HasAny`, `HasAll`, `HasNone`, `Size` | as Mongo |
| Combinators | `$and`, `$or`, `$nor` for not | `$and`, `$or`, `$not` | `AND`, `OR`, `NOT` |
| Null leaves | `{path: null}`; `Ne null` as `$exists` and `$ne null` | `$eq null`; `$ne` with `$exists` | `IS NOT VALUED` / `IS VALUED` |
| String leaves | `$regex` over an escaped literal | `$regex` over an escaped literal | `LIKE` with backslash escape |
| Collection leaves | `$all`, `$elemMatch`, `$size`, `$in` | `$all`, `$size`, `$in`, `$not $in` | `ANY` / `EVERY … SATISFIES`, `ARRAY_LENGTH` |
| Field rendering over `FieldName` (data §6) | dot join | dot join | backtick quote (`CouchbasePath.cs:12`) |

### 3.2 Profiles: body layout and limits (data §4, core §5.7)

| | Mongo | CouchDB | Couchbase |
|---|---|---|---|
| Identity member | `_id` | `_id` (and `_rev` reserved) | key outside the body; `id` inside |
| Managed values | top level, by storage name | nested under `koan` | top level |
| Reserved prefix | — | `_` (underscore members hoisted under `koan`) | — |
| Native type mapping after the stored body | BSON types: dates, decimal, bytes, `TimeSpan` ticks, Guid as string | none | none |
| Largest key (`StoreProfile`) | — | — | 250 bytes; today's `koan:` SHA-256 form for longer keys (`CouchbaseDocumentPlan.cs:124-127`) is deleted |
| Name grammar (`AdapterProfile`, core §5.7) | identifier 190 bytes (`MongoAdapterFactory.cs:211-223`) | database name lowercase (`CouchDbRepository.cs:433-460`) | collection 251 bytes; scope 30 bytes |

### 3.3 Index plan (data §6): what each supplies

| | Mongo | Couchbase |
|---|---|---|
| DDL spelling | `CreateMany` of index models: single, compound, unique, TTL (`ExpireAfter` zero), text with weights and language, collation | `CREATE PRIMARY INDEX … USING GSI`; `CREATE [UNIQUE] INDEX` |
| Reading back | `listIndexes`, compared on unique, sparse, hidden, partial, collation, TTL, name, text weights (`MongoSchema.cs:186-215, 321`) | GSI definitions from the system catalog (today none: `IF NOT EXISTS`) |

CouchDB supplies none. Escaped literals in `$regex` and `LIKE` leaves are framework-issued (data §4).

## 4. Mandates and decisions

From data §4, §5, §6 and core §3, §5.4–5.6; none added. The inventory's disagreements are decided there.

## 5. From core

| Concern | Core part | Each adapter still supplies |
|---|---|---|
| Route, discovery, `auto` | `ServiceDiscoveryAdapterBase`, one meaning of `auto` (core §5.4) | Mongo: `mongodb://` parsing for store identity; CouchDB: port 5984; Couchbase: 8091 console-port drop |
| Client per route | `BoundedMemo` with leases (core §5.1, §5.4) | Mongo: `MongoClient` construction, published per route as a driver tool for a paired store (MongoAtlasVector), as `Koan.Redis` publishes its connection; Couchbase: cluster connect and WaitUntilReady |
| HTTP | `AdapterHttp` (core §5.5) | CouchDB: its calls; `_find`, `_all_docs` declared `Safe`; writes `Never` |
| Credentials | `CredentialResolver`, `Secret` (core §5.6) | environment variable names: `COUCHDB_USER`/`COUCHDB_PASSWORD`, `COUCHBASE_USERNAME`/`COUCHBASE_PASSWORD`; secret header `Authorization` (CouchDB); no defaults |
| Probe | `IAdapterProbe` (core §3) | `ping`; GET `_up`; Couchbase `PingAsync` |
| Failure | `AdapterFailureKind`, `FailureMap` (core §5.8) | Mongo: server error category and 11000; CouchDB: HTTP status and `error` code (409, 412, 404); Couchbase: SDK exception types (`DocumentNotFound`, CAS mismatch, `DocumentExists`) |

## 6. Initialization steps

Tiers from data §8 and core §5.3.

| Tier | Mongo | CouchDB | Couchbase |
|---|---|---|---|
| Validate | collection exists when External | database exists when External | scope and collection exist when External |
| Provision | create collection | PUT database | create scope and collection; primary index when queryable |
| Verify | read indexes, compare with the index plan | — | read GSI definitions, compare with the index plan |

## 7. Specs

From data §9, owed by interface as in section 2.2; today only Mongo runs them all (DK "Spec adoption").

## 8. Removed

The three query compilers as walkers; the three entity plans; `MongoBatch` and the CouchDB and Couchbase batch
classes; schema memos; `MongoClientManager`, `CouchDbClientManager`, `CouchbaseResourcePool` as caches; the three
`*Features` classes; Mongo's unused `IClientSessionHandle` parameters; default credentials.

## 9. Order of work

1. Data steps 1–7 and the key-value rebuild ([key-value](key-value.md) §11), which deliver batching, the
   revision retry tool and `IRevisionedWrite`; data's filter walk and stored body.
2. **CouchDB** and **Couchbase** prove the design first: one spells JSON nodes, the other parameterized text;
   one revision is a string token, the other a CAS value; one has no index plan, the other GSI.
3. Index plan and the verify step; then **Mongo**, which adds native guarded writes, native expiry, partial
   writes and its own query capabilities on a proven base.

## 10. Open questions

| # | Question | Options | Recommendation |
|---|---|---|---|
| 1 | CouchDB pushes only `_id` sorts, because a Mango sort needs an index it never creates | Implement `IIndexStore` with Mango `_index` for declared indexes; or sorts stay in the pipeline | Pipeline for the first rebuild; `IIndexStore` on CouchDB when a sample needs pushed sorts |
| 2 | Mongo multi-document transactions (`IClientSessionHandle` plumbed, always null) | Implement `IAtomicBatch` and `IAtomicCommitProvider`; or not now | Not in the first rebuild; data's proceed-with-warning covers it |
| 3 | `IgnoreCase` pushdown (Mongo collation or regex `i`, Couchbase `LOWER`) | Set `FilterSupport.IgnoreCase` on the store that can; or always residual | Residual in the first rebuild on all three |
