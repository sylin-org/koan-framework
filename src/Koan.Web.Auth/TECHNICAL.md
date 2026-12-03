# Sylin.Koan.Web.Auth — technical contract

## Ownership

Web Auth owns one host-level authentication plan. Connector modules register immutable `AuthProviderDefinition`
values; application configuration overlays those defaults; `AuthProviderPlan` compiles availability, eligibility,
and default election once, and declares one node per provider in the host's graph (`auth:{id}`, family `auth`, not
required), whose credential is the provider's client secret. The same plan drives scheme seeding, controllers, startup
reporting, composition facts, and the credential-free `IAuthProviderCatalog` projection; each provider's state is its
node's.

Cross-module contracts live in inert `Sylin.Koan.Web.Auth.Abstractions`. Optional modules must reference that assembly
directly instead of depending on functional Web Auth merely to consume a contract.

## Provider rules

- A connector definition is inactive until its provider has explicit configuration, unless the definition declares an
  automatic local provider.
- Explicit configuration outranks automatic providers; then priority and stable provider ID break ties.
- `PreferredProviderId` is required intent: unknown, disabled, unavailable, or incomplete targets stop startup.
- Configuration-only provider IDs are supported because OAuth2/OIDC mechanics belong to Web Auth itself.
- Required OIDC values: `Authority`, `ClientId`, `ClientSecret`.
- Required OAuth2 values: `AuthorizationEndpoint`, `TokenEndpoint`, `UserInfoEndpoint`, `ClientId`, `ClientSecret`.
- Other protocols require one connector-owned `IAuthProtocol` validator plus the named ASP.NET handler. Duplicate
  validator identities and attempted replacement of reserved `oidc`/`oauth2` mechanics stop startup: they are the
  host's composition, not one provider's. An unknown protocol, like missing fields, is the provider's node's verdict.
  Protocol identities are trimmed and compared without case sensitivity.
- What configuration refuses becomes the node's verdict, never a thrown start: a connector that is not available
  (`NotInstalled`), `Enabled=false` (`Disabled`), a definition with no explicit configuration that is not automatic
  (`NotConfigured`, shown as inactive), and missing fields or a validator's corrections (`Misconfigured`).

Provider callbacks use `/auth/{id}/callback`. Relative endpoints and authorities are reserved for the self-hosted local
test provider; deployment providers should use absolute HTTPS endpoints.

The local relative OIDC authority is projected as one logical provider with separate transport addresses: the live
request supplies its public issuer/authorization origin, while `IServerAddressesFeature` supplies its internal
back-channel origin. If no address is bound, the back-channel fails with a correction naming the required binding
instead of attempting an unreachable public hostname.
Local issuer origins use standard URI authority canonicalization so explicit default ports agree with
implicit ones across browser redirects. Canonicalization applies to locally projected issuers only;
external issuers are validated exactly as configured.

## Runtime behavior

`AuthModule.Start` resolves the immutable plan, which declares the provider nodes. Each node's Validate-tier step
(`auth.scheme`) gives it the verdict configuration refused it, or the verdict a connector protocol that declares
`IAuthProtocolReadiness` returns for what composition cannot see, or ensures its ASP.NET scheme, seeded with the client
secret the node's credential holds. OIDC uses
`OpenIdConnectHandler`; OAuth2 uses `OAuthHandler<OAuthOptions>`. Both send their back-channel (discovery, keys, token, userinfo) through
the node's bound client (core 5.5): the node's route is the provider's authority (OIDC) or token endpoint (OAuth2), and
its `HttpProfile` is the definition's `AuthProviderDefinition.Http` or the layer default (30 s, the protocol's secret
query keys and the `DPoP` header never captured, provider bodies never read, 1 MiB per response). The client secret is
the node's credential and travels in the protocol's request body, so the profile names no credential header. A
self-hosted provider (relative endpoints, served by this application) declares no route: its back-channel sends each
relative request at use to the address the host bound (the server's addresses, else `ASPNETCORE_URLS` or
`ASPNETCORE_HTTP(S)_PORTS`) under the request's path base, through a client of the same profile, and its discovery
documents are held for ten minutes per path base. Its node is pending until the host has started, and unreachable,
retried, when the host started without a bound address. An OIDC authority over plain `http` is a
`KoanMagic`: allowed outside Production, and in Production only with `Koan:AllowMagicInProduction=true`; refused, the
provider's node is `Misconfigured` and names both remedies. PKCE, state, correlation, OIDC nonce, issuer,
audience, and signature validation remain owned by maintained ASP.NET handlers. A connector whose issuer needs more
than the one discovery names registers one `IIssuerRule` for its provider: the layer asks it once at seeding and
installs the answer as the issuer validator, null keeping the standard check; two rules for one provider leave its node
`Misconfigured`.

