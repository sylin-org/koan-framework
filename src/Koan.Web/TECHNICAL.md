---
uid: reference.modules.Koan.web
title: Koan.Web - Technical Reference
description: Contracts, configuration, and architecture for Koan’s ASP.NET Core integration.
packages: [Sylin.Koan.Web]
source: src/Koan.Web/
last_updated: 2026-12-02
---

## What the reference composes

Koan Web is controller-first: attribute-routed MVC controllers and ordinary action results, with
`EntityController<TEntity, TKey>` supplying the governed Entity CRUD and query surface.

`WebModule` registers unconditionally on reference. Health endpoints and the well-known facts route
arrive with the package -- they are not an option to switch on -- and `AutoMapControllers` maps
controllers through the startup filter unless an application disables it. OpenAPI is separate: it
arrives by referencing `Sylin.Koan.Web.OpenApi`, not by toggling a setting here.

Failures stay ASP.NET Core failures. Invalid filters, sorts and paging answer `400`; a relationship
expansion no adapter can serve fails closed with `422`; a response past the safety cap answers `413`.

## Key types and surfaces

- `EntityController<TEntity, TKey>`
- Standard Newtonsoft input uses the operation resolver even for unrestricted typed bodies, sharing
  `KoanJsonContractResolver` array construction with Data. Custom unrestricted resolvers or formatter
  subclasses keep their original reader. Member gates remain in `FieldAccessContractResolver`; no persistence setter or
  Entity discriminator policy enters request binding. PUT prepares the same field admission/settings
  before materializing its route-authoritative body and then enters ordinary endpoint authorization.
- `IWebContextContributor` and `WebContext` for ordered, scoped request-context decisions
- `KoanWebPipeline`, `InProcessRequest` and `InProcessAnswer`: the host's whole pipeline answering one request in process, as the
  caller of the request in hand or as nobody, with one rule for the headers it carries (ARCH-0144)
- Transformers for payload shaping (see WEB-0035)
- `GET /.well-known/Koan/facts` projects `IKoanRuntimeFacts.Current` through `KoanFactJson`.
- `EntityWriteSurface` and `ReadOnlyStorageFilter` (global `IAsyncResourceFilter`) enforce read-only storage policies
  from `EntityStoragePolicies.For(entity)` without constructing a repository: inherited writes, bulk mutations, and
  projected state transitions answer `405` (`Allow: GET, HEAD`, word `koan.data.storage.read-only-refused`) after
  authorization filters (`401`/`403` keep precedence) and before body binding; `EntityEndpointService` suppresses `write`
  and `remove` from `Koan-Access` and `RowProjection`; `KoanClientSurfaceBuilder` omits mutation/transition helpers and
  keys its surface cache on `(ActionDescriptors.Version, readOnlyFingerprint)`.

## Configuration

- `KoanWebOptions` and `WebPipelineOptions` bind under `Koan:Web`; they shape the pipeline that already composed, rather than switching capabilities on
- `Koan:Web:ApplicationUrl` is the one canonical base URL (WEB-0078). `KoanWebBaseUrl` parses it once — lowercase
  scheme and host, port only when not the default, the path percent-encoded as `Configured` and decoded as
  `PathBase`, no trailing slash; a query, fragment, `%2F` or an unspecified listen address stops boot — and
  `KoanWebStartupFilter` applies it first: `UseForwardedHeaders` for `Koan:Web:TrustedProxies` (X-Forwarded-Proto,
  X-Forwarded-Host and X-Forwarded-For, walking back through the declared proxies to the first address nobody declared; blank entries declare nothing, and with no
  proxy or network left the middleware is not added, since ASP.NET believes every peer when it knows none), then the
  origin observation, then
  `UsePathBase` with the base URL's path and a guard that answers 404 outside it. That runs before the exception handler, security headers, static files, the health alias
  and every contributor stage, so nothing is served at the root. `KoanWebBaseUrl.Resolve(HttpContext)` is what
  Auth.Server (`Issuer` default), OpenGraph
  (`og:url`, `og:image`, canonical), the atproto connector (`ClientId` default), the dev token's audience and the
  Test IdP's issuer read; without a configured value it returns the request's scheme, host and path base, warns once
  in Staging, Test and CI, and refuses in Production with a correction (the host still boots; only the consumer that
  asked fails).
- WEB-0081: with the key unset, the application's `IApplicationUrlStore` (one DI singleton) holds the URL it accepted.
  `WebModule.Start` reads it inside `AppHost.PushScope`, before the host serves, after composition and after the data
  pillar has started (`[After(KoanDataCoreModule)]`, so a store over an `Entity<T>` row works). A stored value this
  host cannot use (it fails `TryParseAccepted` here, such as http loopback outside Development) is not held: the base
  URL behaves as if nothing were accepted, one warning names the store, the value and the reason when nothing is
  configured (none when a configured URL wins), the derived fact summary names it, and the store is never written; the
  next `Accept` replaces it. `KoanWebBaseUrl.Accept` validates with the same
  `TryParse`, refuses a path and any origin that is not https or, under `KoanEnv.Gate.DevelopmentOnly`, http on a
  loopback host (`Uri.IsLoopback`, the test the atproto client identity uses), then asks every `IApplicationUrlRule` in
  DI, resolved at first use because a rule may depend on what depends on the base URL; `WouldAccept` answers the same
  check without accepting. It saves through the store and then
  publishes the value (`Volatile`), one accept at a time; `Load` applies the same rule;
  `Resolve` answers configured, accepted, derived. `Current` is the configured-or-accepted value, `CanAccept` whether a
  store is registered, `DerivesFromRequests` whether Koan derives one from the request here. The base URL states the
  `koan.web.baseurl` fact again through `IKoanRuntimeFactRecorder` after the store is read and after every accept
  (`base-url-accepted`).
