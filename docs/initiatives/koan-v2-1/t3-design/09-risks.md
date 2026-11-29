---
type: GUIDE
domain: framework
title: "T3 implementation contract 09 - risk register"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a and T3b under accepted DATA-0183; not implemented
---

# 09 - Risk register

Ranked by likelihood x damage. Each risk names the package that mitigates it ([08](08-work-packages.md)).

## R1. A `Plan()` site is missed, so a Columns entity throws the "Koan defect" invariant

32 sites across seven base files and six adapters. **T3a-3** migrates 21, deletes `:280`, guards `Analytics.cs:30`.
**T3a-4** migrates nine, makes Npgsql `Ddl()` static, and pastes the final `git grep -n "Plan()"`. **Gatekeeper**:
`SqliteColumnsFirstVerbSpec` with one migrated site reverted.

## R2. Behaviour that changes for existing applications

| Change | Who sees it | Mitigation |
|---|---|---|
| F11: a convention entity on a foreign table is refused instead of silently altered | apps that relied on the silent `ALTER ADD Json` (none found in the tree) | corrective text names both fixes; DATA-0183 records it as deliberate (T3a-3) |
| Q1: a `[Column]` scalar's projected column takes the declared name | MySQL and SQL Server Document tables built by an earlier Koan | the old projection is left in place, the new one added under the same consent; Strict refuses; container-lane `*ProjectedColumnNameSpec` (T3a-3, T3a-4) |
| `ReadOnlyAttribute` is deleted | external code referencing it (none in the tree; ApiCompat is off) | DATA-0183 Q7; the gatekeeper's product-surface regeneration shows the removal |
| Outbox or durable jobs with `Access=ReadOnly` now fail at startup (trap 2) | read-only reporting hosts on a held-transaction adapter with the outbox in `Auto` | F0c/F0d name `Koan:Data:Outbox:Mode=Disabled` or `Access=ReadWrite`; recipe and `named-sources.md` say so (T3a-2, T3a-5) |
| SQLite `INTEGER PRIMARY KEY` without `AUTOINCREMENT` is store-generated (trap 5) | a Columns entity whose application supplies rowid values | `Save` of a non-default absent id refuses W2 instead of inserting; `WITHOUT ROWID` is excluded; an explicit map restores application keys (T3a-4) |

Document and explicit-map paths are otherwise unchanged: `BoundPlan` returns `Plan()`, `Parameter`/`Filter()` keep their
expressions, the orchestrator calls `Describe`, and no fact is recorded for the default policy (T3a-3).

## R3. `DescribeCatalog` misreports a column on one of six stores

Wrong family, default or generation gives false refusals or a wrong codec. SQLite and DuckDb are proven by raw read-back;
the four server overrides are unclaimed until their lanes run. Conservative defaults: an unknown `HasDefault` never fences,
an Unknown family refuses enums, `ColumnMatches` never sees the family (T3a-4, T3a-3).

## R4. Driver binding facts unverified for some (driver x family) pairs

DuckDB.NET `DateTimeOffset` to `TIMESTAMPTZ`; Npgsql jsonb to json; `Microsoft.Data.SqlClient` legacy `datetime` at 1/300 s;
FirebirdSql temporals; MySqlConnector Guid text; the Microsoft.Data.Sqlite Guid text form (upper "D") the EF Core seed relies
on. `DuckDbColumnsNativeTypesSpec` settles the DuckDb row before any claim; container specs list each fact (T3a-4).

## R5. Silent wrong answers over text-encoded values

Refuse filters and aggregates the store cannot honour, decline sorts (honest receipts), never push nested JSON scalars, limit
collection operators to string/number/bool/Guid elements. **Accepted and recorded:** Guid-text equality in the driver form
(`guid-text-form`), and the Guid primary key ordering and seeking in store order (`guid-key-store-order`, trap 6): a page or
stream is consistent within the store, but a user `OrderBy(Id)` on such a key answers in text order, not `Guid.CompareTo`
order. The caveat is in the binding fact and the report (T3a-3).

## R6. Cutover verifies green while data is lost or wrongly decoded

`columns-unmapped` blocks unless acknowledged; `columns-binding` blocks a refusing source; acknowledgements are on the plan
and receipt; `ColumnsSourceCutoverSpec` asserts against seed literals and a byte-identical legacy file (T3a-5).

## R7. No-compile hazards

| Package | Hazard and mitigation |
|---|---|
| T3a-1 | DIMs need bodies; init properties only on positional types; one public type per file (seven report files) |
| T3a-2 | the pipeline's new constructor parameters are trailing and named at the one production call site (`DataService.cs:144-157`) and are optional, so the test call sites (`ConditionalPublicationSemanticsSpec.cs`, `EntityExecutionSemanticsSpec.cs`) still compile |
| T3a-3 | partial headers omit constraints; the translator overload chains to the verified public constructor (`:71-77`); `(T)await BoundPlan(ct).ConfigureAwait(false)`; codecs' `LogicalType` exact; `IsScalarValue` verbatim |
| T3a-5 | `ActionDescriptor` is `Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor`; `HeaderNames.Allow` from `Microsoft.Net.Http.Headers` |
| T3b-1 | `static abstract` members live on an interface; `RowConverterAttribute<TConverter>` reads them through its constraint; generic attributes need C# 11 (the repo uses `latestMajor`, `Directory.Build.props:56`) |
| All | no `MetadataToken` or `dynamic` (`aot-lint` leg F, whose only two rules these are, `scripts/aot-lint.ps1:56-62`); no `MakeGenericType`, new `Expression.Compile` or reflection emit, checked by review because no lint sees them (`git grep "\.Compile()" -- 'src/*.cs'` has 42 hits today, so the lint cannot simply be extended); `_generatedSetter` alone is held by `RelationalEntityPlanAotSourceSpec`; ApiCompat is off, so reviewers check additivity by eye against 02 |