A custom connector registers its `IAuthProtocol`, `AuthProviderDefinition`, and ordinary ASP.NET named scheme in its
module registration phase. Web Auth passes the effective, merged `ProviderOptions` into the protocol validator once
for each active provider. The validator returns an empty list for complete configuration, or secret-free corrective
messages with full configuration paths. It must reject unsupported scope, callback, or other overrides that its
handler cannot honor; it must not perform network I/O or mutate configuration. Inactive, disabled, and unavailable
providers do not undergo protocol validation.

The step preserves a registered scheme, and an eligible route that still lacks one leaves its node unavailable
(`NotInstalled`, retried); a scheme that cannot be built leaves it `Misconfigured`. Merely
declaring a custom `Type` does not implement configuration-only provider IDs: the connector must register each
corresponding scheme. Normalized protocol and merged provider options remain owned by the compiled plan. There is no
second custom protocol startup lifecycle and no per-request protocol discovery.

The challenge controller resolves `return` through `ReturnUrlPolicy.Resolve(HttpContext, …)` before invoking the
named handler, which redirects to `AuthenticationProperties.RedirectUri` without checking it again (SEC-0029): a local
path — one leading `/`, printable ASCII without spaces, a path that after percent-decoding (up to three passes) names no
host and holds no backslash and no `.` or `..` segment, beginning with the application's path base at a segment
boundary — or an absolute URL under an allow-list entry is kept; anything else becomes the default landing,
`ReturnUrl:DefaultPath` under the base path once (`ReturnUrlPolicy.DefaultLanding`), or as it is when it is an absolute
http(s) URL. An allow-list entry is compared as an origin: the parsed URL is http(s) without userinfo, its scheme, host
and port equal the entry's (the host in its IDNA form), each path segment percent-decoded holds no slash, backslash or
control character and is not `.` or `..`, and its path is the entry's path or under it at a segment boundary; the
redirect is built from what was compared (scheme, `IdnHost`, a non-default port, escaped path, query and fragment), so
the browser receives exactly that and the `Location` header is ASCII. An absolute `DefaultPath` lands in the same form. Start validation refuses an
entry that is not an absolute http(s) URL without userinfo, query or fragment (`ReturnUrlPolicy.IsAllowListEntry`) and a
`DefaultPath` that, rooted, is not a local path and is not an allow-listed URL (`ReturnUrlPolicy.AcceptsDefaultPath`).
Logout resolves its `return` the same way, so a refused value lands on the default instead of reaching
`LocalRedirect`. The cookie's login redirect names the page asked for under the base path in its configured spelling:
`UsePathBase` matches the base without regard to case and keeps the request's spelling, so the request's base at the
head of the cookie handler's return is replaced by the configured one, where the authentication cookie applies. The controller also
carries the failure landing named beside `return` (`failure`, a rooted path checked by `SignInFailureReturn.TryAccept`)
in the authentication properties (WEB-0080). `TryAccept` admits only printable ASCII from the characters a path and a
query carry, percent-decodes the path and the query, and refuses a host (`//`), a `.` or `..` segment, a backslash, an
encoded slash or backslash in the path, an encoded control or non-ASCII byte, a fragment and a query that names
`error`; the same rule validates `Koan:Web:Auth:ReturnUrl:FailurePath` at start, so no accepted landing can leave the
base path, carry a second code or fail as a header. `SignInFailureReturn.Redirect` resolves that value, then
`Koan:Web:Auth:ReturnUrl:FailurePath`, under the application's path base exactly once (SEC-0027), and sends the person
there with the
`SignInFailure` code in `error` and `Cache-Control: no-store`; it answers false and leaves the response alone when
nothing is named. The seeded OAuth2 and OIDC handlers ask it from `OnRemoteFailure` and `OnAccessDenied`; a
connector asks it at its own failure sites. Which code a failure gets is one map, `ProtocolFailures`: the protocol's
error codes (`access_denied`, `invalid_grant`, `invalid_client`, `temporarily_unavailable`, …), the maintained
handlers' exceptions, a failed connection and a back-channel failure each mean one `AdapterFailureKind`, and each kind
one `SignInFailure` (a refusal is `access_denied`; an unreachable, slow, limiting or broken provider is
`provider_unreachable`; anything else is `sign_in_failed`). A connector adds its SDK's codes as data
(`ProtocolFailures.With`) and never matches codes itself.
Protocol-specific initiation input is available through the handler's request; the connector owns validation and
must bind any security-relevant value into its protected transaction state rather than trusting callback query
parameters. Custom handlers own their protocol's remote validation, subject mapping, and any token storage, and hand the
login they verified to `LoginArrival.Arrive` with the challenge's properties before signing in. They sign in through
`AuthenticationExtensions.CookieScheme` to retain Koan's cookie lifecycle and rejection semantics. A sign-in a provider's
verified identity makes outside its callback names the provider in `AuthConstants.Items.Provider`, which the cookie's
`OnSigningIn` reads when the path names none and does not keep. A registered scheme proves composition only, not that these
security requirements are implemented.