- WEB-0081: `KoanWebOrigins` (singleton) is the origins requests arrive on. The startup filter's middleware calls
  `Note(request)` after the forwarded headers: a request whose scheme and `Host` match the base URL in force (`Current`,
  split once per value) returns at once; any other has its origin normalised by `KoanWebBaseUrl.OriginOf` and recorded
  in a `ConcurrentDictionary` (count by `Interlocked`, last-seen by compare-and-swap); a new origin takes a lock, evicts
  the least often seen, the least recent among equals, beyond `Koan:Web:ObservedOriginLimit` (default 32, below 1 refuses the start) and raises
  `Appeared` outside the lock, each handler isolated and logged on failure. `Seen()` projects the record without the
  base URL in force, most recent first, enumerating the dictionary without a lock. `OriginAddressClass` comes from the
  host without a trailing root dot: `localhost` names, loopback, unspecified, private ranges, else public.
- WEB-0081 / ARCH-0128: `IApplicationUrlStore.DerivesUntilAccepted` (default false) is the request-derived
  `KoanMagic`'s own consent, read once when `KoanWebBaseUrl` is built: in Production the verdict is `AllowedByConsent`
  instead of `Refused`. `Resolve` answers `Current` before it derives, so the posture only acts while nothing is
  configured or accepted; the one-time warning names the store, the posture and the accept or key that ends it, and the
  derived fact summary says the derivation lasts until an accept.
