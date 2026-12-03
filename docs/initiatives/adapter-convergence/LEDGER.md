---
type: GUIDE
domain: architecture
title: "Adapter convergence: ledger"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: progress record; C1 committed, C2 done and pending review
---

# Ledger

The one authoritative record of progress. If this file and your recollection disagree, this file is right.
Update it in the same commit as the work it describes, or immediately after recording BLOCKED.

## RESUME HERE

> **Next task:** C4 (probe, `auto`, `LocalRoute`, clients per route)
> **State:** B1, C1 and C2 committed; C3 reviewed and committed
> **Last commit touching this initiative:** `ca894ee68` (`docs(initiatives): record the owner's five family decisions (adapter convergence)`)

Update these three lines before you start a task, so an interruption leaves an accurate resume point.

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| B1 | Baseline results and adapter sizes | Done | child of `84db11d36` | [BASELINE.md](BASELINE.md): 24 of 25 targets green, Milvus not run |
| C1 | `BoundedMemo` | Done | `84db11d36` | build, 14 memo specs, Data core, forge docker-free, docs, skills |
| C2 | Failure kinds, `Secret`, `CredentialResolver` | Done | child of `d4e2f5fb6` | build, 37 new core specs (428/428), Data core, AI unit, web and connectors, InMemory, Json, Sqlite, forge docker-free, docs, skills |
| C3 | `AdapterHttp` | Done | child of `ca894ee68` | build, 462/462 core (34 new), AI unit 404, AI web, connectors Anthropic, Gemini, OpenAI, docs, skills |
| C4 | Probe, `auto`, `LocalRoute`, clients per route | Not started | | |
| C5 | Node graph and initialization pipeline | Not started | | |
| C6 | `CapabilityBinding`, `AdapterWorker`, `RetrySchedule` | Not started | | |
| C7 | Core conformance class | Not started | | |
| C8 | Core proved on Redis and the OpenAI-compatible sub-layer | Not started | | |
| D1 | Entity descriptor with the member table | Not started | | |
| D2 | Per-type caches folded into the descriptor | Not started | | |
| D3 | Source binding and variant; issued names | Not started | | |
| D4 | Operation context; contributors declare inputs | Not started | | |
| D5 | Five primitives and the pipeline's primitive path | Not started | | |
| D6 | Capability binding for data; `DataCaps` deleted | Not started | | |
| D7 | Data tools | Not started | | |
| D8 | Mandate specs on every store | Not started | | |

States: `Not started` · `In progress` · `Done` · `BLOCKED`. Phase 3 to 5 rows are added when their cards are
written.

## Bridges

| Bridge | Users remaining |
|---|---|
| Legacy repository path | not yet created |
| `IDescribesCapabilities` for non-data families | 31 files reference it today |

## Consolidation register