## R8. Framework-entity shielding is only as complete as the marks

A future framework Entity without `[FrameworkEntity]` would be captured by a source-level `Layout=Columns` or `ReadOnly`.
`FrameworkEntityInventorySpec` scans `src/` and fails on an unmarked concrete Entity (T3a-2). A source-level `Layout=Columns`
still captures every **application** entity on that source; B1's text names the cause, and the recipe recommends the attribute
plus `StorageLifecycle=External` for adoption and the source key for dedicated legacy sources and cutover targets (T3a-5).

## R9. Read-only resolution cost and staleness

`EntityStoragePolicies.For` resolves the pure route decision (`AdapterResolver.ResolveDecisionForEntity`, the call
`GetRepository` already makes per operation) plus `Resolve` on each 405 check, each `client.mjs` build and each MCP listing.
It never constructs a repository, so none of those surfaces activates an Entity's route or adds its source to
`/health/ready` (`StoragePolicyActivationSpec`, `ReadOnlyHttpSpec`; T3a-2, T3a-5). A family variant reads its root's policy.
The `client.mjs` cache key includes the read-only fingerprint. **UNVERIFIED:** whether
`Microsoft.AspNetCore.OpenApi` caches the generated document; if it does, a policy changed by a cutover appears in OpenAPI
after a restart. `Koan.Web.OpenApi.Tests` records which (T3a-5).

## R10. Writes that do not go through an inherited endpoint

A custom controller action or an MCP domain verb that saves a read-only Entity is refused by the data chokepoint
(`StorageReadOnlyException`, an `InvalidOperationException`), not by the 405 filter, so its HTTP status is whatever that action
maps the exception to. A deferred delete inside `EntityContext.Transaction` is cascade-checked when it executes at Commit.
Recorded in the recipe (T3a-5).

## R11. `Allow: GET, HEAD` on templates that serve no GET

`/bulk`, `/all` and `/{id}/{verb}` answer 405 with `Allow: GET, HEAD` as ruled (trap 4), although no GET is mapped on those
templates and RFC 9110 defines `Allow` as the methods the target resource supports. Applied exactly; flagged for the
Principal. `Problem.Kind` (`Problem.cs:18-25`) has no 405 arm, so the kind is `failed`; clients branch on the word
`koan.data.storage.read-only-refused`.

## R12. A decode error carries a row value (T3b)

Owner decision 9 asks the read failure to name row, column and value. Koan.Web copies an `InvalidOperationException`'s
message into a 400 Problem (`EntityEndpointService.cs:476-478`) and Koan.Mcp logs the exception and returns its message
(`EndpointToolExecutor.cs:177-185`, `:966-971`), and no T3b package owns either. So the value is kept out of every message:
`StoredValueException.Message` names the row key and column, the value (truncated to 64 characters, control characters
escaped) lives only in `StoredValue`, `ToString()` is not overridden, the 03b N wrap drops the inner chain, and T3a's codec
messages carry no value. Problems, MCP results, facts and logs can then carry the row key and column but never the value
(`SqliteStoredEncodingsSpec`, `StoredValueRedactionHttpSpec`, `StoredValueRedactionMcpSpec`; T3b-1, T3b-2, T3b-3).
**Residual:** a `pass` binding whose value fails the existing Core `IConvertible` fallback (also the Document path today)
can still carry a .NET `FormatException` that quotes its input as an inner exception, which a log of the exception records;
and the Web mapping answers a decode failure as a 400 rather than a server error. Both predate DATA-0183 and are recorded
for the orchestrator.

## R13. Non-inheritance of `Layout` and `ReadOnly` surprises a derived Entity

An Entity root deriving from an abstract `[Storage(Name = "LEGACY", Layout = Columns)]` base inherits `Name` (read inherited
today) but not `Layout`, so it lands on the legacy table as Document and F11 refuses it loudly. The S1 text names the
attribute to redeclare (T3a-3). A type deriving from a **concrete** Entity is a family variant (`EntityRootDescriptor`
picks the highest concrete type as root): it shares the root's table and pipeline, so it takes the root's policy, and a
`Layout`/`ReadOnly` declared on it is refused at startup (F0e) rather than silently split between surfaces (T3a-2).

## Also tracked

| Risk | Handling |
|---|---|
| A repository-cache eviction costs one catalog read | Acceptable |
| A catalog change after bind surfaces as a loud SQL error until restart | Stated; a re-bind on readiness invalidation is deferred |
| `[Classified]` on a Columns column writes ciphertext other applications read | Caveat `classified-foreign-readers`; no store-side comparison (trap 7); Cutover still blocks `stored-transform` |
| SQLite `json_each` over a bare TEXT column is unproven for this shape | `SqliteColumnsFilterConvergenceSpec` is the proof; a failure is a T3a-3 translator fix |
| A Managed legacy source receives the DATA-0148 marker table | Documented; the recipe mandates External |
| T3a's B22/B24 corrections cannot name `[Stored]` yet | T3b-2 appends the `[Stored(Epoch)]` and `[Stored(Zone)]` options |
| The row converter allocates a dictionary per row | Accepted by ruling Q5 |