## Logins and binding

Every verified login arrives at `LoginArrival.Arrive` (SEC-0040) before the cookie is signed in: the seeded OAuth2 and OIDC
handlers' events, and a connector's callback. An ordinary sign-in hands it to `IExternalIdentityStore.Link`, which makes it
arrive as the person it is bound to; a sign-in while someone is signed in replaces the session. A form `POST
/me/connections/{provider}/link` binds instead: it takes `return` and `failure` from the form, reads the cookie, and issues
the provider's challenge with the signed-in person in `AuthConstants.Items.Bind`. It is a POST so that binding never starts
from another site: SEC-0039's guard refuses a cross-site POST that carries a cookie, a `SameSite=Lax` cookie is not sent on
one, and there is no GET to navigate to. A connector that names an account reads it from that form. With nobody signed in
it lands on the failure landing with `sign_in_first`. `ReConsent:ForceOnLink`, on unless an application turns it off, answers
the same for a sign-in older than `ReConsent:MaxAge` (10 minutes): the cookie's `OnSigningIn` stamps when its person signed in
(`AuthConstants.Items.SignedIn`, Unix seconds, from the host's `TimeProvider`), which a sliding renewal keeps, where the
ticket's issue time moves. At the callback the person named must still be the one the cookie signs in, and
`IExternalIdentityStore.Bind` binds the login to the person that principal is; it answers `AnotherPersons` for a login that
is someone else's, and `NotThePerson` for a session that acts as them without being them, which Koan.Identity's
impersonation is. A refusal throws `SignInRefusedException`, carrying its `SignInFailure` and the challenge's properties, so the failure landing
named on the challenge is found though an OAuth2 handler hands its failure event none. `SignInFailureReturn.Refuse` answers
it, and with no landing named it writes Koan's `Problem`, the code as its word and the reason as its sentence (401 for
`sign_in_first`, 409 for `login_taken`); the challenge's own refusals answer the same Problem. The sign-in that follows arrives as
the person, carrying the new login's claims. The in-memory store knows no people, and refuses to bind.

The framework cookie scheme is `Koan.cookie`. Challenge and access-denied responses pass through the discovered
`IKoanAuthFlowHandler` pipeline. JSON/API requests receive the built-in JSON challenge behavior; interactive requests
redirect to the elected provider when one exists.

## Resource edge