- `Koan:Web:KeyRingDirectory` names the folder the Data Protection key ring persists in (WEB-0079). `KoanWebKeyRing`
  resolves it once against the content root and supplies two defaults the application's own configuration overrides:
  as the `IConfigureOptions<KeyManagementOptions>` hook it sets `FileSystemXmlRepository` over the folder only when no
  repository is configured yet, and as the registered `IApplicationDiscriminator` it answers the application name the
  folder remembers, which ASP.NET's `DataProtectionOptionsSetup` uses as `ApplicationDiscriminator` unless
  `SetApplicationName` replaces it (unset, it answers the host's own discriminator, so nothing changes). The name is
  settled once: the first start writes `Koan:Web:KeyRingApplicationName` or `ApplicationIdentitySnapshot.Code` into
  `koan-application-name.txt`, created with `FileMode.CreateNew` (exclusive on every platform) as one line ending in
  a newline, so instances starting together agree on exactly one name; every later start reads it back, sharing the
  file fully and retrying briefly while it is unreadable, empty or unterminated; a pin that differs refuses.
  `WebModule.Start` creates the folder (0700 on Unix), writes and removes a probe whose name is unique to the attempt,
  settles the name and protects one value with the provider in force, which loads Koan's ring when it is the one in
  force; any of those failing refuses the start naming the key. The `koan.web.keyring` fact and
  `KoanWebKeyRing.Directory`/`ApplicationName`/`IsPersisted` read the resolved `IDataProtectionProvider`,
  `KeyManagementOptions` and `DataProtectionOptions`: the configured repository counts only when the provider in force
  protects with a key it holds (the key id after ASP.NET's payload header), so an ephemeral or replaced provider is
  reported as the application's, with no key it uses in the folder. The fact also names the application's
  repository or name override and an existing folder whose mode is wider than owner-only.
- Auth cookies take the request's path base as their `Path` (the session cookie through the cookie builder's default,
  the correlation and nonce cookies through `RequestSchemeAdaptiveCookieBuilder`), so a host under `/app` issues
  cookies scoped to `/app`.
- Runtime facts are exposed automatically in Development. Set
  `Koan:Web:ExposeObservabilitySnapshot=true` for an intentional non-Development exposure.
- Avoid inline endpoints; keep routing in controllers
- `EnableStaticFiles` retains Koan's conventional static-file wiring, but middleware is skipped when
  ASP.NET exposes `NullFileProvider`; API-only applications therefore need no empty `wwwroot` folder.
- When `EnableSecureHeaders` is true and `IsProxiedApi` is false, the existing header middleware wraps
  default/static-file responses as well as controllers. Optional configured CSP and app-supplied header
  values retain the same behavior; static middleware cannot short-circuit header normalization.
- `RefuseCrossSiteWrites` (SEC-0039, default true) adds one middleware right after the security headers, before static
  files, routing and every endpoint, MCP's included: an unsafe request carrying a cookie whose `Sec-Fetch-Site` is not `same-origin` or
  `none`, or, with no `Sec-Fetch-Site`, whose `Origin` is not its own scheme and host (`null` included), answers 403
  with kind `gated`. A request with no cookie, or with neither header, passes. A tool call's own request keeps `Sec-Fetch-Site` and
  drops `Origin`, so it is judged as the call was.

## Usage guidance

- Implement controllers with attribute routing only
- For data access inside controllers, prefer first-class model statics:
  - `Item.FirstPage(...)`, `Item.Page(...)`, `Item.QueryStream(...)`

### Request context

- Register scoped `IWebContextContributor` implementations with standard DI. The Web module mounts one internal
  runner after authentication; applications do not add contributor middleware manually.
- Contributors run by `Order`. After each asynchronous contribution returns, the runner synchronously enters its
  pending principal/capability/filter scopes before invoking the next contributor. Later contributors can therefore
  depend on earlier validated identity or tenant context. All entered scopes wrap downstream execution and unwind in
  reverse order.
- `WebContext.Where<TEntity>(expression)` lowers through Data's normalized filter compiler and AND-composes with
  other predicates for that Entity type. One Web-owned `IReadFilterContributor` supplies the immutable current map
  to Data's canonical read fold; Data remains unaware of HTTP vocabulary.
- `Reject()` stops the request before endpoints with an existence-hiding response. A contributor must distinguish an
  inapplicable request from applicable-but-invalid evidence explicitly.
- Global Entity cache reads/writes are bypassed while a dynamic read predicate is active. Static model decoration is
  not required for cache safety.

### Watched lists in the generated client

- `KoanClientSurfaceBuilder` emits `api.watch = (params) => store` inside `createEntityClient(cfg)` when `cfg.canList`.
  `api.live` is unchanged; `watch` is the store-shaped sibling for UI frameworks.
- The store is closures over one state: `subscribe`, `getSnapshot`, `refresh`, `close`, plus `mutateOptimistic` only
  when `cfg.canWrite || cfg.canPatch || cfg.canDelete`. Read-only gating therefore removes it with the other mutation
  helpers, and `/_koan/client.d.ts` types the store as `KoanWatchStore<T>` or `KoanWritableWatchStore<T>`.
- A snapshot is `Object.freeze({ items, loading, error, connected })` with a shallow-frozen `items` array. The reference
  changes only when state changes, which is what React's `useSyncExternalStore` requires. `subscribe` calls the
  listener synchronously with the current snapshot (the Svelte store contract) and returns an idempotent unsubscribe.
- Activation is lazy and reference-counted. The first subscriber runs `refresh()` and, when `cfg.hasStream`,
  `cfg.streamRoute` and `globalThis.EventSource` are all present, opens the stream with the same URL and
  `withCredentials` rule as `live()`. `open` and `error` set `connected`; `upserted` and `deleted` merge by
  `String(id)` as `live()` does, each into a new frozen array. The last unsubscribe closes the stream.
- `mutateOptimistic(apply, action)` publishes `apply(items)`, awaits `action()`, restores the previous items and
  publishes the error on rejection, and otherwise runs `refresh()` when no stream is connected. A failed follow-up
  refresh is recorded in the snapshot's `error`; the action's result is still returned.
- `close()` is final: the stream closes, listeners drop, a later `subscribe` delivers the last snapshot once, and
  `refresh()` resolves the current items without a request.

## Edge cases and limits

- Large responses: prefer paging/streaming; set appropriate cache/timeout policies
- Auth/permissions: integrate with Koan.Web.Auth modules where needed
- Context predicates authorize reads only. Controller policies still own write decisions; raw storage and raw SQL do
  not pass through Entity read filters, and request predicates are not durable job context.

## Observability and security

- Integrate with logging/tracing; expose health endpoints when enabled
- Use transformers to control payload shapes and security concerns
- Runtime facts are redacted but still disclose module/decision names; retain an operational access
  boundary and do not cache the response.

## Design and composition

- Composes with Koan.Data modules via application model statics
- Keeps web concerns in controllers; avoids startup inline endpoints

### Startup ownership

- The generic-host binder owns the process-default `AppHost` binding for the host lifetime.
- `KoanWebStartupFilter` flow-scopes the Web application provider while Koan and downstream startup
  filters construct the pipeline. Startup contributors can therefore use ambient Entity operations
  without replacing a newer attached process owner.
- Exiting pipeline construction restores the prior ambient host. This ownership boundary does not
  change middleware, contributor, endpoint, or startup-filter ordering.
- `KoanWebPipeline` decorates ASP.NET's `IApplicationBuilderFactory`, so it holds the pipeline the host built, outside every
  middleware and startup filter, on a generic host and on `WebApplication` alike. `WebModule` registers it with
  `IHttpContextAccessor`, and wraps a global limiter so that a request it makes passes inside the outer request's permit; the
  startup filter leaves such a request out of the observed origins (ARCH-0144).

## Deployment and topology

- Library packaged for ASP.NET Core apps; no standalone runtime

## Performance guidance

- Favor pagination and projection to reduce payload size

## Compatibility and migrations

- Target frameworks: net10.0

## References

- [Web API](https://github.com/sylin-org/koan-framework/blob/main/docs/api/web-http-api.md)
- [WEB-0035 — EntityController transformers](https://github.com/sylin-org/koan-framework/blob/main/docs/decisions/WEB-0035-entitycontroller-transformers.md)
- [Engineering guardrails](https://github.com/sylin-org/koan-framework/blob/main/docs/engineering/README.md)
- [Runtime facts](https://github.com/sylin-org/koan-framework/blob/main/docs/engineering/runtime-facts.md)

## Relationship expansion safety

- `?with=all` preserves each related type's request-option/visibility predicates and delegates child
  execution to Data.Core's `IRelationshipQueryExecutor`. Collections issue one child query per edge,
  not one query per root.
- `EntityEndpointOptions.RelationshipMaxResults` defaults to 200 rows per edge across the request.
  `RelationshipFallbackMaxCandidates` defaults to null, so scan-backed adapters fail closed unless an
  application explicitly chooses a finite candidate budget.
- Unsupported or implicit scans return 422. Candidate/result limit overflow returns 413. The response
  carries stable reason, relationship, provider, correction, and limit fields; no entity keys or
  provider configuration are included.
- MCP uses `IEntityEndpointService` and therefore receives the same authorization, limits, errors, and
  runtime facts. Parent IDs are batched per edge through a structured ID-set query. These are direct-edge
  guarantees, not recursive graph-depth guarantees.

## Normalized read constraints and counterpart authority

`IAccessFilter<T>`, `AccessFilter<T>` and `QueryOptions` carry one `Filter? Filter`. Use
`q.Where(expression)` and `options.AddPredicate(expression)` for ordinary lambda ergonomics, or compose
the normalized `Filter` directly. Supported captured values and collections are copied when
contributed; the endpoint freezes the complete query after `BuildOptions`. An opaque CLR-only
predicate retains ordinary fallback semantics and cannot be combined with a counterpart requirement.

`q.Where(expression, partition: "")` lowers immediately to `Filter.SameIdIn<T>`: the same entity and ID
must satisfy the predicate in the explicit default partition. `null` inherits the current partition.
Data binds both sides through its existing source, tenant and segmentation rules. The application owns
the business predicate; Web does not open raw collections or collect an unbounded allow-list.

Collection and body queries carry the complete filter before provider count, order and paging. Keyed
reads query the ID together with the same filter before materialization. Parent expansion uses the
bounded ID set and full related filter; child expansion uses `IRelationshipQueryExecutor`. Unsupported
providers or relational Boolean/residual combinations fail before returning candidates. Count and page
may be separate commands; this is not a cross-command snapshot or a promise against later moderation.

The endpoint binds Data's execution evidence to the request principal, frozen options and exact returned
object references and typed IDs. Access manifests use this read evidence rather than rerunning Read
`Constrain` or evaluating the replica's CLR fields. Related evidence remains valid through the final graph
boundary. Changed identities, principal, query or scope reject the response with `web.read.evidenceChanged`.
No proof is a request-wide permission or a caller-managed token.

Counterpart predicates are read-only declarations. A Create, Update or Delete declaration that holds one
refuses before mutation hooks or writes. A read-only declaration leaves ordinary admin writes unchanged,
except that with no Delete declaration the Read constraint bounds every delete verb (SEC-0013): a
counterpart Read bound runs as a scoped Data query, so only rows the caller can read are deleted, and the
manifest's `remove` follows the row's read evidence (SEC-0019). A `/new` template has no persisted
identity and refuses a counterpart realization before its template callback.

The delete verbs check the delete bound on the loaded rows, then delete. Where the Data adapter declares a
conditional delete and pushes the bound completely, the bound also travels with the delete as its guard
(DATA-0157), so a row reassigned between the check and the delete is not removed and the call answers 404
or counts it out. A counterpart bound, or an adapter without the capability, keeps the checked delete, which
is not atomic. Update and Patch still check the update bound and then save (NK-293 remains open for them).

## Ordered response hooks

`IEmitHook<T>` runs in ascending `Order`. `EmitDecision.With(payload)` passes the replacement to
subsequent hooks; `Next()` preserves the current payload. `HookContext.ShortCircuit(...)` stops the
pipeline immediately and takes precedence over a returned replacement. This applies to both collection
and model responses through the shared REST/MCP endpoint pipeline.

For ordinary row-only reads and mutations, an invoked model hook's `ShortCircuit` result is honored. A pre-save, pre-delete or pre-patch stop
prevents persistence, including dry runs and batch pre-save validation. An after-fetch stop precedes
relationship expansion. Post-write stops control the response without undoing the committed mutation;
the mutation is audited before response hooks run.

`EmitDecision.Project(rows, mapper)` is a terminal deferred collection decision. Its factory owns the
typed source reference/order array, then the endpoint checks that it exactly matches the selected page.
Mapping runs into a private array with one full evidence check before and one after the batch. Successful
mapping invokes the delegate once per source row; exceptions discard the array. Foreign, reordered,
subset or replaced sources are rejected, as are source ID, principal or query-scope changes. The framework
does not infer source authority from a DTO implementing `IProjectionOf`, and does not inspect arbitrary
object graphs or try to prove application field calculations.
Supported source identities are string, Guid, byte, sbyte, short, ushort, int, uint, long and ulong.
Other key types refuse before mapping rather than aliasing mutable identity values into a proof.
Mapper exceptions are logged through the endpoint's existing logger without entity or request payloads.
The client receives a safe 500 with `web.read.projectionFailed`; source-evidence rejection remains a
separate 400 response, as do unsupported key or shape combinations. Neither response contains a partial view.

Collection and Query support terminal projection. Model and mutation emit reject that decision before
mapping. `QueryOptions.Shape` and `IncludeRelationships` carry the normalized response choice before
`BuildOptions`; read evidence freezes them together with `View`. Flat/full projection cannot be combined
with map, dict or relationship shaping. For `Next`, framework containers are constructed after custom
emit hooks and related proofs are checked before return. Ordinary row-only `With` chains retain their
ordered replacement behavior. A counterpart read refuses arbitrary `With` and success short-circuits;
error object bodies from custom denials are stripped while their status remains intact. The Access floor
still runs exactly once after user options even when an earlier options hook short-circuits.
## Constrained creation and visibility

EntityEndpointService retains the visible before read for authorization and delta projection. A null
does not prove physical absence: constrained creates call IInsertOnlyRepository on the Data facade
resolved inside the requested set. Native collision answers without success audit or AfterSave: 409
`id-taken` when the caller's Read constraint admits the row it met, judged as a delete bound is (a counterpart by the
store), and 404 only where that constraint hides it (WEB-0086).
Create-containing constrained bulk requests reject before any persistence; there is no atomic mixed
bulk-create contract. The correction is shared by REST and MCP. Constrained creates never issue an
unfiltered prior-row read.

Mutation qualification uses the existing Create/Update AccessFilter predicates and HasStamps. A
read-only access realization leaves writes unchanged. The insertion selector does not reevaluate gates
or reinterpret the principal; existing coarse authorization, including server grants, remains authoritative.
Owner-gate-only row enforcement is outside the insertion boundary. No opt-out or policy registry exists.

## One write, one outcome

Each mutating operation of EntityEndpointService passes its held part to one private step. Inside an
ambient scope that step runs the part and lets the scope's owner end it and hear its exceptions.
Otherwise, when `Data<TEntity, TKey>.Capabilities` declares `write.heldTransaction`, it opens
`EntityContext.Hold("{Entity}.{operation}")` at the prior read, commits when the part reports that what
it did stands, and rolls back on a stop of 400 or more, a rehearsal, or a throw; with no held
transactions it runs the part as it is. `Refusal` and `EntityLifecycleCancelledException` are caught
there and answered through `Answers`, so the mapping has one home. The prior row goes into
`EntityRequestContext.Items` under `EntityMutationProbe.BeforeKey` before the before-hook of every
single write, which `HookContext<T>.Prior` reads and the MCP delta projects. A row short circuit clears
the stop and continues to the shared emit step, which runs after the hold has ended. `OnBeforePatch`
runs before the hold and its refusals are mapped there.

## Declared operations

`EntityOperation.Of(action, controller)` compiles, once per action, what an operation of an `EntityController` serves and takes:
whether the controller is `[Declared]`, the `[Writes]` members, the `[Input<T>]` type and members, the `[Partitions]` it serves, the
`[Pagination]` it pages by, and for a declared collection its `Keyset<TEntity>` from that `[Pagination]`'s `DefaultSort` (DATA-0170).
Each entry point of `EntityEndpointService` sets its own `EntityEndpointOperationKind` on `EntityRequestContext.Operation`, which
`HookContext.Operation` reads, before its first hook (WEB-0089).
`EntityController.GetPaginationPolicy` and `RouteTools` both bound it through `PaginationPolicy.Of` under the host's
`PaginationSafetyBounds`, so the `size` a tool states is the one REST clamps to.
The controller admits every request by it before anything else is read (the partition, then on a declared controller each query word,
then the input), where a `GET` or `HEAD` sets `Request.QueryString` to the taken words alone, by `QueryString.Create`, before anything
reads the query (WEB-0090), checks a write body's member names against the write set, and hands the endpoint `Insert` and `Writes`, which turn a
create into an insert and record access's replacement demand into a per-member one. `RouteTools` draws a declared operation's schema
from the same plan, and `PartitionsAttribute.Refusal` is the one partition rule the controller and the entity tools of an
`EntityController` both ask. `[Declared]` is its own controller model convention: it removes inherited entity operations, keeps an
override's own route selectors only, lifts `[Produces]` off a collection and a query, and keeps a create's body readable after binding.
A declared collection pages through `EntityController.Continue`: it opens `after` with `SealedCursor` under its controller type's
purpose, bounds `size` by the policy, and hands the endpoint a `KeysetRead`; the endpoint reads the page through `Data.Page`, sets
`EntityRequestContext.Next` (`HookContext.Next`) before the emit, and answers `{ items, next }` unless an emit hook replaced it, with
no count or paging header. `RouteTools` adds `after` and `size` to its schema.
`EntityHooksAreNotActions` removes a controller's hook methods from its actions, and `HookRunner` adds `EntityRequestContext.Owner`
after the registered hooks of each kind, before the access floor. `GetAnswersHead`, registered beside it, adds `HEAD` to each selector
whose `HttpMethodActionConstraint` takes `GET` and not `HEAD`, there and in its `HttpMethodMetadata`, unless a selector anywhere takes
`HEAD` at the same route template with its controller's route before it (WEB-0091); the health alias answers `HEAD` as `GET`. `[Writes]` and `[Input]` refuse, when the routes are composed, anywhere but a declared
controller's operation.

## Projected command endpoints

`CommandEndpointFeatureProvider` adds one closed `CommandEndpointController<TCommand, TResult>` per discovered `[Command]`
type through `CommandEndpointRegistry.CreateControllerType`, which throws a corrective `NotSupportedException` for a
value-type `TResult` when `RuntimeFeature.IsDynamicCodeSupported` is false (NativeAOT, ARCH-0150);
`AccessGateRegistrar.Validate` calls the same method at boot for a command carrying `[Access]`. `CommandEndpointConvention`
clears the controller's selectors, routes `Execute` at the attribute's template and method, copies every attribute of
the command type (`GetCustomAttributes(inherit: true)`) into the selector's `EndpointMetadata`, adds `AllowAnonymousFilter`
for an `IAllowAnonymous` or one `AuthorizeFilter` over its `IAuthorizeData`, then adds each attribute that is
`IFilterMetadata` and not `IAllowAnonymous` to the action's `Filters` unless `Filters.Contains` it already (dogfood #51),
and finally `GateFilter` where the command is MCP-projected or `RouteAccess.Judged`. MVC orders filters by stage, then
`Order`, then scope, so a forwarded action, result or resource filter runs after every authorization filter; a forwarded
authorization filter sits at action scope beside `AuthorizeFilter` and `GateFilter`, in list order (WEB-0097).

## Conditional reads, Markdown and feeds

`KoanConditionalGet`, `KoanContentNegotiation` (`Koan.Web.Http`) and `KoanSyndication` (`Koan.Web.Syndication`) are
static helpers with no registration, option or fact; no Koan controller calls them (`EntityController` stamps a strong
`ETag` from `[Version]` for `If-Match` writes and does not answer `If-None-Match`). `MatchesIfNoneMatch` tokenizes each
`If-None-Match` value on commas outside quotes, matches `*`, and compares quoted opaque tags ordinally with `W/` stripped
from both sides (RFC 9110 §8.8.3.2). `TryNotModified` writes `ETag` and `Cache-Control` (default
`DefaultCacheControl` = `private, no-cache`; `PublicRevalidate` = `public, max-age=0, must-revalidate` is the explicit
shared-cache choice; `null` writes none) before deciding, so the `304` and the `200` carry the same value, and returns
`Results.StatusCode(304)` or `null`, for any method. `Markdown`, `ServeAtom` and `ServeJsonFeed` (and OpenGraph's
`ServeSvg`) keep their original signatures, which pass `DefaultCacheControl`, and add an overload with a trailing
`string? cacheControl` that is forwarded unchanged.
`Resolve` strips a `.md`/`.json`/`.html` suffix or ranks `Accept` by quality then position, ignoring wildcards;
`Markdown` appends `Vary: Accept` through the internal `EnsureVaryAccept`, and nothing else does. `ToAtomXml` and
`ToJsonFeed` write through `XmlWriter` and `Utf8JsonWriter`, UTF-8 without BOM, timestamps in UTC with the `"O"` format;
the Atom path strips characters XML forbids first. Neither writer validates required Atom author or JSONFeed content
fields. The known limits are listed in WEB-0097.

## Form writes and the write answer

`Answers.Written` is the one answer to a committed write: `Cache-Control: no-store`, `PathBase` put before a location that is a path,
then for a sender `Answers.WantsJson` says reads pages a result that reads the form as it executes and answers `303` to its safe `return`
under `PathBase` (no `//`, backslash, control character, or `.` or `..` segment, escaped or not), else to the location, and otherwise the
body as JSON, `201` or `200`, with `Location`. Either path is percent-encoded where a header cannot carry it, since Kestrel refuses a
non-ASCII header value after the write committed. `SentForm.Words` reads a form as the JSON object of its fields, typed by the
entity's and the declared input's members, without `_method` and `return`; `EntityFormInputFormatter` binds a declared write's entity
from it with field access's serializer, and the controller reads the same object as the body it checks against the write set and the
input, so a form and JSON take one path. `EntityOperation.Unfit` is the one judgement of a value that cannot be the entity's or the
input's member it names, and of a body that is not one JSON object: `SentForm`, a declared `Patch`'s body, the declared input and
`RefusedWrite` all ask it. `[Declared]` adds the form media types to `Patch`'s `[Consumes]` and puts `RefusedWrite`, an always-run
result filter, on its writes: the model-state refusal of a body that could not bind becomes `Answers.Refused` of what `Unfit` says
of the buffered JSON body, or `Answers.Unbound` for a form, which answers `413` where the body is past the route's limit (ASP.NET's
form provider reports that as a model error), as it does for `ToolFilter`; and a refused form's `Problem` answers with `Sent`. `Answers.Kept` answers, where an action asks it, the page its function
composes from that problem, with `Sent` read by `SentForm.Fields`, as an `ObjectResult` at the problem's status with `no-store`, which
`RefusedWrite` then leaves as it is (WEB-0089). `FormMethod` runs
before routing, after the cross-site check, only where the host maps a declared controller. It compiles, once per set of endpoints,
the route templates of every declared change or delete and every endpoint taking a `POST`; a urlencoded `POST` whose path matches no
declared change or delete is left unread. One that matches is read within the least `IRequestSizeLimitMetadata` and the least
`IFormOptionsMetadata` value limits of every endpoint its path matches, set on `IHttpMaxRequestBodySizeFeature` and a `FormFeature`
before the read, a form past them answering `Answers.TooLarge()`, and its method changes only where a matched declared change or
delete takes the method its `_method` names. `EntityEndpointService.Hold` answers a `TransactionException` from beginning its hold
with `Answers.NeverRan`, the `Retry-After` set on the request context's headers, which REST copies to the response and the MCP edge
carries.

## Closed by default for framework and exempt Entities

`AccessGateCache.Compile(Type)` is the one place an Entity's gate is decided, and every projection reads it through
`IAccessGateCache.GetOrCompile` and `IEntityGate.Admit` (REST, MCP, SSE, analytics, audit, media, exposure facts). Its last
rung is `AccessGate.Open`, except for an Entity `AccessGateCache.ClosedUnlessDeclared` names: `IAmbientExempt` (inherited) or
`[FrameworkEntity]` on the type or any base type. It reads the type, never the descriptor: `EntityPolicy.IsFramework` is the
type's own declaration (the storage shield is not inherited, DATA-0183), and a descriptor the data layer refuses to build
must not turn a framework Entity open. Such an Entity with no `EntityAccess<T>`
realization, no `[Access]` and no floor attribute of its own compiles to `AccessGate.Closed`: every action, including one no
entry names (`AccessGate.Otherwise`), is `ActionGate.Closed`, a single `AccessBag.Never` no principal satisfies. The evaluator
forbids it with `AccessGateEvaluator.ClosedReason`, `Describe` states it as `ExposureGate.Closed`, and
`EntityFloorAuthorizationProvider` does not consult `AgentGrant`s for it. A controller's bare `[Authorize]` (SEC-0043 floor) is
not a declaration for these Entities. Nothing is checked at the registration seams (SEC-0046).

`AccessGateRegistrar.Validate(EntityAccessRegistry)` refuses the host when a concrete Entity's `[Access]`, declared or
inherited, names `owner` and the registry holds no realization for it; the failure joins the aggregated boot exception.

## One gate per Entity family (SEC-0047)

`AccessGateCache.DeclarationOwner(Type)` names whose declarations decide a type's gate: the Entity family root
(`EntityDescriptor.RootType`), else the type itself (a non-Entity, an open generic, or a descriptor the data layer refuses).
The compile reads each type's own declaration from that owner up its base chain (`inherit: false`): its `[Access]` for the
actions it names over its own lowered floor sugar (`[AllowAnonymous]`, `[Authorize]`, `[RequireScope]`) for the rest. The
types' declarations combine per action with the cache's `Both()`: strictest wins, so neither a derived `[Access]` nor a derived
`[AllowAnonymous]` opens what its base closed (`Both()` of an anyone bag and a requirement is the requirement). Within one type
`[AllowAnonymous]` still takes ASP.NET's precedence over that type's `[Authorize]`. A controller's bare `[Authorize]` fills only
the actions no type in the chain names. A variant's gate is therefore its root's; a type below its root that declares `[Access]`, `[Authorize]`,
`[AllowAnonymous]` or `[RequireScope]` of its own is refused with an `AccessGateException` naming the root, which
`AccessGateRegistrar.Validate` aggregates at boot (it now discovers `[AllowAnonymous]` on an Entity as well). A variant that
needs a different coarse gate states it in an `EntityAccess<TVariant>` realization, which keeps its precedence.
`[Mcp]` exposure is not changed by this rule.

## Property access admission

`AccessGateCache` compiles property read/write/all using the existing parser. `remove` and row
`owner` are rejected. The Entity floor and `FieldAccess` share the same asynchronous token-first,
resource-grant fallback in `EntityFloorAuthorizationProvider`. Scoped `AgentGrantStore` retains its
existing request memoization; no additional authority provider or grant cache is introduced.

Boot validation inspects declarations in Web and assemblies that reference its Access attribute.
Base declarations are validated at their declaring type. Unrelated runtime property metadata is
outside this scan; inherited runtime policy evaluation is unchanged.

The editor-hidden `FieldAccess.Prepare` follows neutral Newtonsoft object, collection and dictionary
contracts from one root type. It never visits object values. Only structural metadata is shared;
principal decisions and serializer callbacks are operation-local. Optional pure protocol exclusions
intersect those decisions. `RequireUnconditional` lets the existing context-free MCP resolver refuse
a declared conditional type closure without inventing ambient authority.

`FieldAccessResultFilter` runs last in ordinary MVC result-filter execution. It prepares typed
ObjectResult/JsonResult and supplies native buffered Newtonsoft output. It preserves standard
resolver settings, including null naming strategy and original ShouldSerialize behavior. A declared
object/interface gap requires guarded serialization too: a custom formatter, resolver or converter
cannot use an incomplete closure as proof of unrestricted output. Governed or unresolved contracts
refuse unbuffered output. Fully known ordinary typed contracts retain their existing options.
Unprepared governed runtime members refuse inside the operation resolver. Custom raw MVC results
remain application dataflow; shared Entity emit and short-circuit know their entity type and refuse
raw/pre-serialized replacements when conditional fields are declared.

The native Newtonsoft input wrapper prepares the declared model type and demands whole-value write
admission before binding, including omitted and constructor-bound members. Explicit Access on a JSON-ignored property remains
in write-admission metadata while ordinary JSON ignoring stays intact. Entity replacement and
bulk paths repeat preflight for protocol-neutral calls. JSON Patch remains partial: test reads path;
copy reads from and writes path; move also writes from; add/replace/remove write path. Ancestors and
declared descendants are checked through the existing Newtonsoft member/wire contract. Caller
filter/sort and DeleteQuery admission precede trusted server Filter composition. Existing parser
limitations still apply, including unsupported field aliases in a parser that requires CLR paths.
Built-in map/dict checks ID and display source fields before discarding their member identity.

Known member denial uses `web.fieldAccess.denied`/403. Unsupported caller intent uses
`web.fieldAccess.unsupported`/400; native MVC body refusal is a model-state 400. A serialization
configuration failure uses the host's exception response and emits no partial buffered value.
These mechanisms do not guard direct persistence, arbitrary custom query code, copied unannotated
values, custom serialization outside MVC, or a directly executed IActionResult that bypasses MVC
filters. Static OpenAPI is a conditional superset, never a principal-dependent cached contract.

A counterpart after-fetch denial preserves its status while discarding selected rows, count, page,
access headers and manifest. This includes status-only 409 and prevents stale read metadata from
surviving a rejected page. Count and page still do not imply a cross-command snapshot.

Property decisions bind the actual containing contract type, including inherited declarations. The
protocol prepares after EntityRequestContextBuilder establishes trusted origin, then binds its policy
once to the context. Reuse validates root type and the captured principal identities/claims. MVC input
and result preparation use that same builder for origin semantics. Final shape admission runs after
BuildOptions, using the adapter's stronger exclusions when present.

Partial JSON and JSON Merge Patch require whole-value write admission. JSON Patch is the supported
selective field-edit protocol; patch-path parsing follows
[PATCH normalization](https://github.com/sylin-org/koan-framework/blob/main/docs/api/patch-normalization.md)
with its documented limits.

## Typed merge/partial application

`EntityEndpointService.Patch` applies JToken patches through the Data.Core typed applicators and
assigns the returned working copy; the stored row is never edited in place. Applicator refusals
(identity or family-discriminator edits, ambiguous duplicate-cased members, malformed payloads,
policy-rejected nulls, and non-convertible values) surface as a corrective 422 with the applicator's
message after `BeforePatch` and before stamps, `BeforeSave` and any save. Dry-run rehearsals project
the restored copy and persist nothing. Field admission, row constraints, hooks, stamps and audit are
unchanged; JSON Patch keeps its existing typed path.

Typed application merges the Entity document's wire names and restores through the same serialization
persistence reads. Enum values bind by member name; dictionary keys keep their exact spelling, and a
null merge-patch dictionary entry removes the entry while a null merge-patch member takes the member's
explicit CLR default. Admission only reaches members public code could assign: a private setter the
restorer can write is not caller permission. Patching a position whose stored value is absent refuses
when the declared member type is abstract or an interface; the caller cannot choose the runtime shape.

AccessProjection's internal generic envelope retains the actual payload CLR type. Collection relationship
responses retain RelationshipGraph<T> arrays. For that existing graph family alone, preparation obtains
parent and child types from IRelationshipMetadata. It never examines graph values or maintains another
registry. Existing arbitrary unannotated custom projection semantics remain application-owned.

Guard qualification conservatively includes nonsealed object contracts even when the output root is
known by value.GetType(), plus object/interface and ISerializable slots. This can reject a custom
formatter/resolver on a plain nonsealed DTO. The explicit boundary avoids another preparation mode or
unsafe inference about retained polymorphic values. Exact sealed, fully known unrestricted contracts
keep their native formatter path. Native ProblemDetails converters remain usable because their nested
values return through the guarded serializer; retained unprepared governed extension values still refuse.

EntityController.DefaultCollectionView belongs only to collection initialization when the caller omits
a nonempty view. EntitySummaryController supplies summary before shared hooks. Explicit view=full,
keyed/model responses and their headers retain the existing full behavior.

## Wire writes and the trust Data leaves to code

Two decisions Data leaves to trusted in-process code are made at the shared entity endpoint, so HTTP, MCP and every
other projection of it inherit them:

- **Restoring a soft-deleted row needs Remove.** A write (`Upsert`, `UpsertMany`) whose identity has no visible row but
  does have a `[SoftDelete]` row hidden under it (`SoftDeleted.Find`, Koan.Data.SoftDelete) would clear `__deleted`.
  The caller is admitted only when also admitted for the remove action on that row (its remove bound included); a
  caller with only write gets the remove gate's refusal, a row outside its remove bound reads as absent. In-process
  `Restore()` and `Save()` are unchanged. Koan.Web references Koan.Data.SoftDelete for this one question.
- **A body's `__koan_type` is a write of that variant.** The discriminator picks the variant a wire body
  materializes as. A body naming no discriminator, or the route's own type, follows the route's gate. A body naming
  another type is admitted only when the `IAuthorize` ladder admits the caller to write that variant type; otherwise it
  is refused with that decision before anything is stored. The check covers `Upsert` and `UpsertMany`; patch already
  protects the discriminator.