Where the same standard is stated twice, a rule is held in several places, or complexity sits with consumers
that one owner could hold. Leads add rows from their entry's "Consolidation seen"; the consultant sets the
disposition: a card, a spec change, or a reasoned "no". A row closes when its card lands. The remedy is always a
shape (ground rule 11), never a new check.

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| R1 | spec review | Source-scanning guard and adoption check planned in core 9 and data 9, on top of the mandates they restate | The layer's shape; one conformance class per layer | Done in the specs (core 13, "Design in place of guards") and in ARCH-0151 as amended; built by C7 and D8 |
| R2 | B1 | Conformance is found twice by name: `scripts/forge-verify.ps1:58` (file suffix `AodbConformanceSpec.cs`) and `:117` (filter `~Aodb`), so it runs 6 of a record store's specs and misses the rest | The kit's one class per layer; the runner finds it by base type | D8 |
| R3 | B1 | Record kit has separate bases (`AodbConformanceSpecsBase`, `UniqueIndexTenancySpecsBase`), vector kit has five, each needing its own derived class per store | One class per layer, specs as methods | D8 (record), phase 3 vector |
| R4 | spec review | Four `*.AdapterSurface.TestKit` projects (cache, data, vector, web) each build their own host and fixture pattern | Core conformance class in the shared testing project | C7 sets the base; each family folds in with its rebuild |
| R5 | C1 | Three dated records still name `BoundedSingleFlightCache` (`docs/MEMORY.md:653`, `FINDINGS.md` D6, data-root inventory) | none: dated records | No. They are evidence of the state at their date |
| R6 | C2 | Two redactors with their own key lists: `src/Koan.AI/Resilience/AiSecretRedactor.cs:12`, `src/Koan.Core/Redaction.cs:16` | Core's `Redactor` | Done in C3 |
| R7 | C2 | One connector finds its key three ways, two with a raw environment read: `OpenAiWireDialect.cs:147`, `OpenAiModule.cs:94`, `OpenAiAdapterContributor.cs:129` | `CredentialResolver` | C8 |
| R8 | C2 | Seven data classifiers each restate unique conflict with the same commit outcome and dispositions, and each sets the failure code | Data's layer derives outcome, dispositions and the Problem word from the kind; the store supplies a `FailureMap` | D7 (the layer side); each family rebuild (its classifiers become maps) |
| R9 | C2 | `UniqueValueConflictException.FailureCode` is set in seven classifiers and read as a Problem word in three places (`CommandExtensions.cs:83`, `EntityEndpointService.cs:2106`, `McpRpcHandler.cs:252`) | The word follows from `DataFailureKind.UniqueConflict` in one place | D7, with R8 |
| R10 | C2 | `AiTransientRetryHandler.cs:120` restates 429, 503 and 529 beside the status map | `AdapterHttp` retries on the kind | Done in C3 |
| R11 | C2 | Fixed-time comparison written by hand with its own length guard: `OAuthProtocolEndpoints.cs:554` | `Secret` | phase 4, auth |
| R12 | C3 | Atproto carries the same user-directed address guard as `AdapterHttp`: `AtprotoHttp.cs:26`, `:38` | `HttpProfile.UserDirected` | phase 4, auth |
| R13 | C3 | Five vector clients restate a transient status list with their own retry loop: `ChromaClient.cs:94`, `MilvusClient.cs:86`, `QdrantClient.cs:88`, `WeaviateClient.cs:94`, `SearchEngineClient.cs:132` | `AdapterHttp` | phase 3, vector |
| R14 | C3 | `sp.GetService<TimeProvider>() ?? TimeProvider.System` in 7 places in `src`, 4 of them AI modules | Core registers the host clock once | C5 |
| R15 | C3 | Each AI adapter has its own `WireJsonOptions` and serializes by reflection (`AnthropicAdapter.cs:23`, `GeminiAdapter.cs:29`, `OpenAiAdapter.cs:35`) | Source-generated wire contexts through `AdapterHttp.Send<T>` | phase 4, AI |
| R16 | C3 | Gemini states its retry wait in the body; the retry reads only `Retry-After` | A profile member that reads a wait from the body | phase 4, AI |
| R12 | C3 | The user-directed guard is copied: `AtprotoHttp.cs:26` and `AdapterHttp` | `HttpProfile.UserDirected` | |
| R13 | C3 | Five vector clients restate a transient status list in their own retry loop: `ChromaClient.cs:94`, `MilvusClient.cs:86`, `QdrantClient.cs:88`, `WeaviateClient.cs:94`, `SearchEngineClient.cs:132` | `AdapterHttp` | |
| R14 | C3 | The retried kinds are written twice: `AdapterHttp.cs:327`, `AiProviderException.cs:98` | `AdapterFailureKinds.IsTransient` | Done in C3 (consultant review) |
| R15 | C3 | Stream error events classify through the AI map alone (`AiProviderFailure.cs:144`), so a 500 in a stream is `Unknown` and from `AdapterHttp` is `Transient` | `AdapterHttp.MeaningOf` | Done in C3 (consultant review) |
| R16 | C3 | `sp.GetService<TimeProvider>() ?? TimeProvider.System` in 7 places, 4 of them AI modules | Core registers the host clock once | |
| R17 | C3 | Each AI adapter keeps its own reflective `WireJsonOptions` (`AnthropicAdapter.cs:23`, `GeminiAdapter.cs:29`, `OpenAiAdapter.cs:35`) | Source-generated wire contexts through `AdapterHttp.Send<T>` | |

## Owner decisions

None is waiting. The core and data specs are accepted, and the owner decided the five family questions on
2026-12-02; each page's section 12 (auth: section 7) holds the full text.

| Page | Question | Decision |
|---|---|---|
| [ai](specs/ai.md) | Restricting a vendor to cloud or CLI | Cloud and CLI are separate adapters, named in `Koan:Providers`. With nothing configured, election probes locally and prefers a usable CLI |
| [messaging](specs/messaging.md) | Mesh signing key | A configured `Secret` resolved by core; a fixed development key outside Production with a boot warning; no key in Production means no authenticated lane, degraded, still running |
| [messaging](specs/messaging.md) | Redis pub/sub transport | Its own package, `Koan.Communication.Connector.Redis`; connectors grouped by technology, a sub-layer when a group's second adapter arrives |
| [cache](specs/cache.md) | Store failure on a cache call | Never fails the call: reads miss, writes and removes are dropped, the node degrades and warns. Lost removes are replayed on recovery, or the generation is bumped |
| [auth](specs/auth.md) | Test provider outside Development | The standard `KoanMagic` gate: on in Development, on by `Enabled=true` elsewhere, and in Production only when also unlocked |

One rule runs through three of them: a missing or failing part degrades its node with a reason and warns at
boot; it does not stop the host.

Questions that are a store's own (DuckDB constraint codes, CouchDB pushed sorts, Mongo transactions,
`IgnoreCase` pushdown, DynamoDB native TTL, native score meaning per vector store, write visibility on Chroma
and Redis vector) are settled by measurement inside their phase 3 task, not by the owner.

## Entries

### B1 · Baseline — Done

