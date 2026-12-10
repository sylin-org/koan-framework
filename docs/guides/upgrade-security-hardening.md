---
type: GUIDE
domain: security
title: "Upgrade notes: the security hardening release"
audience: [developers, operators, architects]
status: current
last_updated: 2026-12-10
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-10
  status: reviewed
  scope: written from the change inventory of the hardening branch; each item names the new behaviour, the adaptation and any key; no runtime proof
---

# Upgrade notes: the security hardening release

These are behaviour changes in the hardening release on the 2.x train. Packages version independently,
so take the packages your application references and read the sections for the areas they cover. Most
changes need no action. A few turn something that used to work into a refusal, a 403, a 404 or a start-up
failure, and those are listed first.

For the settings an application should choose before it is exposed to a network, see the
[security hardening checklist](security-hardening.md). The decisions behind the access changes are
[SEC-0046](../decisions/SEC-0046-framework-and-exempt-entities-are-closed-until-declared.md),
[SEC-0047](../decisions/SEC-0047-access-metadata-is-inherited-strictest-wins.md) and
[ARCH-0156](../decisions/ARCH-0156-carried-context-is-admitted-before-restore.md).

## Check first

| What you see | What to do |
|---|---|
| 403 from an Entity marked `[FrameworkEntity]` or implementing `IAmbientExempt`, with a reason naming `EntityAccess<T>` | Write an `EntityAccess<T>` for it. See [Framework and exempt Entities](#framework-and-exempt-entities). |
| The host stops at start with an `AccessGateException` about `owner` or about a variant that declares `[Access]`, `[Authorize]`, `[AllowAnonymous]` or `[RequireScope]` | Add an `EntityAccess<T>` that overrides `Owner`, or move the declaration to the family root. See [Access declarations](#access-declarations). |
| Messages between hosts are dead-lettered, or a Production host with RabbitMQ or Redis communication does not start | Set `Koan:Communication:MeshKey`, upgrade every mesh host together, and keep clocks within `MeshTolerance`. See [Communication](#communication). |
| Authorization codes, device codes and in-flight sign-ins stop working after the upgrade | Users restart the flow. See [OAuth and OIDC server](#oauth-and-oidc-server). |
| Tokens from your OAuth server no longer carry role claims | Set `DelegatedRoles` on each client that needs them. |
| The OAuth server refuses to start with an options error | Give every limit and lifetime a positive value, and make `KeyOverlap` longer than `AccessTokenLifetime`. |
| `/auth/dev` or the OAuth test simulator answers 404 outside Development | These exist only in Development now. Remove the old keys. See [Sign-in and dev surfaces](#sign-in-and-dev-surfaces). |
| A Production host that found its database or broker on `localhost` or `host.docker.internal` no longer connects, or a database login with the built-in default account fails | Configure the endpoint and credentials explicitly, or set `Koan:Discovery:AllowLocalInProduction`. See [Discovery and connectors](#discovery-and-connectors). |
| `/mcp` answers 403 for a public host name | Name the application's base URL, or list the public origin in `Koan:Mcp:AllowedOrigins`. See [MCP](#mcp). |
| The MCP Explorer is gone in Staging or in a container | Set `Koan:Mcp:Explorer:Enabled` to `true` where you want it. |
| Stored HTML, text or JSON downloads instead of rendering | Serve such content through an application route. See [Media and storage responses](#media-and-storage-responses). |
| Per-entity capability configuration no longer matches | Re-key it by full type name. See [Capability policy](#capability-policy). |
| AI endpoints answer 413 or 400, or ignore `route` and vendor `options` in Production | See [AI web](#ai-web). |
| Context-scoped users no longer see jobs submitted before the upgrade | Expected. See [Jobs](#jobs). |
| The log warns of an open remove at start | Expected: an Entity's removal is open to any caller. Declare `[Access(remove: ...)]` to narrow it, or keep it. See [Startup checks](#startup-checks). |
| Code no longer compiles after the upgrade | See [Public API changes](#public-api-changes). |

## Web

### Framework and exempt Entities

An Entity marked `[FrameworkEntity]` (on the type or any base type) or implementing `IAmbientExempt` is
closed until the application declares access for it. With no `EntityAccess<T>` realization, no
`[Access]` and no floor attribute on the Entity, it compiles to a closed gate. REST answers 403 with a
reason naming `EntityAccess<T>`, and MCP, SSE, analytics and media refuse it too. No role, `AgentGrant`
or controller `[Authorize]` opens it. This includes an application's own `IAmbientExempt` Entity.

To adapt, write an `EntityAccess<T>` for each framework or exempt Entity the application serves:

```csharp
protected override ActionGate ReadGate => Gate.Is("operator");
```

Entities that are neither framework nor exempt keep allow-by-default.

### Access declarations

**Owner without a realization.** The host refuses to start when a concrete Entity's `[Access]`, declared
or inherited, names `owner` and no `EntityAccess<T>` exists for it. The refusal joins the aggregated
`AccessGateException` at boot. A realization that exists
but declares no `Owner` predicate behaves as before. Add an `EntityAccess<T>` that overrides `Owner`
(for example `Owner => o => o.OwnerId == CurrentUserId`), or replace `owner` with a role, scope or claim.

**Inheritance, strictest wins.** The gate of an Entity family is its root's. The compile reads each
type's own `[Access]`, `[Authorize]`, `[AllowAnonymous]` and `[RequireScope]` down the base chain and
combines them per action, strictest first. A derived `[Access]` or `[AllowAnonymous]` can no longer open
what a base type closes, and an inherited `[AllowAnonymous]` no longer opens a type's own `[Authorize]`.
A variant below its family root that declares any of those four attributes stops the host at start with
an `AccessGateException` naming the root.

To adapt:

- Move the looser declaration to the family root.
- Put a variant's stricter gate in an `EntityAccess<TVariant>` realization.
- Remove the base declaration if an override must really be looser.

**Member sensitivity.** An override keeps its base member's sensitivity, wire policy, ignore flag and AI
facts, and a member that hides a sensitive base member with `new` is sensitive too. Rename a `new` member
that really holds open data. The OpenAPI document and the generated client surface fold the same member
facts, so hidden or privileged members change in the published schema and generated client. See [Data](#data) for the storage side of the same rule.

### Hosts with no authentication scheme

An anonymous caller of an `[Authorize]` route on a host with no default challenge scheme now gets 401,
with `WWW-Authenticate` from each registered `IChallenge`. A forbid with no default forbid scheme gets
403. Before, ASP.NET threw "No authenticationScheme was specified" and the response was 500. Koan
registers `UnauthenticatedHostResultHandler`, replacing ASP.NET's standard handler or adding it when
none is registered. An application-registered `IAuthorizationMiddlewareResultHandler` is kept, as are
hosts with a scheme and policies that name their own schemes.

Most applications need nothing. Remove any workaround that turned the 500 into a 401, or register your
own `IAuthorizationMiddlewareResultHandler` to keep control.

### Entity write endpoints

- A PUT, POST or bulk write whose id belongs to a soft-deleted row needs the Remove permission on that
  row. A caller with only Write gets the remove gate's refusal, and a row outside the caller's remove
  bound gets 404. Grant Remove to roles that restore rows through a write.
- A body whose `__koan_type` names a type other than the route's needs Write on that variant, and gets
  403 otherwise. Declare Write on each polymorphic variant that clients send.
- A server-owned member that the wire document names is refused even when its value equals the
  new-instance default. Presence on the wire decides, not value equality. When the wire document is known
  and omits the member, the stored value is kept. Stop sending server-owned members in bodies, including
  no-op echoes of an unchanged id stamp or state member.
- A bulk or raw-query read that returns more rows than the absolute cap is refused as too large. Default
  paged endpoints pass 10,000 and refuse past that. Paginate within the cap.

The `EntityEndpointService<TEntity>` constructor gains an optional trailing argument
`IHiddenRowProbe? hiddenRows = null`. This is source-compatible except for subclasses that call the full
constructor positionally.

### Transitions and search

A transition verb with several rules that each declare access is decided by the rule matching the row's
current state. A caller admitted only by another state's rule gets 403. Review state-specific transition
declarations.

Search snippets are dropped from hits, which keep the entity and score, when the caller cannot read every
searched member. Re-check clients that rely on snippets for restricted members.

### Capability policy

`CapabilityAuthorizationOptions.Entities` is keyed by the entity's full type name. A short name such as
`Article` no longer matches, so re-key per-entity configuration. `DefaultBehavior.Allow` admits only a
signed-in caller, and an anonymous caller gets 403. The 403 body is the generic text "Capability
'`<action>`' is not permitted for `<Entity>`." and the detailed reason goes to the log, so do not parse
the old text. The [authorization how-to](authorization-howto.md) shows the full-name key.

### Audit controller

- `GET {id}/audit` filters in the store and returns one page of at most 200 snapshots, in no specified
  order. Callers that need more or a specific order sort client-side.
- The snapshot endpoint needs Write admission, because it writes a row into the audit set. Grant Write to
  roles that take snapshots.
- The revert endpoint refuses a `TargetSet` in the body, since a revert writes only the entity's own set.
  Stop sending `TargetSet`.

### Change stream (SSE)

The change-stream route carries the entity controller's `[Authorize]` and `[AllowAnonymous]` as endpoint
metadata, so the authorization middleware enforces them. Streams on controllers with `[Authorize]` now
need an authenticated client, for example an `EventSource` with credentials. A removal event that carries
no row reaches only a reader whose read scope is open and has no filter, so readers narrowed by tenant or
another row filter receive fewer delete events.

## Sign-in and dev surfaces

**`/auth/dev`.** The persona routes exist only in Development, and no configuration unlocks them
elsewhere. They answer 404 as absent. The key `Koan:Web:Auth:Dev:Enabled` is removed, so an existing
value is ignored. Delete the key. The public type
`DevAuthOptions` and the `AuthOptions.Dev` property are removed.

**OAuth and OIDC test simulator.** The simulator in the `Web.Auth.Test` connector is served only in
Development. The key `Koan:Web:Auth:TestProvider:Enabled` (default `false`) is removed, along with
`TestProviderOptions.Enabled`, and `Koan:AllowMagicInProduction` no longer applies to it. Tests that run
under Test or CI environments no longer get the simulator; run them as Development or use another
fixture. `TestProviderGate` loses its public `Magic` and `Verdict` members, and its constructor is
`TestProviderGate(IHostEnvironment)`. The module no longer logs a boot warning.

**`?_as=` dev identity.** `DevIdentity` honours the `?_as=` persona parameter only for a request from a
loopback connection. Do not rely on it from other machines; use a real sign-in.

**Return URLs.** A return URL or candidate string that makes `System.Uri` throw is treated as not
allowed, so the safe default return URL applies. Nothing to do.

## OAuth and OIDC server

**Options are validated at start.** `AuthServerOptions` now fails the host at start when
`RegistrationRateLimitPerMinute`, `RegistrationRateLimitGlobalPerMinute`,
`UserCodeVerificationRateLimitPerMinute` or `DevicePollIntervalSeconds` is zero or negative. It also
fails when `AuthorizationCodeLifetime`, `ConsentRequestLifetime`, `AccessTokenLifetime`,
`DynamicClientLifetime`, `DeviceCodeLifetime`, `RefreshTokenLifetime` or `KeyRotationInterval` is zero or
negative, and unless `KeyOverlap` is longer than `AccessTokenLifetime`. No key is new. A limit of zero no
longer disables a control, so set positive values.

**Stored codes are hashed.** Authorization codes and device codes are stored as `OAuthGrants.HashToken` of
the raw value, and the raw value is returned to the client. Rows written before the upgrade no longer
redeem, and in-flight codes expire; users in the middle of a code or device flow restart it. The
remembered-consent code is hashed the same way.

New persisted fields need no migration, because they are nullable or default empty: `Ambient` on
`AuthorizationCode`, `DeviceCode`, `ConsentRequest` and `RefreshToken`; `DeviceCode.RequestedUtc` and
`DeviceCode.RequesterAddress`; `OAuthClient.DelegatedRoles`; and optional `RequestedUtc` and
`RequesterAddress` on `PendingConsent`. The consent JSON gains a `requested` object for a device request.

**Delegated roles.** A token issued to a client carries only the roles the person holds that the client
names in `OAuthClient.DelegatedRoles`. The code, device and remembered-consent paths record only those
roles, and the refresh path recomputes them from the person's current roles filtered by the client. A
client with an empty `DelegatedRoles` carries no roles, and dynamically registered clients never carry
any. Set `DelegatedRoles` on each application-registered client that needs role claims, and remove
role-based checks that relied on tokens from dynamic clients.

**Client and tenant binding.** The client is re-read before a code is redeemed, before consent mints a
code, when a device request is approved, and before a refresh token is spent. A client that is removed,
expired or no longer allowed the grant fails with 400 `invalid_client`. A code, consent request, device
request or refresh token works only in the ambient it was captured in, such as a tenant. A mismatch gives
400 `invalid_grant` for a code, 404 "Unknown or expired request" for a consent request, and a refusal for
the device and refresh paths. Reuse of a refresh token revokes the family and the grant inside its own
ambient. Clients and tenants that moved between approval and redemption must restart the flow. Expired
dynamic clients are now deleted by the cleanup sweep.

**Registration.** `POST /oauth/register` answers 413 `invalid_client_metadata` for
a Content-Length over 16,384 bytes, and 400 for a streamed body over the limit or invalid JSON. Keep
registration payloads under 16 KB.

## Identity

**Role administration.** The role-management, identity-access and permission-overwrite controllers go
through the new public `RoleAdministration` service (a registered singleton). An operator may grant,
change, delete, define or revoke only roles below their own highest role, and may act only on people
whose current roles they manage. Otherwise `UnauthorizedAccessException` is raised before any write, and
the controllers map it through `RoleManagementExceptionFilter`. A new role goes directly below the
caller's highest role, or at the top for an administrator. A caller with no stable subject is refused.
Operators who managed same-level or higher roles now get a refusal. Seeding and jobs that hold no caller
keep using `RoleCollection` directly. The constructors of the sealed `RoleManagementController`,
`IdentityAccessController` and `PermissionOverwriteController` now take `RoleAdministration`; update any
manual construction.

**Impersonation and lifecycle.**

- Starting or resuming an impersonation needs an existing active target; otherwise it throws
  `InvalidOperationException`, and the provider-less sign-in returns null.
- A reason over 1000 characters or a ticket over 200 characters throws `ArgumentException`
  (`ImpersonationGrant.MaxReasonLength` and `MaxTicketLength`).
- The operator's impersonation session cookie is rejected on the next request when the operator is no
  longer active or no longer holds the Operator role.
- Suspending or deactivating a person revokes the impersonation grants they hold.
- A bulk status change cannot reactivate a Deactivated identity; it is reported as failed. Do not use it
  to undo deprovisioning.
- The lifecycle audit records the actor from `IIdentityActorAccessor`.

Handle the new exceptions where impersonation starts.

## Data

**Member sensitivity is folded across overrides.** A member's sensitivity is folded across the member and
every property it overrides or hides with `new`. It is privileged if any declaration says so, encrypted
if any is classified, and the strictest wire policy wins (Authorized, then ServerOwned, Redact,
WriteOnly). An override that drops `[Privileged]` or `[Classified]` keeps its base's policy, so fields an
override used to expose can now be redacted or encrypted. The same fold decides ignored and
embedding-ignored members for storage mapping, relational binding, vector metadata, JSON serialization,
sorting, field-path resolution and Canon reconcile. Review derived Entities that restated or dropped a
base member's sensitivity. A previously plaintext overridden column may now be classified and encrypted,
so check migration and read paths.

**Nested privileged members.** Privileged members nested where no path can express them (dictionary
values, nested collections, no setter, a recursive owner, past the depth bound) are recorded as
unreachable and withheld from every egress their declaration closes. Past the depth bound or in a
recursive type they are treated as write-only. Entities that exposed such values through REST, MCP, SSE,
AI or vector surfaces stop emitting them; flatten the shape or accept the withholding.

**Analytics recipes.** A recipe verb that references any privileged member, not only a classified one,
throws `NotSupportedException`. Remove privileged members from group, measure and filter definitions.

**Paged reads.** A paged read that Koan itself filters or slices (a seek continuation behind a Koan
filter, or a page a store does not take) passes the caller's `absoluteMaxRecords` as an examination cap.
Past it the read returns an exceeded result with no items, never a partial page. Before, a paged read was
never capped. Pass a larger `absoluteMaxRecords`, or push the filter to the store, and handle
`ExceededSafetyLimit` on paged calls. No key is added.

**JSON filters.** Range operators (`$gt`, `$gte`, `$lt`, `$lte`, `$between`) on a collection field throw
`FilterParseException` at parse time, which is a 400 through the web layer; evaluation used to fail
later. Use `$eq`, `$in`, `$all` or `$size`. Operands that cannot be read as the field type (bad enum,
Guid, number or date text, or an array or object for a scalar field) are refused at parse and give 400
rather than 500. `$size` operands are read as long.

**Semantic search and stored ids.** Semantic search with a caller filter re-checks the pushed vector
filter and any row-only residual against each loaded entity, so stale vector facets no longer return rows
that no longer match. The partition argument scopes the vector search as well as the row load. The row
ids of `EmbeddingState` and `VectorModelRegistry` now use the type's full name and length-prefixed
components, so old rows are no longer found and embeddings are redone once on the next save. The old rows
are orphaned and can be removed.

**AI prompts.** Prompts built by AI work templates, and their JSON serialization, omit members that may
not leave to an agent: privileged or classified members at every nesting depth, and any write-only
member. A member opts in through `[AllowClassifiedAi]` on the member or its owning type, never past a
write-only member. Embedding, understanding and vector-facet metadata use the same predicate and the same
override folding. Check templates that interpolate privileged fields, since those values now render empty
or absent. `AiPromptEgress.MayLeave(MemberInfo, Type)` is the public predicate.

**File names Koan writes are lower case** (ARCH-0159). The default SQLite and DuckDB files are now
`.koan/data/koan.sqlite` and `.koan/data/koan.duckdb` (analytics: `.koan/analytics/koan.duckdb`), the
active route record is `.koan/data/active-route.json`, and the JSON adapter writes `todo.json` rather
than `Todo.json`. On Windows and macOS nothing needs doing: the old and new names are the same file. On
Linux, stop the application and rename the existing files before starting the upgraded one, or it
starts with new, empty ones. Each database moves with its sidecar files (`-wal`, `-shm`, `.wal`):

```bash
for f in .koan/data/Koan.sqlite* .koan/data/Koan.duckdb* .koan/analytics/Koan.duckdb*; do
  [ -e "$f" ] && mv "$f" "$(dirname "$f")/$(basename "$f" | sed 's/^Koan\./koan./')"
done
[ -e .Koan/data/active-route.json ] && mkdir -p .koan/data && mv .Koan/data/active-route.json .koan/data/
```

A database file you configure (a `Data Source`, an absolute path) is used exactly as written, so setting
it explicitly keeps an old name. A directory you configure is also used as written, but the files Koan
places inside it are lower case: rename the JSON adapter's files (`Todo.json` to `todo.json`) on Linux.
On every platform the JSON individual-files layout renames a container directory such as `%54odo` to
`todo`, and a DuckDB store's identity digest changes, so a durable route record that names one is written
again. Two files that differ only by letter case are now two separate stores on Linux.

**A partition is one name however it is cased** (ARCH-0159). `EntityContext.Partition("Acme")` and
`EntityContext.Partition("acme")` are the same partition on every store, and
`EntityContext.Current.Partition` reads back `acme`. The relational adapters that lower-case identifiers
already behaved this way. On a store that keeps letter case in names (MongoDB, Redis, the vector stores),
a container written under a mixed-case partition is now looked for under the lower-case name: rename
`Todo#Acme` to `Todo#acme`, or the rows are not found. If you used two partitions that differ only by case
as separate partitions, give one a different name before upgrading.

## Cache

Entity cache keys use the type's full name (generics render from the generic definition's full name)
instead of the short name. The type, partition and id segments are escaped (`%` to `%25`, `:` to `%3A`)
through the public `CacheKey.EscapeSegment`, and `CacheKeyTemplate` escapes every substituted value, so a
key cannot forge the `::axis=value` scope suffix. Entries cached under old keys are missed once and
repopulate, which is a one-time cold cache. Code that builds keys or tags by hand for entities must use
`CacheKey.For` or `EntityTypeName` and `EscapeSegment`; eviction with hand-built short-name keys no longer
matches.

In a distributed cache, a peer's generation signal no longer moves this node's generation by itself. The
node adopts the lower of the broadcast and the generation stored in the store. If the store is
unreachable, the broadcast is ignored with a warning and the node adopts the stored generation when it
next reads a record. Cross-node invalidation depends on the store being reachable and is delayed when it
is not.

## Communication

**Signed mesh frames.** Mesh frames move to version 2, which adds an 8-byte send time and a 16-byte nonce
inside the MAC, so overhead grows from 33 to 57 bytes. Ingress refuses a frame whose send time is more
than `MeshTolerance` from the host clock, or whose nonce was already seen for that binding. Version 1
frames are refused in Production, where they are dead-lettered as `IngressRejected`. Roll every mesh
host to this version before Production traffic, set `Koan:Communication:MeshKey`, and keep host clocks
within `MeshTolerance` of each other.

**Keys.**

| Key | Default | Meaning |
|---|---|---|
| `Koan:Communication:MeshTolerance` | `00:05:00` | Allowed clock difference. Must be greater than zero and at most one day, or the host does not start. |
| `Koan:Communication:AllowUnsignedMesh` | `false` | Consent to unsigned envelopes. |

**No mesh key in Production.** A Production host whose routed lanes use a cross-process transport
(RabbitMQ or Redis) and that has no mesh key fails to start when the router is built.
`Koan:Communication:AllowUnsignedMesh=true` or `Koan:AllowMagicInProduction=true` consents, and the host
then warns once. Hosts with only in-process lanes, or with a key, are unaffected. Set
`Koan:Communication:MeshKey` to a secret shared by every mesh host.

**Carried context.** Ingress admits a peer envelope's carried context before restoring it. The tenancy
carrier refuses a carried tenant that has no tenant record on this host; the host-token tenant and the
open-posture local tenant are admitted. The refusal is a `KoanContextCarrierException` with kind
`AdmissionRefused`, and it never names the tenant id. Messages from a peer that name a tenant not created
on the receiving host now fail, so create the tenant record or stop sending under it. Local host-trusted
restores are unchanged. Custom carriers compile unchanged; implement `Admit` to refuse carried values
that name unknown things, and add a case for `AdmissionRefused` wherever code switches over `FailureKind`.

**Broker transport.** In Production, the RabbitMQ adapter on a non-`amqps` route and the Redis adapter
without `ssl=true` log one warning naming the broker host, and still connect. Use an `amqps://` route or
`ssl=true`. Code that constructs `RabbitMqCommunicationAdapter` by hand must pass an `IHostEnvironment`;
dependency injection users are unaffected.

## Discovery and connectors

**Local candidates in Production.** The new key `Koan:Discovery:AllowLocalInProduction` (default `false`)
controls automatic discovery. In Production, discovery drops loopback, `localhost` and
`host.docker.internal` runtime candidates unless that key or `Koan:AllowMagicInProduction` is `true`.
Development is silent and other environments warn once. Environment, Aspire, compose-name and explicit
candidates are unchanged. Production hosts that relied on discovering a local service must configure the
endpoint explicitly or set the key. `DiscoveryContext` gains an optional `Environment` property.

**Aspire detection.** `OTEL_EXPORTER_OTLP_ENDPOINT` alone no longer marks the host as Aspire-orchestrated;
only the Aspire resource name or Aspire URLs variables do. Hosts that relied on the OTLP variable to
select Aspire behaviour must set the Aspire variables or configure explicitly.

**Postgres and SQL Server defaults.** The built-in default credentials (Postgres `postgres`/`postgres`,
SQL Server `sa`/`Your_password123`) and SQL Server's `TrustServerCertificate=true` apply only when the host
is local: loopback, `host.docker.internal`, or the compose service name inside a container. They are also skipped
when the base connection string comes from explicit configuration, for Postgres and SQL Server alike, and
that connection string is used as written. Production
refuses them without `Koan:Discovery:AllowLocalInProduction` or `Koan:AllowMagicInProduction`, and other
environments warn once. Credentials configured under `Koan:Data:Postgres` or `SqlServer` (`username`,
`userId`, `password`) still apply to any host, except where an explicit connection string is used as written. Remote or Aspire-discovered servers that relied on the
default accounts must configure credentials explicitly. SQL Server over a non-local address no longer
gets the certificate trust automatically unless the connection string already declares
`TrustServerCertificate` or `Encrypt`; set it there. Both discovery adapters accept an optional
`IHostEnvironment` and are no longer sealed.

## Core

### Startup checks

A host that serves an Entity whose removal any caller may reach logs one warning at start that names each
such Entity. It does so in every environment and always starts (ARCH-0157). Declare
`[Access(remove: ...)]` on the Entity to narrow the removal and clear the warning.

`KoanExposureRecord` gains a public `Failed` property. When composition fails to resolve the exposure, the
start check warns that open removals are unknown. Fix the composition failure shown in the facts.

### Redaction

`Redactor.DeIdentify` masks more. It masks unquoted colon forms such as `Authorization: Bearer x` and
`password: hunter2`, standalone `sk-` keys, bearer tokens and JWTs. Compound key names ending in a
credential word (`AdminPassword`, `ApiSecret`, `clientSecretValue`) are masked, and `code`, `key` and
`sas` are exact sensitive keys, so `key=` and `code=` assignments are masked. Colon forms without a
credential word, such as `error code: 404`, are unchanged. Logs, errors and health text show `[redacted]`
in more places, and tests that compare exact messages may need updating.

### Health contributors

Health contributors are tracked by instance, not by name. A later contributor that shares a name with an
earlier one is now subscribed and reported separately instead of skipped, so `/health` may list both.

### Private temp storage

The new `Koan.Core.Security.PrivateTemp` creates spill and extraction files owner-only (0700 or 0600 on
Unix) under a per-account `koan-private-<account>` folder in the temp directory. An existing directory
that grants group or other access is refused with `UnauthorizedAccessException`. It applies to the
transfer journal spool, the DuckDB parquet export (now a per-call scratch directory), the SqliteVec
native extraction and the AI CLI sandbox. Containers or CI that pre-create a world-readable
`koan-private-<user>` directory must remove it or set it to 0700.

## Canon

`CanonAttribute` gains `HoldOnUnion` (default `false`). With `[Canon(HoldOnUnion = true)]`, an arrival
whose match keys resolve to two or more existing canonical records is held (reason Refused, Matching
phase) instead of being unioned automatically. Opt in if unions need review. The `CanonModelRules`
constructor takes a required `holdOnUnion` argument and exposes a `HoldOnUnion` property.

The Canon intake endpoints, single and batch, hold each arrival to the caller's write rows. Refusal is
the gated reason `outside-write-rows`. An arrival is also refused when its match keys resolve to a stored
canonical record the caller's write rows do not reach. Before, only the entity-level admission was
checked. In a batch, one outside item refuses the whole batch before anything is canonized. Callers with
row-constrained write access (scope or owner) receive 403 for records outside their rows, including
merges into other callers' canonical records.

## Jobs

`JobRecord` gains a nullable `AmbientScope`, set from the captured context at creation and null for jobs
submitted with no context.

- A caller with a captured context, such as a tenant, sees and cancels only jobs its own context
  submitted, through status, cancel, query and the `koan_jobs_*` tools. A caller with no context still
  reads across scopes. Existing rows have a null scope, so a context-scoped caller will not see them.
- Type-level trigger singleton work ids are scope-derived when a context is captured, so triggers are per
  context, and older singleton rows are not matched in that context.
- Stored `LastError`, status notes and lifecycle event text pass through `Redactor.DeIdentify`, and the
  Jobs health detail on failure is the generic text "The jobs ledger probe failed; see the host log."
  Anything that parsed raw failure text sees redacted or generic text.
- Account for the new `AmbientScope` field if you own the schema or indexes.

## MCP

**Transport keys.** All three keys are on `Koan:Mcp`.

| Key | Default | Meaning |
|---|---|---|
| `MaxRequestBodyBytes` | `1048576` | A larger POST body gets 413 before it is parsed; a declared Content-Length over the cap is refused unread. |
| `CallTimeoutSeconds` | `120` | A call that runs longer gets 504 and its work is cancelled. Zero or less disables it. |
| `MaxConcurrentCalls` | `0` | Zero means unlimited. When set, a call over the limit gets 429 with `Retry-After: 1`. Read once at start-up. |

Raise `MaxRequestBodyBytes` if clients send messages over 1 MiB, and raise or disable the timeout for
tool calls that run longer than 120 seconds. Clients should handle 413, 429 and 504.

**Host and Origin guard.** The guard checks the Host header before Origin, and applies to every request,
not only those carrying an Origin. A non-loopback Host must be the host of the application's base URL or
the host of an entry in `Koan:Mcp:AllowedOrigins`. Where nothing names the application, Production
refuses the host and lower environments derive it from the request. When `AllowedOrigins` is set and no
base URL is named, an Origin outside the list is refused. The 403 text now says "Host or Origin", and
`OriginAllowed` is public static. In Production, set the base URL or list the public origin or origins in
`Koan:Mcp:AllowedOrigins`; reverse-proxied hosts and custom domains are the usual cases.

**Failure text.** An unexpected exception in an entity tool, search tool, domain verb, AI-work tool or
custom tool dispatched by the MCP handler returns "It failed. Reference `<id>`." instead of the exception
message, and the log carries the exception under that reference. Route-backed custom tools answer a
plain "It failed." with no reference. `StoredValueException`, `UnauthorizedAccessException`,
`NotSupportedException`, `ArgumentException` and `FilterParseException` keep their own messages. Clients
that displayed provider error text should use the reference, and tests that asserted on messages need
updating.

**Partitions.** A tool call that names a `set` is refused for a controller-less `[McpEntity]` or an
`EntityToolset` that declares no `[Partitions]`, with "This address serves no partition" as an invalid
`set` argument. A toolset with `[Partitions("x")]` serves `x`, and controller-backed entities follow their
controller's partitions attribute. AI-work tools follow the same check. Add `[Partitions(...)]` where a
partition must be served, and drop the `set` argument from callers that relied on it being ignored.

**Surface and access.**

- `GET /mcp/health` returns only `{status:"ok"}`; the entities count is gone.
- Over STDIO, the `*For` methods on `McpRpcHandler` are no longer callable by name.
- A domain verb's visibility and gate require the entity gate to admit the action first, and the verb's
  own `[Access]` only narrows that admission where before it replaced it. Check that verbs are not
  relying on their own `[Access]` to open an Entity the entity gate closes.
- Agent field egress folds `[Privileged]`, `[IgnoreStorage]` and `[NotMapped]` across overridden
  properties.

**Explorer.** `Koan:Mcp:Explorer:Enabled`, when unset, means Development only. It used to mean "not
deployed", which left non-container Staging on. When the Explorer is disabled, the console page also
answers 404, in addition to the map and try-it endpoints. Set the key to `true` where Staging or a
container needs it. `POST {route}/explorer/call` refuses a foreign Host or Origin with 403
`origin_not_allowed`, using the transport's guard, so list the origin in `Koan:Mcp:AllowedOrigins` when
try-it is reached through a proxy.

## Media and storage

### Media and storage responses

Every raw media and storage response carries `X-Content-Type-Options: nosniff`. Only raster image, video
and audio types are served inline. SVG is served as declared with `Content-Security-Policy: sandbox;
default-src 'none'`. Every other type, including `text/plain` and `application/json`, is served as
`application/octet-stream` with `Content-Disposition: attachment`. A Range end past the object end is
clamped to the last byte. Clients that rendered stored HTML, text or JSON inline now download it; serve
such content through an application route if inline display is required.

### Storage media controller

`StorageMediaOptions.Public` now defaults to `false`, so cache visibility is private; it was `true`. The
options now bind from `Koan:Media:Web:Storage`, where before nothing bound them. Set
`Koan:Media:Web:Storage:Public=true` to restore public caching of raw-by-key bytes. Where the Entity
declares a read restriction, the row under the key must pass the entity gate for Read. A refusal or an
unknown key answers 404 with `Cache-Control: private`, so a gated Entity's keys 404 for callers who
cannot read the row.

### Render budget keys

Two keys on `Koan:Media:Web`:

| Key | Default | Meaning |
|---|---|---|
| `MaxConcurrentRenders` | the larger of 2 and the processor count | Zero means unlimited. A cache-miss render with no free slot answers 429 with `Retry-After: 1` and body `{limit:maxConcurrentRenders}`. |
| `MaxDerivationsPerSource` | `64` | Zero means no cap. A source at the cap still renders and serves a further variant but does not store it. |

Clients should retry on 429. A new public `MediaRenderGate` is registered as a singleton. `MediaController`
gains an optional constructor argument, and `MediaEntitySource` and `DefaultOverlayResolver` gain optional
`IOptions<MediaWebOptions>` arguments, so subclasses and manual constructions should pass them.

### Stored renders and URL overlays

`MediaDerivation` gains a nullable `SourceHash`. A stored render is served only while the source's content
identity still equals it, and an overwritten source's render row is replaced on store. Old rows with a
null `SourceHash` miss and are re-rendered once; no code change is needed.

`MediaUrlParser` has new constants `MaxOverlayLayers` (4) and `MaxOverlayFontSize` (256). A fifth or later
overlay layer, or a `fontsize` over 256, is ignored, or rejected with 400 when `StrictUnknownParams` is
on. Overlay resolution applies the host's media limits, including `MaxOutputEdge`, to the overlay's own
render.

### SVG and output edge

`MediaPipelineLimits` gains `MaxOutputEdge`, which defaults to 4096, and zero means no cap. An SVG
rasterize target whose width or height exceeds it throws `MediaSourceLimitException("maxOutputEdge")`;
when only one edge is named, the other is derived from the document's aspect ratio first. The existing
`Koan:Media:Web:MaxOutputEdge` key is now passed into the pipeline limits. `SvgValidator` adds
`MaxUseInstances` (512) and `MaxReferenceDepth` (3) and the enum value
`SvgValidationKind.ReferenceBudgetExceeded`. A document that expands to more than 512 `<use>` instances,
or a chain deeper than 3, is refused with `SvgValidationException`. Callers that rasterize large SVGs
through the pipeline directly must raise `MaxOutputEdge` or set it to zero, and code that switches over
`SvgValidationKind` needs the new case.

## AI web

`AiController` runs every chat, stream and embeddings request through the new public `AiCallerBoundary`.

- A chat request is capped by `Koan:AI:Web:MaxOutputTokens` (default `8192`; a request that omits it or
  asks for more runs with the cap). A chat request whose message text exceeds `Koan:AI:Web:MaxInputCharacters`
  (default `200000`), or an embeddings request over that many characters in total or over
  `Koan:AI:Web:MaxEmbeddingInputs` inputs (default `256`), answers 413. Zero removes a bound.
- In Production, a caller-chosen `route` and unknown vendor members of `options` are ignored and election
  chooses the source. Set `Koan:AI:Web:AllowCallerRoutingInProduction` to `true` to consent. Outside
  Production both are honoured with a one-time notice.
- A model name that reads as a command-line switch answers 400.
- The model-management actions are marked for the model-management gate, which `EnableModelManagement` and
  `ModelManagementPolicy` already govern.
- The describe response no longer returns each route's endpoint, only its state and reason.

Raise the limits for clients that send larger requests, and drop reliance on caller routing in Production.

## AI CLI adapters

On Windows, a `.cmd` or `.bat` shim that does not name a node script is no longer run through `cmd.exe`.
The resolver throws `InvalidOperationException`, which the adapter converts to an
`AdapterFailureException` (Unreachable) with an install remedy, and the probe reports failure. Install
the CLI's native executable, or the npm package whose shim names its script. Image pickup from the CLI
sandbox skips reparse points, symlinks, and hidden and system files.

## Testing

`KoanIntegrationHost` sets `ValidateOnBuild` and `ValidateScopes` to `false` in every environment, so a
host named Development no longer constructs every service at build. Tests must not rely on build-time
validation errors.

## Public API changes

| Change | Adapt |
|---|---|
| `FieldPolicy.Of(PrivilegedAttribute?)` and `FieldPolicy.Of(PrivilegedAttribute?, ServerOwnedAttribute?)` are removed. `FieldPolicy.Resolve(MemberInfo)` stays and delegates to the new `MemberFacts.Of`. | Call `MemberFacts.Of(member).Policy` or `FieldPolicy.Resolve(member)`. |
| `PrivilegedAttribute.EncryptAtRest` is removed. Encryption at rest is being a `ClassifiedAttribute`. | Remove the override. Derive from `ClassifiedAttribute` to encrypt, or from `PrivilegedAttribute` for plaintext. |
| `PrivilegedAttribute`, `ClassifiedAttribute` and the `Pii`, `Phi`, `Pci` and `Secret` attributes allow multiple declarations. | Code that reads one attribute with `GetCustomAttribute` can hit `AmbiguousMatchException`; use `MemberFacts`. |
| `DevAuthOptions` and `AuthOptions.Dev` are removed. | See [Sign-in and dev surfaces](#sign-in-and-dev-surfaces). |
| `TestProviderGate` loses `Magic` and `Verdict`; its constructor is `TestProviderGate(IHostEnvironment)`. `TestProviderOptions.Enabled` is removed. | Update references. |
| `RoleManagementController`, `IdentityAccessController` and `PermissionOverwriteController` (sealed) constructors take `RoleAdministration`. | Update manual constructions. |
| `AccessGateRegistrar.Validate()` takes the `EntityAccessRegistry`. | Update callers of this internal method. |
| `CanonModelRules` constructor takes a required `holdOnUnion`. | Pass the new argument. |
| `DevAuthController` no longer takes `IHostEnvironment` and `IOptions<AuthOptions>`; its constructor is parameterless. | Update manual constructions. |
| `JobsContextPlan` constructor takes a `KoanContextCarrierRegistry` after the `ScopeContextPlan`. | Pass the registry. |
| `MediaEntitySource<TEntity>` constructor takes an optional third parameter, `IOptions<MediaWebOptions>? options`. | No action unless you construct it by hand and want the configured derivation cap. |
| `RabbitMqCommunicationAdapter` constructor requires `IHostEnvironment`. | Pass it when constructing by hand. |
| `KoanContextCarrierException.FailureKind` gains `AdmissionRefused`. | Add a case where you switch over it. |
| `SvgValidationKind` gains `ReferenceBudgetExceeded`. | Add a case where you switch over it. |

New public surface that needs no action: `IHiddenRowProbe` and `SoftDeleted.Find<TEntity,TKey>`
(`Koan.Data.SoftDelete` registers the probe with `TryAddSingleton`, so an application's own registration
wins), `IKoanContextCarrier.Admit`, `KoanContextCarrierRegistry.Admit`, `IAllowClassifiedAiAttribute`,
`MemberFacts`, `AiCallerBoundary`, `RoleAdministration`, `CacheKey.EscapeSegment`, `PrivateTemp`, `MediaRenderGate` and
`AiPromptEgress.MayLeave`.

## New and changed configuration keys

| Key | Default | Area |
|---|---|---|
| `Koan:Discovery:AllowLocalInProduction` | `false` | Discovery and connectors |
| `Koan:Communication:MeshTolerance` | `00:05:00` | Communication |
| `Koan:Communication:AllowUnsignedMesh` | `false` | Communication |
| `Koan:Mcp:MaxRequestBodyBytes` | `1048576` | MCP |
| `Koan:Mcp:CallTimeoutSeconds` | `120` | MCP |
| `Koan:Mcp:MaxConcurrentCalls` | `0` (unlimited) | MCP |
| `Koan:Mcp:Explorer:Enabled` | unset, meaning Development only | MCP |
| `Koan:Media:Web:MaxConcurrentRenders` | larger of 2 and processor count | Media |
| `Koan:Media:Web:MaxDerivationsPerSource` | `64` | Media |
| `Koan:Media:Web:Storage:Public` | `false` (was `true`) | Media |
| `Koan:AI:Web:MaxOutputTokens` | `8192` | AI web |
| `Koan:AI:Web:MaxInputCharacters` | `200000` | AI web |
| `Koan:AI:Web:MaxEmbeddingInputs` | `256` | AI web |
| `Koan:AI:Web:AllowCallerRoutingInProduction` | `false` | AI web |

Removed keys: `Koan:Web:Auth:Dev:Enabled` and `Koan:Web:Auth:TestProvider:Enabled`.
