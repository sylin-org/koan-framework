# Older-code fingerprints

Use these only to find migration seams. Confirm the application's source version and prove the current replacement before changing anything.

| Fingerprint | Investigate | Do not assume |
|---|---|---|
| Dependency ID beginning `Koan.` | Current dependency identity | Namespace and dependency names changed together |
| `: Entity<T>`, `: MediaEntity<T>`, `: StorageEntity<T>`, `: CanonEntity<T>` CRTP | `: Entity` (or `: Entity<TKey>` for non-string keys), `: MediaEntity`, `: StorageEntity`, `: CanonEntity` | Key type `TKey` is still generic on `Entity<TKey>` |
| `[Embedding(...)]` | `[Embed("...")]` (positional template alias; `[Embedding]` remains as base class for full property syntax) | Vector dimensions and `Model`/`Version` contracts stay identical |
| `[McpEntity(...)]` | `[Mcp("...")]` (also valid on domain-verb `Entity` instance methods and `AiPlaybook`/`AiAgent`) | `[Mcp]` defaults `Exposure = McpExposureMode.Tools` |
| `Client.Chat` / `Client.Stream` / `Client.Embed` | `Ai.Chat` / `Ai.Stream` / `Ai.Embed` (plus `Ai.Understand<T>`, `Verify`, `AiImage`, `AiAgent` + `InSession`, `AiPlaybook`) | `Ai.Embed(..., EmbedOptions)` replaces `AiOptions` for embed overrides |
| `EntityReadController<T, K>` / `EntityController<T, K>` | `EntityReadController<T>` / `EntityController<T>` | Key type is resolved from the Entity's `EntityDescriptor`; drop `K` |
| `Identity.Current` (`Koan.Security.Trust`) or `Analytics.For<T>` | `WorkloadIdentity.Current` / `Analytics.Of<T>` | Check ambient request/principal bindings at call sites |
| `DataQueryOptions` | Current query contract and member semantics | Members map by name |
| `AddKoanMcp()` or manual MCP endpoint mapping | Current MCP composition and any custom extension | Every manual call is obsolete |
| `AddKoanWeb()` | Current Web composition and real option/policy setup | The whole call can be deleted |
| `QueryCaps` | Current capability API | A mechanical rename exists |
| `IPayloadTransformer` | Current public transformation extension | An internal type is a supported replacement |
| `McpToolSchema` or `IMcpTool` | Current tool/resource contract | Generated and custom tools migrate identically |
| `[VectorField]` | Current embedding/vector expression | Provider or stored vectors may change implicitly |
| An exception filter or middleware mapping `EntityLifecycleCancelledException` or `Refusal` to an answer | WEB-0086: an entity write answers both as a Problem whose `word` is the cancellation's code or the refusal's word, so the filter no longer sees them there and a client reading `code` reads `word` | The filter can go: the application's own actions still throw to it |
| `[Lexical]` / `Entity.Lexical.*` / `Data.Lexical*` | `[Searchable]` (`Weight`, `CaseSensitive`, `Language`), `Entity.Search(...)` / `Entity.SearchScored(...)` / `Entity.Where(...).Search(...)`, and `TEntity.SearchIndex.Status()` / `Rebuild()` (DATA-0174 / DATA-0175 / DATA-0179) | Progressive 3-tier `hybrid` / `native-fts` (SQLite `FTS5`, PostgreSQL `tsvector`, MySQL `FULLTEXT`, MongoDB `` `$text` ``) / `portable-filter` (`SearchQueryParser` + BM25 + `<mark>` snippets across all 14 adapters) replaces store-gated `.Lexical` and never blocks writes |
| `Sylin.Koan.Data.Hygiene` package reference | Built directly into `Sylin.Koan.Data.Core` via `HygieneWriteStamp` (DATA-0173); `[Trim]`, `[Lowercase]`, `[Uppercase]` remain in `Koan.Data.Abstractions.Annotations` | Normalization now runs in place on the entity before validation (`[Trim, Required]` rejects `"   "`) and encryption, keeping L2 cache & cutover active |
| `EntityModerationController<T>` / `ModerationPolicy` | `Lifecycle.States(...)` state machines on the Entity paired with `EntityController<T>` (auto-projecting `POST {id}/{verb}` and MCP `{entity}_{verb}` tools, DATA-0178) | Partition-backed moderation controllers were retired; `EntityAuditController<T>` remains in `Sylin.Koan.Web.Extensions` |
| `[Parent(typeof(T))]` | `[Parent<T>(OnDelete = DeleteBehavior....)]` (`None`, `Restrict` `409`, `Cascade`, `SetNull` with `KOAN015` nullable check) | Cross-`TKey` edges work, but `DeleteBehavior.SetNull` requires a nullable property |
| `[Index(Ttl = true)]` | `[Ttl, ExpiresAfter("24h")]` declarative expiry attribute (alongside `DataCaps.Retention.TtlIndex`) | Stores without `DataCaps.Retention.TtlIndex` do not auto-expire rows natively |
| Strict `EntityContext.Hold(...)` / `ICommand<TResult>` failing on non-held stores | `EntityContext.Atomic(...)`, `IPortableCommand<TResult>` / `[PortableCommand]`, and `[Command("POST /api/...")]` with `Idempotency-Key` | `Atomic` / `IPortableCommand` hold natively when `IHeldTransactionProvider` is present and fall back to coordinated deferred transactions elsewhere |
| Manual `AfterRemove` blob or derivation cleanup | `BlobRef` / `MediaRef` value-object properties (plus `StorageEntity` / `MediaEntity` automatic post-commit `StorageBlobGcContributor` & `MediaDerivationGcContributor`) | Soft-deleted rows intentionally retain blobs until permanent removal |
| `[Classified]` / `[JsonIgnore]` workarounds for write-only REST secrets or internal queryable fields | `[Secret]` (`WirePolicy.WriteOnly`, encrypted at rest, never echoed or queried on REST or AI) and `[Privileged]` (plaintext, SQL-indexable/aggregatable, stripped from MCP/SSE/AI/Vector/Canon, SEC-0041) | `[Privileged]` without `[Classified]` is plaintext at rest; `[AllowClassifiedAi]` cannot override `[Secret]` (`KOAN012`) |
| Custom `WebApplicationFactory<Program>` / manual `TestServer` boilerplate | `KoanWebTestHost.Start()` (`TestServer`, `.AsUser(...)`, `host.Time` `FakeTimeProvider` + `AdvanceTime(...)`) | Always isolate async flow scope via `await using var web = await KoanWebTestHost.Start();` |
| `Jint` Code Mode (`koan_code_validate` / `koan_code_execute`) | Retired; expose explicit `[Mcp]` Entities, domain-verb methods, `Lifecycle.States` `{entity}_{verb}`, `[Command]`, and `AiPlaybook` / `AiAgent` tools instead | Do not re-enable `koan_code_*` execution tools |
| Hand-written fetch wrappers or `HttpClient` CRUD clients | Zero-build live client `GET /_koan/client.mjs` & `/_koan/client.d.ts` (`createKoanClient`, `koan`, `live()`, auto `ETag`/`If-Match`, `Idempotency-Key`) and C# `KoanEntityClient<TEntity>` (`AddKoanEntityClient<TEntity>`) (WEB-0094) | `/_koan/client.mjs` is Development-by-default (`Koan:Web:ExposeTypedClient`); verify auth/CORS policy before opting in outside Development |
| Custom column-rename SQL migration scripts or reflection `Select` materialization | `[RenamedFrom("OldName")]` (`KOAN016`, `TEntity.Schema.Backfill`), `EntityScope<T>.Select(...)` (`EntityProjectionScope`), and inline scalar aggregates (`.Exists()`, `.Sum()`, `.Avg()`, `.Min()`, `.Max()`) | `Select` still refuses `[Secret]` and enforces `FieldAccess`; verify `koan.data.schema.*` facts after backfill |

Do not flag a token merely because it is old in another application. Current Koan may still use `SaveAsync`, `Count.Exact()`, `Count.Fast()`, `AllStream()`, `QueryStream()`, `EntityLifecycleBuilder`, lifecycle context `Entity`, `CapabilitySet.Has(DataCaps...)`, and `Koan.*` namespaces.

Never rename a configuration key from memory. Verify current binding, aliases, precedence, secret handling, and failure behavior. Preserve environment-specific values and never print secrets.