`Koan.resource` (`AuthenticationExtensions.ResourceServerScheme`, SEC-0025) is registered with the cookie and stays
inert until `Koan:Web:Auth:ResourceServer:Enabled`; `ResourceServerComposition` then makes it the default authenticate,
challenge and forbid scheme, leaving the default, sign-in and sign-out schemes on `Koan.cookie`. Its
`ForwardDefaultSelector` forwards every operation of a request without a `Bearer` `Authorization` header — none, or
one of another scheme such as a proxy's `Basic` credentials — to the cookie (`ResourceServerHandler.CarriesBearer`,
the scheme compared without case); a request with one is the handler's alone. The handler authenticates through Trust's `KoanBearerResource` for
`ResourceServer:Resource`, else the base URL `KoanWebBaseUrl.Resolve` answers (which refuses a request-derived origin in
Production, WEB-0078), and turns a header that carries no bearer into a failure. Its challenge answers 401 with
`Bearer error="invalid_token"` after a failed authentication and a bare `Bearer` otherwise; its forbid is ASP.NET's 403.
`RejectedBearerFilter`, a global MVC authorization filter, challenges through the same scheme before any controller
action or Razor Page when the header was not accepted, so an anonymous page does not read a rejected agent as a
visitor. It answers only a request that carries a bearer, and skips an action whose endpoint metadata carries
`ResourceServerExemptAttribute`: the dev Test provider's protocol controllers carry it, since they check a token of
their own, and the embedded authorization server's controller carries it, since its endpoints never authenticate by bearer and owe a client their own protocol
answers (a refresh, a registration, a device request, the discovery documents). Endpoints outside MVC — minimal APIs,
`MapRazorComponents`, the MCP edge — get the 401 only when they require an authenticated caller, or answer in their own
terms. A `Resource` that is not an absolute URI refuses the start. The
composition facts carry `koan.auth.resourceserver.enabled` with the resource while it is on.

A path Koan writes for the browser follows one rule (`ApplicationPaths`, SEC-0027): an application-relative, rooted
path gets the application's path base — the configured base URL's, canonical, else the request's — exactly once, even
when the path begins with the path base's own segment. The cookie's login redirect builds its provider challenge URL
that way, the discovery document's `challengeUrl`, the default landing and the failure landing are written that way;
`IAuthProviderCatalog.ChallengePath` stays the application-relative route. `ReturnUrlPolicy.UnderPathBase`, which keeps a
URL that already carries the base, remains only for the self-hosted development provider's own endpoints.

## Lifecycle failure semantics

- bootstrap, sign-in, challenge, and access-denied exceptions propagate;
- validation exceptions reject the principal and are logged;
- an explicit sign-in rejection prevents cookie issuance;
- external identity linkage completes before sign-in and fails closed;
- sign-out handler failures are logged and local sign-out continues.

Handlers are scoped, auto-discovered implementations of `IKoanAuthFlowHandler`, ordered by `Priority` and then full
type name. Framework-contributed and application handlers share one pipeline. Refreshing application-owned role claims
is a flow-handler decision (projecting them onto the request's principal during cookie-principal validation), never a
Web Auth normalization. A cookie is reissued from the ticket the handler read, so what a handler projects onto a request
does not reach the cookie unless it asks to renew. These cookie events do not validate bearer tokens. The built-in
role-list handler applies an allow/revoke JSON file keyed on verified emails at sign-in when
`Koan:Web:Auth:Lifecycle:RoleListFile:FilePath` is configured. At priority 50 it applies revocations after
lower-priority handlers; a later handler can add roles again. Choose ordering deliberately for
application-owned role authority. Implement only the events the module owns; no DI registration is required.

## Provider assertions

`AuthSchemeSeeder` maps sub, name and avatar for every provider, and whether it verified its email; userinfo's
`email_verified` replaces what the id_token said. Roles, permissions and extra claims map only under
`ProviderOptions.MapRolesAndClaims`, and an extra claim never takes a `koan*` type. `ProviderClaimPolicy` then runs once
when a provider's sign-in reaches the cookie, before any flow handler and for every protocol: it stamps
`SignInProof.ProviderSubjectClaim`, replacing anything a provider asserted under that type, removes every role claim
of a provider that has not opted in, and removes `koan:*` roles always. An OIDC id_token's `roles` are role claims
before Koan sees them, which is why this sits at the cookie and not in the userinfo mapping. A sign-in on a path the
provider plan does not know is the application's own and passes untouched.

## Subject standing

`SubjectStandings` is scoped and composes every discovered `ISubjectStandingContributor`, ordered by type name so a
result never rests on registration order: the first inactive answer ends the walk, roles are the union of those
reported, and the first name stands. No contributor knowing the subject answers null. A contributor's failure propagates.

## Inspectability

Startup logs include total providers, eligible providers, default ID, and election reason. Composition facts expose one
observation per provider plus the default election receipt. `IAuthProviderCatalog` deliberately excludes credentials.
The public discovery route returns eligible providers only.

## Unsupported and deferred

- no SAML handler;
- no automatic secret-vault reference resolution;
- no built-in provider-token persistence or refresh-token API for calling third-party APIs;
- no claim that a provider console, callback URI, consent policy, or tenant allow-list can be inferred by Koan.

The embedded authorization server has its own package and contract.