**Commit:** the child of `84db11d36`. **Lead:** Sonnet session, 2026-12-02, in the main checkout (the app could not
create a worktree).

`forge-verify -All` at `84db11d36`: record 14 of 14 adapters green; vector 10 of 11 green, Milvus not run (its
fixture's `minio/minio` image cannot be pulled). Adapter sizes and the guard counts are in
[BASELINE.md](BASELINE.md).

**What the baseline does not cover.** `forge-verify` runs only the `Aodb` conformance specs: 6 per record adapter
(11 for Mongo) and 28 per vector adapter. It is not a connector's whole test project, and the three known
Firebird failures sit outside it. D8 records the whole matrix before any family is rebuilt. Until then a task
that touches the data pipeline also runs the whole test projects of the docker-free connectors (acceptance
contract, item 3).

### C1 · `BoundedMemo` — Done

**Commit:** `84db11d36`. **Reviewed:** consultant, 2026-12-02. **Lead:** Opus session, 2026-12-02.

**Explore summary.** Task: one public bounded, single-flight memo in `Koan.Core`, replacing Data's internal
`BoundedSingleFlightCache`. Intent and expression: a layer or adapter holds per-key values or resources with
`new BoundedMemo<TKey,TValue>(capacity, ...)` and `Get` / `Rent`; no registration, no option type. Guarantee: one
creation per key however many callers ask at once, a bound that evicts the least recently used instead of refusing,
failures not kept unless declared, and a rented resource never disposed while leased. Corrections: a creation that
asks for its own key throws instead of waiting for itself; a key used through both `Get` and `Rent` throws. Code
read: `BoundedSingleFlightCache` (with its trimming note), its two readers `DataService` and `DataSourceRegistry`,
`KeyedLeaseGate` (the separate primitive core 5.1 keeps), and the Data specs that pinned the old at-capacity throw.
Owner: `Koan.Core.Concurrency`, beside `IKeyedLeaseGate`. Disposition: old type rebuilt as the core tool and deleted.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0; 1 warning, CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13`, which this task does not touch (not new) |
| `BoundedMemoSpec` (14 specs) in `Koan.Core.Tests` | 14/14 passed, three runs; the whole project 391/391 (including `AsyncSuffixConformanceSpec`) |
| `Koan.Tests.Data.Core` | 1001/1001 passed, exit 0 (run before the review change; the two spec classes below re-ran after it) |
| `Koan.Data.Cutover.Tests`, `DefaultRouteTransitionSpec` (NK-170) | 7/7 passed |
| `AggregateConfigHostOwnershipSpec`, `SourcePolicySpec` after the review change | 55/55 passed |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 (record InMemory, Json, Sqlite; vector InMemory, SqliteVec) |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0 |

**Public surface.** `BoundedMemo<TKey,TValue> : IAsyncDisposable`: constructor `(capacity, expireAfter?,
keepFailuresFor?, comparer?, time?)`; `Get(key, Func<TKey,TValue>)`; `Get(key, Func<TKey,CancellationToken,
ValueTask<TValue>>, ct)`; `Rent(key, same factory, ct)` returning the nested `Lease : IAsyncDisposable` with
`Value`; `TryGet(key, out value)`; `DisposeAsync()`.

**Deviations from the card.**

1. *Two Data specs changed their expectation*, because core 5.1 changes the property they pinned (at capacity:
   throws → evicts the least recently used). `AggregateConfigHostOwnershipSpec.Repository_capacity_rejects_before_
   constructing_an_unadmitted_provider_resource` became `Repository_capacity_evicts_the_least_recently_used_route`;
   it counts creations per Entity because the host's outbox worker also takes a repository and shares a bound of 1.
   `SourcePolicySpec.Source_catalog_rejects_duplicates_capacity_and_every_change_after_freeze` now checks that a
   full plan cache admits a new plan; the source-catalog capacity check in it is unchanged.
2. *The `supersedes` admission hook (NK-170) is gone*, with `DataService.CacheKey.Supersedes`. A repository whose
   binding has moved on is never asked for again, so least-recently-used eviction removes it; the NK-170 cutover
   spec still passes.
3. *Expiry and failure retention are declared per memo* (constructor) and measured per entry from its creation.
   No caller in the spec needs a lifetime chosen by the factory.
4. *Two `Get` overloads*, synchronous and async. Data's readers are synchronous, and the other way would put
   sync-over-async at every synchronous caller. `Rent` is async only.
5. *One top-level type with a nested `Lease`*; `Rent` cannot return a lease without one.
6. *`TryGet` keeps the old type's semantics* (waits for a creation in another flow, reads absent for one in this
   flow) through an `AsyncLocal` record of the creations in progress instead of a re-entrant monitor. The same
   record turns a creation that asks for its own key into a correction; the old type recursed into the factory.
7. *Ownership follows the verb*: `Get` values are never disposed, `Rent` values are, and mixing them on one key
   throws. The memo is `IAsyncDisposable` so that C4's client holder can release connections at shutdown.
8. *Review change (consultant, 2026-12-02).* Eviction at capacity prefers the least recently used entry whose
   creation has finished, and drops one still being created only when every entry is; otherwise a full memo
   admitted a second creator for a key in flight. Spec:
   `At_capacity_a_finished_entry_is_evicted_before_one_still_being_created`. The consultant accepted the surface,
   `TryGet`'s semantics, dropping `Supersedes`, and memo-wide `expireAfter` (deviation 3).
9. The old constructor's `name` parameter is gone: it named the cache in the at-capacity error, which no longer
   exists. `Koan.Core.Tests` gained a `Microsoft.Extensions.TimeProvider.Testing` reference (already centrally
   versioned) for the expiry specs.

**Renames.** `GetOrAdd` → `Get`; `TryGetCompleted` → `TryGet`. The type keeps the spec's name.
**Types deleted.** `Koan.Data.Core.Runtime.BoundedSingleFlightCache` (the namespace had no other type).
**Bridge users remaining.** Legacy repository path: not yet created. `IDescribesCapabilities`: 31 files in `src`.
**Adapter lines.** No adapter changed.

**Seen, not done.**

- CS0419 (ambiguous `cref` to `Verify`) in `src/Koan.Identity/Audit/AuditChain.cs:13`.
- `docs/MEMORY.md:653`, `FINDINGS.md` D6 and the data-root inventory still name `BoundedSingleFlightCache`. They are
  dated records and evidence, so this task leaves them as they are.

### C2 · Failure kinds, `Secret`, `CredentialResolver` — Done

**Commit:** the child of `d4e2f5fb6`. **Reviewed:** consultant, 2026-12-02, no change asked. **Lead:** Opus
session, 2026-12-02, in the main checkout.

**Explore summary.** Task: give every adapter family one failure vocabulary, one map from native failures to it,
and one way to hold and find a credential, in `Koan.Core`; re-express data's and AI's kinds over it. Intent and
expression: an adapter declares `new FailureMap(...).For<TException>(readCodes, (code, kind), ...)` and resolves
`new CredentialResolver().FromOptions(key, value).FromEnvironment(names)` and calls `TryResolve`; no registration, no option
type. Guarantee: a failure means the same thing in every family and is never read from message text; a credential
never prints and compares in fixed time. Corrections: a code mapped twice or to `Unknown`, a type declared twice,
a family kind that refines nothing, and a resolver that declares sources after "none expected" are refused where
they are written. Code read: `DataFailureKind`, `DataFailure`, `DataFailureCorrections`, `DataFailurePolicy`,
`UniqueValueConflicts`, `DataJobLedger.ClaimNext`, the seven data classifiers, `AiProviderFailure`,
`AiProviderFailureKind`, `AiProviderException`, `AiSecretRedactor`, `AiProviderProblem`, `OpenAiWireDialect.
ResolveApiKey`, `Koan.Core.Configuration`, `KoanEnv`, `Redaction`, `EnvironmentGateConformanceSpec`. Owners:
`Koan.Core.Failures` (new folder; `Koan.Core.Adapters` is deleted by C5) and `Koan.Core.Security`. Disposition:
`AiProviderFailureKind` deleted; `DataFailureKind` rebuilt as the two kinds data adds; AI's classification rebuilt
on two maps; data classifiers kept, their kind names moved.

**Public surface.** `Koan.Core.Failures`: `AdapterFailureKind` (`Unknown`, `Unreachable`, `Timeout`, `Unauthenticated`,
`Forbidden`, `RateLimited`, `Overloaded`, `InvalidRequest`, `NotFound`, `Conflict`, `Transient`); `FailureMeaning`
(`Kind`, `FamilyKind`, implicit from a core kind); `FailureMap` (constructor from codes that arrive without an
exception; `For<TException>(readCodes, codes)` and `For<TException>(meaning)`; `Classify(string?)`,
`Classify(int)`, `Classify(Exception, out string?)`); `AdapterFailureException` (`Kind`, `NativeCode`, `RetrySafe`,
`RetryAfter`). `Koan.Core.Security`: `Secret` (`Reveal()`, `Marker`, fixed-time `Equals`, `==`, `!=`);
`CredentialResolver` (`NoneExpected`, `Expected`, `Sources`, `FromOptions`, `FromEnvironment`, `FromFile`,
`FromDiscovery`, `TryResolve(configuration, out secret, out source)`). Data: `DataFailureKind` (`UniqueConflict`,
`CrossScope`); `DataFailure` takes a `FailureMeaning` or a `DataFailureKind` and exposes `Kind` (core) and
`DataKind`; `DataFailure.CoreKindOf(DataFailureKind)`.

**How a family adds kinds.** It declares an enum of only the kinds it adds and states, in one switch, the core kind
each refines (`DataFailure.CoreKindOf`). A map entry carries `new FailureMeaning(coreKind, familyKind)`; the family
matches `meaning.FamilyKind is DataFailureKind.UniqueConflict`, everyone else reads `meaning.Kind`. Core stays
non-generic and knows no family: `FamilyKind` is typed `Enum?`, a boxed value of the family's enum, chosen over a
string (a string set is what the Capabilities mandate forbids), an `int` (untyped, collides across families) and a
class-per-kind (cannot be a constant pattern or an attribute argument, which the AI specs use).

**`Secret` is a sealed class.** Logging, formatting and serializers take arguments as `object`: a class arrives as
itself, so `ToString` (`[secret]`) is its only text however it is passed, and it has no public property for a
structured logger or serializer to read (JSON writes `{}`). A struct would add a `default` that looks like a
credential and holds none; an absent credential is a null `Secret`. Equality compares SHA-256 digests taken at
construction with `FixedTimeEquals`, so neither content nor length shows in its timing.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0; 1 warning, CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13` (not new) |
| `Koan.Core.Tests` (whole project) | 428/428 passed; 37 new: `FailureMapSpec` 21, `SecretSpec` 8, `CredentialResolverSpec` 8 |
| `Koan.Tests.Data.Core` | 1001/1001 passed |
| `Koan.Tests.AI.Unit` (covers `AiProviderFailure`) | 422/422 passed |
| `Koan.AI.Web.Tests`; AI connector tests OpenAI, Anthropic, Gemini (readers moved) | 29/29; 68 passed, 4 skipped; 58 passed, 3 skipped; 54 passed, 2 skipped (the skips are the live-provider specs, which need keys) |
| Whole projects InMemory, Json, Sqlite | 59/59, 45/45, 340/340 |
| Classifier unit specs Firebird, MySql, SQL Server (readers moved; the rest of those projects need Docker) | 4/4, 5/5, 5/5 |
| `Koan.Tenancy.Tests` `TenantUniqueIndexSpec` (reader moved) | 1/1 |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0 |

**Deviations from the card.**

1. *`DataFailurePolicy` does not consume a `FailureMap` yet.* The data classifiers stay (the brief: their logic
   moves with the family rebuild), and they state per exception what a kind cannot: Mongo's bulk duplicate is
   `CommitOutcome.Unknown` while a single one is `NotCommitted`. Turning them into maps would change behaviour.
   `DataFailure` already takes a `FailureMeaning`, so the rebuild builds it from the map's answer. *Ruling:* D7 owns
   the layer side (outcome, dispositions and the Problem word derived from the kind; register R8, R9); each
   family rebuild turns its own classifier into a map.
2. *`FailureMap` keys are an exception type and a native code*, as amended core 9 (`127596f21`) says, not native
   codes alone: `For<TException>(readCodes, codes)`, `For<TException>(meaning)` for a type that decides alone, and
   `Classify(Exception, out nativeCode)` walking inner exceptions. Codes that arrive without an exception (stream
   events, exit codes, statuses) keep the constructor and `Classify(string)` / `Classify(int)`.
3. *`DataFailureKind` keeps only what data adds:* `UniqueConflict` (over `Conflict`) and `CrossScope` (over
   `Forbidden`). Moved to core: `Unknown`, `Authentication` → `Unauthenticated`, `Authorization` → `Forbidden`,
   `Unavailable` → `Unreachable`, `Timeout`, `Conflict`, `MissingTarget` → `NotFound`. Deleted, no producer anywhere:
   `Configuration`, `PolicyDenied`, `InvalidShape`, `Constraint`, `Conversion`, `Cancelled`. `CrossScope` has no
   producer until `CrossScopeWriteException` (data spec, D phase). `DataFailureCorrections` is keyed by
   `(AdapterFailureKind, DataFailureKind?)`.
4. *`AiProviderFailureKind` is deleted:* AI adds no kind today (a refused answer comes with the AI rebuild).
   `Upstream` became `Unknown`. `AiProviderException` keeps `HttpRequestException` as its base; rebasing on
   `AdapterFailureException` belongs to C3 or the AI rebuild, where `AdapterHttp` throws.
5. *AI's classification reads two `FailureMap`s* (`AiResilienceConstants.Failures.VendorCodes` and `.Statuses`),
   replacing four code arrays and a status switch; same precedence, same results. It is the map's first production
   reader.
6. *`UniqueValueConflicts` matches `DataKind == UniqueConflict`* instead of the code string `"unique-value"`. The
   code stays: it is also the public Problem word.
7. *SQL Server's deadlock keeps `Conflict`* (same behaviour, new name). Core says `Transient`; see below.
8. *New type not named by the spec:* `FailureMeaning` (the map's answer: core kind plus family kind). Without it the
   map could not yield a data kind and still give every reader a core kind.
9. *The sweep* touched 39 existing code files (18 production, 21 tests) and deleted one, at the brief's limit of about 40, plus 6
   documentation pages.

**Renames.** `AiProviderFailureKind.*` → `AdapterFailureKind.*` (`Upstream` → `Unknown`); `DataFailureKind` values
as in deviation 3; `AiResilienceConstants.VendorCodes` → `AiResilienceConstants.Failures`.
**Types deleted.** `Koan.AI.Resilience.AiProviderFailureKind`.
**Bridge users remaining.** Legacy repository path: not yet created. `IDescribesCapabilities`: unchanged by this task.
**Adapter lines.** Seven data classifiers: one kind name each (SQL Server two lines and a using); net zero. Gemini:
one kind name and a using. No adapter adopts `Secret` or `CredentialResolver` (C8).

**Consolidation seen.**

- `src/Koan.AI/Resilience/AiSecretRedactor.cs:12` and `src/Koan.Core/Redaction.cs:16`: two redactors with their own
  key lists. Seam: core's `Redactor` (C3).
- `src/Connectors/AI/OpenAI/Infrastructure/OpenAiWireDialect.cs:147`, `OpenAiModule.cs:94` and
  `OpenAiAdapterContributor.cs:129`: one connector finds its key three ways, two with a raw environment read. Seam:
  `CredentialResolver` (C8).
- `DuckDbFailureClassifier.cs:19`, `FirebirdFailureClassifier.cs:35`, `MongoFailureClassifier.cs:26`,
  `MySqlFailureClassifier.cs:30`, `SqlServerFailureClassifier.cs:82`, `SqliteFailureClassifier.cs:17`,
  `PostgresFailureClassifier.cs:18`: each restates the unique-conflict code with `NotCommitted`, `Never`, `Never`, and
  each sets `FailureCode`. Seam: data's layer derives commit outcome and dispositions from the kind (deviation 1).
- `UniqueValueConflictException.cs:16` (`FailureCode`) is set by the seven classifiers above and read as a Problem word by
  `CommandExtensions.cs:83`, `EntityEndpointService.cs:2106` and `McpRpcHandler.cs:252`. Seam: the word follows from
  `DataFailureKind.UniqueConflict` in one place.
- `AiTransientRetryHandler.cs:120` restates 429, 503 and 529 beside `AiResilienceConstants.Failures.Statuses`. Seam:
  `AdapterHttp`'s retry reads the kind (C3).
- Fixed-time comparison is written by hand in `OAuthProtocolEndpoints.cs:554` (with its own length guard) for a
  client secret. Seam: `Secret` (auth rebuild).

**Seen, not done.**

- SQL Server error 1205 (deadlock victim) is `Conflict`; core 5.8 calls it `Transient`. With the relational rebuild.
- `Koan.Core.Configuration.Normalize` turns `_` into `:` in a key with no colon, so `FromEnvironment("OPENAI_API_KEY")`
  also accepts `OPENAI__API__KEY` and the configuration key `OPENAI:API:KEY`. Harmless, but wider than the name.
- CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13`.

### C3 · `AdapterHttp` — Done

**Commit:** the child of `ca894ee68`. **Reviewed:** consultant, 2026-12-02; three changes asked and made (the
failed-body read under the deadline, one transient predicate, one public status meaning). **Lead:** Opus session, 2026-12-02, in the main
checkout.

**Explore summary.** Task: one HTTP client an adapter is handed, already bound to its route, credential, timeouts and
redaction, with retry decided per call by a scope and the failure's kind, and one redactor (core 5.5, 5.6, the Retry
mandate in 3, the table in 9, decision 3 in 12). Intent and expression: an adapter declares an `HttpProfile`, the
module calls `AdapterHttp.Create(profile, route, secret, time)`, and each call is
`http.Send(request, RetryScope.Safe, ct: ct)` or `http.Send(method, path, value, typeInfo)`. Guarantee: a timeout on
every call; a retry only for a `Safe` call with a replayable body whose failure kind is transient; a stream never
resent after its headers; a failed answer reaches the family as at most 8 KiB with every secret the call carried
removed; the credential only reaches the bound route's origin. Corrections: a profile without a finite timeout, an
attempt count outside 1 to 10, or a credential with no header to carry it is refused at `Create`. Code read:
`AiHttpClientFactory`, `AiTransientRetryHandler`, `AiRetryAfter`, `AiSecretRedactor`, `AiProviderFailure`,
`AiProviderException`, `AiResilienceConstants`, `AiRetryOptions`, `Koan.Core.Redaction` and its 25 readers, the
four adapters and their modules, `AtprotoHttp` (the private-address guard), `FailureMap`, `BoundedMemo`. Owners:
`Koan.Core.Http` (new folder) and `Koan.Core.Redactor`. Disposition: four AI types deleted, two rebuilt on core
(`AiProviderFailure`, `AiProviderException`), `Redaction` renamed and widened.

**Public surface.** `Koan.Core.Http`: `AdapterHttp` (`Create(HttpProfile, Uri route, Secret?, TimeProvider)`,
`Handler(HttpProfile, TimeProvider)`, `At(Uri)`, `Send(HttpRequestMessage, RetryScope?, stream, neverCapture, ct)`,
`Send<T>(HttpMethod, path, T, JsonTypeInfo<T>, RetryScope?, stream, neverCapture, ct)`, `Route`, `Profile`,
`HasCredential`, `Dispose`, and the static `MeaningOf(HttpStatusCode)`: what a status means when a map does not
say); `HttpProfile` (`Timeout` required, `MaxAttempts` 3, `BaseDelay` 1 s, `MaxDelay` 30 s,
`CredentialHeader`, `CredentialScheme`, `SecretHeaders`, `SecretQueryKeys`, `Failures`, `ReadCodes`, `Fail`,
`UserDirected`); `RetryScope` (`Safe`, `Never`); `HttpFailure` (`Meaning`, `Kind`, `Status`, `NativeCode`,
`RetrySafe`, `RetryAfter`, `Attempts`, `Capture`). `Koan.Core.Failures`: `AdapterFailureKinds.IsTransient(this
AdapterFailureKind)`, the one answer to which kinds waiting can clear. `Koan.Core`: `Redactor` (`DeIdentify` as before, `Redact(text,
knownSecrets, maxLength)`, `CaptureLimit` 8192, `Replacement`). `Koan.AI.Resilience`: `AiProviderFailure.Profile(provider,
setupHint, retry, timeout)`, `AiProviderFailure.Create(HttpFailure, provider, setupHint)`,
`AiRetryOptions.Resolve(IServiceProvider)`; `AiProviderException` now derives from `AdapterFailureException`.
Connectors: each adapter's constructor takes an `AdapterHttp`; `AnthropicAdapter.CreateHttp`, `GeminiAdapter.CreateHttp`,
`OpenAiAdapter.CreateHttp`, `GlmAdapter.CreateHttp` are internal.

**How the parts sit.** One `Pipeline` (a `DelegatingHandler`) over the sockets handler does retry, the deadline and
the attempt count; `AdapterHttp` attaches the credential, resolves a relative path against the route, classifies a
failure and builds the family's exception through `HttpProfile.Fail`. `At(route)` shares the binding (profile,
credential, clock, client) and holds nothing per route, so no `BoundedMemo` was needed and C4's route holder has
nothing to replace (ruling 3). Classification is profile codes read from the body, then the status through the
profile's map, then core's status meanings (`AdapterHttp.MeaningOf`; a 5xx with none is `Transient`); retry reads only
whether the resulting kind `IsTransient()` (`Unreachable`, `Timeout`, `RateLimited`, `Overloaded`, `Transient`),
closing R10. One deadline bounds the whole call: the send, every retry wait, and the read of a failed body, so a
failed stream whose body stalls surfaces as `Timeout`. The adapter never holds the route
and the revealed key together: the key is revealed only inside `AttachCredential`, per request.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0; 1 warning, CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13` (not new) |
| `Koan.Core.Tests` (whole project) | 462/462 passed; 34 new: `RetryScopeSpec` 11, `AdapterHttpSpec` 15 (one for the failed-body deadline), `RedactorSpec` 8 more |
| `Koan.Tests.AI.Unit` | 404/404 passed (was 422: `AiTransientRetryHandlerSpec` deleted, its generic cases now in `RetryScopeSpec`; `AiProviderFailureSpec` and `AiRetryClassificationSpec` drive a real `AdapterHttp`; stream status cases now pin `Transient`, `Unreachable`, `Timeout`) |
| `Koan.AI.Web.Tests` | 29/29 passed |
| AI connector tests Anthropic, Gemini, OpenAI | 58 passed, 3 skipped; 54 passed, 2 skipped; 68 passed, 4 skipped (the skips are the live-provider specs, which need keys) |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0 |

**Deviations from the card.**

1. *The sweep is larger than the ruling's count.* The ruling (consultant, 2026-12-02: "proceed with (a), all ~51
   files in one task", the 25 `DeIdentify` readers strictly renamed, the `AiProviderException` rebase approved, one
   shared handler with `At(route)`) estimated about 51 files. The task touched 68 existing code files (5 deleted,
   26 production rewrites or renames beyond the 25 readers counted below, the rest tests), added 9 (5 core types, 3
   core spec files, 1 AI test helper), and changed 11 documentation pages. The excess is test code: the connector
   suites build their adapters in 12 support and spec files, and the AI unit suite in 3 more, which the estimate did
   not count. The 25 `Redaction.DeIdentify` changes are the rename alone; no reader needed more.
2. *Behaviour changes in the four AI adapters,* all following from deciding on the kind: a connection failure, 408,
   500, 502 and 504 are now retried for `Safe` calls (before: 429, 503 and 529 only); an overload status whose body
   carries a final vendor code (`insufficient_quota` on 503) is no longer retried; a connection failure or the timeout
   surfaces as `AiProviderException` with kind `Unreachable` or `Timeout` instead of a raw `HttpRequestException` or
   `TaskCanceledException`; a 500 is `Transient` and a 502 `Unreachable` (before: `Unknown`);
   `AiProviderException.IsTransient` covers the five retried kinds (before: `RateLimited` and `Overloaded`); a status
   inside a stream error event that the AI map does not list now means what `AdapterHttp.MeaningOf` says (500
   `Transient`, 502 `Unreachable`, 408 `Timeout`; before: `Unknown`), so the same status has one kind from either
   path (consultant review); the key
   is resolved once when the client is bound instead of per request; the credential is sent only to the configured
   base's origin, so the OpenAI image download (another origin) carries none and is sent `neverCapture`.
3. *`AiProviderException` derives from `AdapterFailureException`,* no longer `HttpRequestException`, and keeps
   `StatusCode` as its own property; four assertions changed (ruling 2). `Kind` and `RetryAfter` are inherited.
4. *The four adapters still serialize their payloads themselves* (anonymous types and dictionaries through their own
   `WireJsonOptions`) and send `StringContent`. `Send<T>` with `JsonTypeInfo<T>` exists, is NativeAOT-clean and is
   proved by `RetryScopeSpec`, but has no production reader yet: moving the wire types to source-generated contexts
   is the AI rebuild's, outside "only what the four moved adapters need".
5. *`UserDirected` has no production reader.* Atproto keeps its own copy (not moved, per the brief); the guard is
   proved by `AdapterHttpSpec` against loopback, private, link-local and IPv6 loopback addresses.
6. *Test seam:* `AdapterHttp.Create(..., HttpMessageHandler transport)` is internal, opened to `Koan.Core.Tests` and,
   with a new `InternalsVisibleTo`, to `Koan.Tests.AI.Unit` (the AI retry classification specs and the connector
   specs there). The connector test projects drive a real socket server and need no seam. `Koan.AI.Web.Tests` builds
   its `HttpFailure` by hand through the public API.
7. *Leak fixed on the way:* the pipeline did not dispose a 429 whose body read was cancelled; it now does (found by
   the ported `AiRetryClassificationSpec`).
8. *New types not named by the spec:* `HttpFailure` (what the family's factory receives: kind, status, code,
   attempts, wait, redacted capture) and `AdapterFailureKinds` (the one `IsTransient` predicate, consultant review). New member: `AiRetryOptions.Resolve`, replacing
   `AiHttpClientFactory.ResolveRetryOptions`.

**Renames.** `Koan.Core.Redaction` → `Koan.Core.Redactor`; `RedactionSpec` → `RedactorSpec`;
`AiTransientRetryClassificationSpec` → `AiRetryClassificationSpec`; `AiResilienceConstants.Failures.VendorCodes` and
`.Statuses` → one `AiResilienceConstants.Failures.Map`; `OpenAiAdapter.AttachHeaders` → `AttachAccountHeaders`,
`AnthropicAdapter.AttachHeaders` → `AttachVersion`, `GeminiAdapter.AttachApiKey` → `RequireApiKey`.
**Types deleted.** `AiHttpClientFactory`, `AiTransientRetryHandler`, `AiRetryAfter`, `AiSecretRedactor`; the spec
`AiTransientRetryHandlerSpec` (its generic cases are now `RetryScopeSpec`). Removed members:
`AiProviderFailure.EnsureSuccess`, `AiProviderFailure.Create(HttpResponseMessage, ...)` (both overloads).
**Bridge users remaining.** Unchanged by this task.
**Adapter lines.** The four adapters lose their client construction, per-endpoint client cache, key attachment and
`EnsureSuccess` calls; each gains a `CreateHttp` and a private `Send` that logs and rethrows.

**Consolidation seen.**

- `src/Connectors/Web/Auth/Atproto/Protocol/AtprotoHttp.cs:26` (`NonPublicV4`, `NonPublicV6`, the
  `ConnectCallback` at `:38`) is the same user-directed guard as `AdapterHttp`. Seam: `HttpProfile.UserDirected`
  (auth rebuild).
- Five vector clients restate a transient status list with their own retry loop: `ChromaClient.cs:94`,
  `MilvusClient.cs:86`, `QdrantClient.cs:88`, `WeaviateClient.cs:94`, `SearchEngineClient.cs:132`. Seam:
  `AdapterHttp` (vector rebuild).
- `sp.GetService<TimeProvider>() ?? TimeProvider.System` is written in 7 places in `src`, 4 of them the AI modules
  (`AnthropicAiModule.cs:32`, `GeminiAiModule.cs:31`, `OpenAiModule.cs:35`, `:46`). Seam: core registers the host
  clock once (C5).
- Each AI adapter carries its own `WireJsonOptions` (`AnthropicAdapter.cs:23`, `GeminiAdapter.cs:29`,
  `OpenAiAdapter.cs:35`) and serializes by reflection. Seam: source-generated wire contexts through `Send<T>` (AI
  rebuild).

**Seen, not done.**

- The OpenAI image download goes to an address the provider returns: a candidate for `UserDirected` (with the AI
  rebuild).
- Gemini reports its wait in the body (`RetryInfo.retryDelay`); the retry reads only `Retry-After`, so it backs off
  instead. The final exception carries the body's delay. A profile hook for a body wait would close it.
