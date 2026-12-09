---
type: ASSESSMENT
domain: web
title: "Adapter inventory: auth family"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: read-only inventory of five auth connectors and the generic OIDC/OAuth path for ARCH-0151; facts with
    path:line, candidates only, no decisions
---

# Adapter inventory: auth

Method: [README](README.md). Raw reports: `raw/auth-<provider>.md`. Every cell traces to a raw row. Rows a worker
left `UNSURE` are resolved where a repo search settles them (marked †, evidence under the table). Paths are
repo-relative. Abbreviations: `Seeder` = `src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs`, `Plan` =
`src/Koan.Web.Auth/Providers/AuthProviderPlan.cs`, `Def` =
`src/Koan.Web.Auth.Abstractions/Providers/AuthProviderDefinition.cs`, `AS` = `src/Koan.Web.Auth.Server`.

| Provider | Directory | `.cs` lines | Protocol | Handler |
|---|---|---|---|---|
| Google | `src/Connectors/Web/Auth/Google` | 22 | `oidc` | ASP.NET `OpenIdConnectHandler`, seeded by `Seeder` |
| Discord | `src/Connectors/Web/Auth/Discord` | 24 | `oauth2` | ASP.NET `OAuthHandler<OAuthOptions>`, seeded by `Seeder` |
| Microsoft | `src/Connectors/Web/Auth/Microsoft` | 216 | `oidc` | `OpenIdConnectHandler` + `IOidcOptionsContributor` |
| Generic OIDC/OAuth | in `src/Koan.Web.Auth` (11 files, 1,184 lines) | — | `oidc`, `oauth2` | the two ASP.NET handlers above |
| Test | `src/Connectors/Web/Auth/Test` | 1,102 | `oidc` + `oauth2` client side; an OAuth/OIDC **server** of its own | generic path, against its own `/.testoauth` endpoints |
| Atproto | `src/Connectors/Web/Auth/Atproto` | 2,675 | `atproto` (custom `IAuthProtocol`) | own `RemoteAuthenticationHandler` over the CarpaNet SDK |

`src/Connectors/Web/Auth/Oidc` holds **no tracked C# source** (only `bin/` and `obj/`). There is no Oidc connector.
The generic OIDC and OAuth 2.0 provider lives in the shared layer: `Seeder.BuildOidcOptions` (`Seeder:167`) and
`Seeder.BuildOAuthOptions` (`Seeder:98`), selected by `ProviderOptions.Type` (`Seeder:67`, `Seeder:79`). It was given
its own worker and appears as the column **Gen** below.

**The headline facts.**

1. **Google and Discord are pure data.** Each is one `KoanModule` whose `Register` adds one `AuthProviderDefinition`
   (`GoogleAuthModule.cs:12-18`, `DiscordAuthModule.cs:12-20`) and whose `Report` calls `module.Describe(Version)`.
   Everything else — PKCE, state, nonce, token exchange, claims, cookie, failure landing, sign-out — is the shared
   layer or the maintained ASP.NET handler. What each file holds is exactly: id, display name, icon path, authority
   (Google: `https://accounts.google.com`) or three endpoints (Discord: `…/oauth2/authorize`, `…/oauth2/token`,
   `…/users/@me`), scopes, and priority (200 / 150, both equal to the factory defaults at `Def:24`, `Def:52`).
2. **Microsoft adds one thing a definition cannot say:** Entra's multi-tenant issuer rule. ~170 of its 188
   contributor lines are an `IssuerValidator` (`MicrosoftOidcOptionsContributor.cs:24-146`), half of which is
   generic URI and issuer parsing.
3. **Test is a second OAuth server.** About 260 of its lines re-implement what `AS` already ships (code
   issuance and redemption, PKCE verify, client-secret check, discovery document, client-credentials grant), with
   weaker checks: no constant-time comparison, no redirect-URI binding at the token endpoint.
4. **Atproto's 2,675 lines split roughly 1,000 protocol / 1,000 generic / 600 wiring and types.** The protocol part
   (DID and handle resolution, PAR with DPoP, client-metadata document, service-auth JWTs, XRPC) is something only
   AT Protocol needs. The generic part is not PKCE/state/nonce — the SDK and ASP.NET own those — but **session
   persistence infrastructure**: a fleet-wide claim/lease refresh protocol, an LRU client cache, an SSRF-guarded
   bounded HTTP client, a protected pending-state store and an expiry sweep.

## Layer today

Three assemblies. The connector contract is small; most of the 6,988 lines are flow, policy and the embedded
authorization server.

### What a provider must supply

| Supplied by the connector | Path | Who needs it |
|---|---|---|
| `AuthProviderDefinition` singleton (`Id`, `Defaults: ProviderOptions`, `Automatic`, `Available`, `AvailabilityReason`) via `Def.Oidc(...)` or `Def.OAuth2(...)` | `Def:11`, `Def:16`, `Def:43` | every connector |
| Optional `IOidcOptionsContributor.Configure(OpenIdConnectOptions, ProviderOptions)` keyed by `ProviderId` | `src/Koan.Web.Auth/Hosting/IOidcOptionsContributor.cs:10` | Microsoft; no OAuth2 equivalent |
| Optional `IAuthProtocol { Protocol; Validate(id, options) }` plus the connector's own ASP.NET scheme registration | `src/Koan.Web.Auth.Abstractions/Providers/IAuthProtocol.cs:11` | Atproto; `Seeder:87-92` throws if the scheme is missing |
| Optional `IKoanAuthFlowHandler`, `ISubjectStandingContributor` | `src/Koan.Web.Auth.Abstractions/Flow/IKoanAuthFlowHandler.cs:46`, `.../Standing/ISubjectStandingContributor.cs:13` | none of the five connectors |

### What the layer owns

`src/Koan.Web.Auth.Abstractions` (753 lines) — contracts only:

| Type | Path | Offers |
|---|---|---|
| `ProviderOptions` (+ `Merge`, field-wins) | `Options/ProviderOptions.cs:3`, `:36` | The one provider option bag: `Type`, endpoints, `ClientId/Secret`, `Scopes`, `CallbackPath`, `MapRolesAndClaims`, `Priority`, `Enabled` |
| `AuthProviderDefinition`, `AuthProviderProtocols` (`oidc`, `oauth2`) | `Providers/AuthProviderDefinition.cs:11`, `:75` | Connector declaration and its two factories |
| `IAuthProtocol`, `IAuthProviderCatalog`, `AuthProviderInfo` | `Providers/IAuthProtocol.cs:11`, `Providers/IAuthProviderCatalog.cs:7`, `:16` | Custom-protocol validation; read-only provider catalog |
| `IKoanAuthFlowHandler` + `AuthChallenge/AccessDenied/ValidatePrincipal/SignIn/SignOut/Bootstrap` contexts | `Flow/IKoanAuthFlowHandler.cs:46`, `Contributors/*` | Flow hooks for applications and pillars |
| `ExternalIdentity`, `IExternalIdentityStore`, `IUserStore`, `ICurrentUserProjector`, `CurrentUserDto`, `SignInProof` | `Domain/*` | Login record, identity links, `/me` projection, provider-subject and verified-email claims |
| `ISubjectStandingContributor`, `SubjectStanding`, `AuthLifecycleOptions` | `Standing/*`, `Options/AuthLifecycleOptions.cs:7` | Account standing and role-list lifecycle |

`src/Koan.Web.Auth` (3,485 lines) — the client-side engine:

| Type | Path | Offers |
|---|---|---|
| `AuthProviderPlan` | `Plan:10` | Compile definitions + config once: eligibility state and reason (`Plan:99-176`), default election (`Plan:178-210`), required fields per protocol (`Plan:212-242`), custom `IAuthProtocol.Validate` |
| `AuthSchemeSeeder` | `Seeder:39` | Seeds one ASP.NET scheme per eligible route; builds `OAuthOptions` / `OpenIdConnectOptions`; `ApplyClaims` (`Seeder:263`), `Login` → `ExternalIdentity` (`Seeder:303`), `Failed` (`Seeder:332`) |
| `RequestHostOidcConfigurationManager`, `SelfHostedBackchannelHandler`, `ServerAddressResolver` | `src/Koan.Web.Auth/Hosting/*` | Discovery and back-channel for a relative (self-hosted) authority |
| `RequestSchemeAdaptiveCookieBuilder`, `SessionCookieHandler`, `AuthenticationExtensions.CookieScheme` | `Hosting/*`, `Extensions/AuthenticationExtensions.cs:3` | The `Koan.cookie` session and correlation/nonce cookie policy |
| `UserInfoMapper`, `ProviderClaimPolicy` | `Infrastructure/UserInfoMapper.cs:5`, `Infrastructure/ProviderClaimPolicy.cs:16` | Roles/permissions/extra claims from userinfo; provider-qualified subject, reserved-role stripping |
| `LoginArrival`, `SignInFailure`, `SignInFailureReturn`, `SignInRefusedException`, `ReturnUrlPolicy`, `ApplicationPaths` | `Infrastructure/*` | Identity linking at arrival, failure landing, return-URL policy, path-base law |
| `AuthFlowDispatcher`, `JsonChallengeHandler`, `RoleListFileContributor`, `SubjectStandings` | `Flow/*`, `Contributors/*`, `Standing/*` | Flow dispatch and built-in handlers |
| `AuthController`, `DevAuthController`, `DiscoveryController`, `MeController` | `Controllers/*` | `/auth/{id}/challenge`, logout (`AuthController.cs:104`), dev sign-in, provider list, `/me` |
| `ResourceServerHandler`, `ResourceServerComposition`, `RejectedBearerFilter` | `Hosting/*` | Bearer resource-server mode |
| `AuthOptions` and sub-options | `Options/*` | `Koan:Web:Auth`; see unread options in Confidence |

`src/Koan.Web.Auth.Server` (2,750 lines) — an embedded OAuth 2.1 authorization server (for MCP and API clients),
not a provider connector: `OAuthProtocolEndpoints` (698), `WellKnownEndpoints`, `DcrEndpoint`, `DeviceEndpoint`,
`ConsentPage`, `Pkce`, `OpaqueToken`, `LoopbackRedirect`, `FixedWindowRateLimiter`, `RequestHost`, `AppPaths`,
persisted rotating ES256 keys (`Keys/*`), and the Entity artifacts `AuthorizationCode`, `RefreshToken`,
`DeviceCode`, `OAuthClient`, `ConsentRequest`, `RememberedConsent`.

### Where two layers implement the same check

| Check | `AS` | Elsewhere | Difference |
|---|---|---|---|
| PKCE S256 verify | `AS/Protocol/Pkce.cs:22` — ASCII, 43–128 length, `FixedTimeEquals` | Test `TokenController.cs:36-48` | Test: UTF-8, no length check, `string.Equals` |
| Client-secret check | `AS/Protocol/OAuthProtocolEndpoints.cs:550-554` — UTF-8 + `FixedTimeEquals` | Test `TokenController.cs:33`, `:82` | Test: `string.Equals` Ordinal |
| Authorization code | `AS/Protocol/AuthorizationCode.cs:9-16` — Entity, binds client/redirect/challenge/scope, atomic single use | Test `DevTokenStore.cs:31-77` | Test: in-memory, single use by `TryRemove`, **no redirect_uri binding** at redemption |
| Discovery document | `AS/Protocol/WellKnownEndpoints.cs` | Test `OidcDiscoveryController.cs:22-43` | Two hand-built JSON documents, separate field lists |
| Base64url | `AS/Protocol/OpaqueToken.cs` (`Base64Url`) | Test `TokenController.cs:129-134` | Same function, two copies |
| Public origin | `AS/Protocol/RequestHost.cs:20` — option > `KoanWebBaseUrl` > request | `src/Koan.Web.Auth/Hosting/RequestHostOidcConfigurationManager.cs:68-86`; Test `AuthorizeController.cs:111` + `OidcDiscoveryController.cs:27`; Atproto `AtprotoSessions.cs:50-69` | Four resolvers; Test mixes `KoanWebBaseUrl` with raw `Request.PathBase` |
| Path base | `AS/Protocol/AppPaths.cs:31` delegates to `ApplicationPaths.Under` | — | Shared and used (good) |
| Rate limiting | `AS/Protocol/FixedWindowRateLimiter.cs:12`, used by consent and DCR | `src/Koan.Web.Auth/Options/RateLimitOptions.cs` | Client side declares limits nothing reads |
| Token signing | `AS` persisted rotating ES256 (`Keys/PersistedIssuerKeyStore.cs:24`) | Test `JwtTokenService.cs:30` on shared `EcdsaKeyRing` | Test key is per process, never persisted |
| Redirect-URI admission | `AS/Protocol/LoopbackRedirect.cs:11` (DCR, loopback only) | Test `AuthorizeController.cs:67-102` allow-list | Test: empty allow-list admits any `/auth/*/callback` |

## Matrix

Columns: **Goo** Google, **Dis** Discord, **MS** Microsoft, **Gen** generic OIDC/OAuth in the layer, **Tst** Test,
**AT** Atproto. Line counts in `OWN(n)`.

### A. Shape

| Q | Goo | Dis | MS | Gen | Tst | AT |
|---|---|---|---|---|---|---|
| A1 types > 100 lines | none | none | `MicrosoftOidcOptionsContributor` 188 | `Seeder` 375, `Plan` 256, `RequestHostOidcConfigurationManager` 131 | `JwtTokenService` 226, `AuthorizeController` 178, `DevTokenStore` 142, `TestAuthModule` 141, `TokenController` 136 | `AtprotoSessions` 693, `AtprotoSessionStore` 228, `AtprotoHttp` 207, `AtprotoServiceAuth` 203, `ClientCache` 142, `AtprotoAuthModule` 113, `AtprotoAuthenticationHandler` 106 |
| A2 main type / base | `KoanModule` | `KoanModule` | `KoanModule` + contributor | static seeder; ASP.NET handlers | `KoanModule` + MVC controllers | `KoanModule`; `RemoteAuthenticationHandler` |
| A3 Koan interfaces | — | — | `IOidcOptionsContributor` | `IAuthProviderCatalog` | — | `IAuthProtocol`, `IApplicationUrlRule` (+ SDK `IOAuthStateStore`, `IOAuthSessionStore`, `IDnsResolver`) |
| A4 capability by value | definition only | definition only | definition only | `Type` string | two definitions; `Automatic`/`Available` = `IsActive`; MCP tool `auth.providers.test` | definition (`Type="atproto"`); consumes `DataCaps.Write.ConditionalReplace/InsertOnly/ConditionalDelete` |

### E. Schema and lifecycle

| Q | Goo | Dis | MS | Gen | Tst | AT |
|---|---|---|---|---|---|---|
| E1 provisioning | N/A | N/A | N/A | `OWN(53)` scheme seeding at `AuthModule.Start` | N/A (keyring at construction) | `SHARED(Entity)` two `[FrameworkEntity]` rows; Start refuses a store without ConditionalReplace |
| E2 indexes | N/A | N/A | N/A | N/A | N/A | `SHARED([Index])` on `ExpiresAt` |
| E3 validation | N/A | N/A | N/A | `OWN(68)` `Plan` required fields + `IAuthProtocol.Validate` | N/A | `MIX` capability check only; `AtprotoProtocol.Validate` ~75 |
| E4 health | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT | ABSENT |
| E5 caches | ABSENT | ABSENT | ABSENT | `OWN(15)` config manager per back-channel base | `OWN(45)` unbounded code/token dictionaries, swept on lookup | `OWN(142)` LRU client cache (1024); DNS cache; **no** AS-metadata cache (`TimeSpan.Zero`) |
| E6 client / retry | ASP.NET default † | `SHARED(Seeder.BuildOAuthOptions)` back-channel wrapper | ASP.NET default | `MIX` `SelfHostedBackchannelHandler`; no retry | ABSENT (no outbound) | `OWN(75)` own `SocketsHttpHandler`, SSRF guard, one DPoP-nonce retry |

### F. Cross-cutting

| Q | Goo | Dis | MS | Gen | Tst | AT |
|---|---|---|---|---|---|---|
| F1 ambient reads | ABSENT | ABSENT | ABSENT | `MIX` request host/path base + `KoanWebBaseUrl` | `MIX` `KoanWebBaseUrl` + raw `Request.PathBase` | `OWN(3)` `IHttpContextAccessor` for base URL; rows `IAmbientExempt` |
| F2 claims / protection | `SHARED(ApplyClaims)` | `SHARED(ApplyClaims)` | ABSENT | `MIX` `ProviderClaimPolicy` | `SHARED(ResourceServerExempt)` | `OWN(30)` Data Protection of grant and state; SHA-256 row ids |
| F3 serialization | `SHARED` `JsonNode.Parse` | `SHARED` | N/A | `OWN(10)` | ABSENT | default STJ on SDK types |
| F4 failure mapping | `SHARED(Seeder.Failed)` | `SHARED(Seeder.Failed)` | `OWN(2)` `SecurityTokenInvalidIssuerException` | `OWN(29)` `Failed` | `OWN(20)` OAuth JSON / plain-text errors | `OWN(55)` `Classified` → `AtprotoSignInException(SignInFailure)`; SDK error codes |
| F5 options | `SHARED(Def.Oidc)` | `SHARED(Plan.Compile)` | `SHARED(Def.Oidc)`; `config` arg unused | `OWN(236)` options build | `SHARED(AddKoanOptions)` `Koan:Web:Auth:TestProvider` | `SHARED(AddKoanOptions)` `Koan:Web:Auth:Atproto` + provider section; client id derived (`OWN(75)`) |
| F6 logs / facts | `Describe(Version)` | `Describe(Version)` | `Describe(Version)`; issuer and tid in exception text | debug per scheme, no secrets | provenance; **logs authorization code at debug** (`TokenController.cs:35`) | failure code and type only; DID logged |
| F7 environment | ABSENT | ABSENT | ABSENT | `OWN(6)` `ASPNETCORE_URLS/HTTP(S)_PORTS` (`Seeder:351`) | `SHARED(KoanEnv.Gate.DevelopmentOnly)` | `SHARED(KoanEnv.Gate.DevelopmentOnly)` ×5 |

### W. Auth

| Q | Goo | Dis | MS | Gen | Tst | AT |
|---|---|---|---|---|---|---|
| W1 flow start | `SHARED(Seeder.BuildOidcOptions)` code+PKCE | `SHARED(Seeder.BuildOAuthOptions)` PKCE (`Seeder:111`) | `SHARED` | `MIX` options + `OnRedirectTo*` events; state/nonce by ASP.NET | `OWN(30)` server side: receives state/nonce/challenge | `MIX` SDK PKCE/state/DPoP/PAR (handle path); `OWN(65)` hand-built server-first PAR |
| W2 token validation | ASP.NET handler † | exchange only; no id_token † | `MIX` own `IssuerValidator` ~70 | ASP.NET handler † | `OWN(50)` issue side; non-constant-time compares | `SHARED(CarpaNet.CallbackAsync)` † + own `iss`/DID/PDS binding; `OWN(171)` service-auth JWT + multikey verify |
| W3 claims | `SHARED(Seeder.ApplyClaims)` | `SHARED(Seeder.ApplyClaims)` (`id`, `username`, `avatar`) | ABSENT | `OWN(102)` | `OWN(55)` `ParseExtras` → userinfo | `OWN(10)` DID as subject, handle as name; `SHARED(LoginArrival.Arrive)` |
| W4 metadata | ASP.NET discovery † | N/A (fixed endpoints) | `SHARED` | `MIX` own manager for relative authority | `OWN(22)` serves discovery per request | `MIX` SDK resolver + own consistency checks; `OWN(27)` serves client metadata |
| W5 secrets, redirect | `SHARED(BuildOidcOptions)` | `SHARED(BuildOAuthOptions)` | `SHARED` | `MIX` `CallbackPath = /auth/{id}/callback` fixed | `MIX` default secret `test-secret` in source | public client; `ClientSecret` rejected; redirect derived from client id |
| W6 session | `SHARED` cookie; `SaveTokens=false`; `SHARED(AuthController.Logout)` | `SHARED` cookie; `SaveTokens` default | `SHARED` | `MIX` | `OWN(15)` unsigned persona cookie `_tp_user` | `MIX` cookie shared; `OWN(155)` grant row, refresh-ahead lease, revoke on disconnect |
| W7 failure | `SHARED(Seeder.Failed)` | `SHARED(Seeder.Failed)` | `MIX` | `OWN(29)` | `OWN(20)` | `MIX` `SignInFailureReturn` + own HTML / JSON 400 |
| W8 environment gate | ABSENT (not needed) | ABSENT | ABSENT | ABSENT | `MIX` `IsActive = Enabled ∥ DevelopmentOnly`; endpoints 404 when inactive | `SHARED(DevelopmentOnly)` on dev origins and dev PLC only |

† Outside the repository: the work happens inside ASP.NET `OpenIdConnectHandler` / `OAuthHandler` or the CarpaNet
SDK, which workers were not asked to read. The rows are external `SHARED`, not adapter code. Whether those
compare state or nonce in constant time is not established by this inventory (Google W2, Discord W2b, Gen W2,
Atproto W2; Google E6, W4).

## Same question, different meaning

| Question | Behaviour A | Behaviour B |
|---|---|---|
| Correlation cookie path | Generic: broadened to the app root, scheme-adaptive (`Seeder:196-197`, `RequestSchemeAdaptiveCookieBuilder`) | Atproto: scoped to the callback path, `SameSite=Lax`, `SecurePolicy` by env gate (`AtprotoAuthModule.cs:61-64`, `:83`) |
| `CallbackPath` option | Generic: ignored; always `/auth/{id}/callback` (`Seeder:110`, `:189`) | Atproto: honoured only if equal to its constant, else rejected (`AtprotoProtocol.cs:22`) |
| Remote failure with no landing named | Generic: ASP.NET's own answer stands (`Seeder:338`) | Atproto: JSON `400 atproto_authentication_failed` (`AtprotoAuthModule.cs:73-74`) |
| `SaveTokens` | OIDC: `false` explicitly (`Seeder:188`) | OAuth2: not set, ASP.NET default (`Seeder:98-111`); Atproto keeps the grant in its own row |
| Subject claim | Generic: `sub` else `id` from userinfo, missing → throw (`Seeder:265-272`) | Atproto: DID from token set (`AtprotoSessions.cs:88`); Test: `sub = email` (`UserInfoController.cs:28`) |
| `ExternalIdentity.ProviderKeyHash` | Generic: SHA-256 of subject (`Seeder:316`) | Atproto: SHA-256 of DID, own builder (`AtprotoSessions.cs:99-102`) — same rule, two copies |
| Issuer validation | Google/Generic: handler default | Microsoft: own multi-tenant rule (`MicrosoftOidcOptionsContributor.cs:47-104`); an earlier `IssuerValidator` silently wins (`:24-25`) |
| Production presence of a dev-only surface | Test: registered in every environment, 404 per request; `Enabled=true` exposes it in Production (`TestProviderOptions.cs:10`, `:44`) | Atproto: provider live in Production; only dev origins/PLC refused (`AtprotoProtocol.cs:28`). Gate doc asks for absence (`src/Koan.Core/KoanEnvGate.cs:180-183`) |
| `RequireHttpsMetadata` | Generic: `false` for any non-https absolute authority, no env check (`Seeder:181`) | Atproto: https-only validation outside Development (`AtprotoProtocol.cs:18-52`) |

## Offered and not used

| Shared type | Used by | Implemented again by |
|---|---|---|
| `AS` `Pkce.VerifyS256`, `OpaqueToken.Base64Url` (internal) | `AS` | Test `TokenController.cs:36-48`, `:129-134` |
| `AS` `AuthorizationCode` / `WellKnownEndpoints` / client-secret compare | `AS` | Test `DevTokenStore`, `OidcDiscoveryController`, `TokenController` |
| `RequestSchemeAdaptiveCookieBuilder` (internal) | Generic | Atproto cookie settings (`AtprotoAuthModule.cs:61-64`, `:83`) |
| `Seeder.Login` → `ExternalIdentity` (private) | Generic | Atproto `AtprotoSessions.cs:88-104` |
| `Seeder.Failed` (private) | Generic | Atproto `OnRemoteFailure` (`AtprotoAuthModule.cs:68-75`) |
| `AS` `RequestHost.Root` / `KoanWebBaseUrl` | `AS`, Atproto | Test raw `Request.PathBase` (`OidcDiscoveryController.cs:27`) |
| `LoginArrival`, `SignInFailureReturn`, `KoanEnv.Gate` | Generic, Atproto, Test | — (adopted everywhere they apply) |

Most offered types are `internal` or `private` to `Koan.Web.Auth`/`AS`, so a connector cannot call them today.

## Irreducible per adapter

- **Google** — id `google`, `https://accounts.google.com`, scopes `openid email profile`, icon, display name.
- **Discord** — three endpoints (`discord.com/api/oauth2/authorize`, `/oauth2/token`, `/users/@me`), scopes
  `identify email`, icon, display name; userinfo keys `id`/`username`/`avatar` (already in `ApplyClaims`).
- **Microsoft** — authority `login.microsoftonline.com/common/v2.0`; the consumers tenant GUID; the
  `common`/`organizations`/`consumers` segment policy; `tid` claim to issuer-segment match
  (`MicrosoftOidcOptionsContributor.cs:16`, `:37-39`, `:74-104`).
- **Generic** — the ASP.NET options vocabulary and event wiring (`Seeder:98-111`, `:127-162`, `:176-191`,
  `:224-247`); Kestrel bind-string parsing for a self-hosted authority (`ServerAddressResolver.cs:61-90`).
- **Test** — `/.testoauth` routes; persona cookie and login page; `roles`/`perms`/`claim.*` query vocabulary and
  caps; simulator identity shape (`sub=email`, `email_verified=true`); default client and audience strings.
- **Atproto** — DID/handle resolution with reverse binding and DNS TXT (`AtprotoSessions.cs:113-152`,
  `AtprotoDns.cs`); PDS → authorization-server discovery with entryway fallback (`:144-150`, `:206-221`); PAR with
  `dpop_jkt` and DPoP-nonce retry (`:224-260`); client-metadata document and client-id derivation including the
  localhost profile (`AtprotoClientIdentity.cs:28-72`, `AtprotoMetadataController.cs`); RFC 9207 `iss` and
  DID/PDS/issuer binding (`:337-338`); `atproto` scope ceiling (`:271-296`); XRPC send and revoke with DPoP
  (`:543-576`, `:622-646`); service-auth JWT semantics `lxm`/`aud`/ES256K (`AtprotoServiceAuth.cs:134-194`);
  multikey decode and low-S verify (`AtprotoSigningKey.cs:38-77`); repo record NSIDs (`AtprotoRepository.cs:83-114`).
  About 1,000 lines.

## Atproto: protocol versus re-implementation

| Concern | Who does it | Lines |
|---|---|---|
| PKCE, state, DPoP key, PAR (handle path) | CarpaNet SDK | 0 own |
| PKCE and state (server-first path) | SDK helpers `Pkce.Generate/GenerateState`, own PAR POST | ~65 own |
| Code exchange, DPoP binding, PKCE verifier | CarpaNet `CallbackAsync` | 0 own |
| Correlation cookie, properties protection | ASP.NET `RemoteAuthenticationHandler` | ~28 own wiring |
| OIDC nonce, id_token, JWKS | not in AT Protocol | N/A |
| Cookie session | shared `Koan.cookie` | 0 own |
| Identity link | shared `LoginArrival.Arrive` | 0 own |
| **Generic, re-implemented** | | |
| Fleet-wide refresh claim/lease, CAS commit, retry | own (`AtprotoSessions.cs:380-521`, `SessionClaim.cs`, store `:101-127`, `:176-206`) | ~230 |
| SSRF-guarded HTTP + bounded responses | own (`AtprotoHttp.cs:26-206`) | ~145 |
| LRU client cache with rent/lease/retire | own (`ClientCache.cs`) | ~130 |
| Pending-state store (protect, TTL, consume once, hashed key) + expiry sweep | own (`AtprotoSessionStore.cs:27-68`, `:130-174`, `StorageKeys.cs`, `AtprotoSessionSweep.cs`) | ~150 |
| Option and URL validation | own (`AtprotoProtocol.cs:18-93`) | ~75 |
| Generic JWT time/size/duplicate-claim checks | own (`AtprotoServiceAuth.cs:134-174`, `:196-202`) | ~50 |
| Failure classification and pages; principal/identity builder; base-URL derivation | own | ~70 |

## Candidates

Observations for the consultant, tagged with ARCH-0151 vocabulary. Not decisions.

| # | Tag | Candidate | Adapters |
|---|---|---|---|
| 1 | mandate | A connector declares a provider only through `AuthProviderDefinition`; the layer owns scheme, PKCE, callback path, cookie, claims, failure landing (today's shape for three of five) | Google, Discord, Microsoft |
| 2 | capability | Issuer-validation contribution as an interface (today `IOidcOptionsContributor` hands over the whole `OpenIdConnectOptions`) | Microsoft |
| 3 | contribution point | OAuth2 has no contributor equivalent of `IOidcOptionsContributor`; userinfo key mapping is hard-coded in `ApplyClaims` | Discord, Generic |
| 4 | tool | One `ExternalIdentity` / principal builder (subject, `ProviderKeyHash`) callable by custom-protocol connectors | Generic, Atproto |
| 5 | tool | One remote-failure answer (`Seeder.Failed`) and one correlation-cookie policy, public to custom handlers | Generic, Atproto |
| 6 | tool | Test simulator built on `AS` primitives (`Pkce`, `AuthorizationCode`, constant-time compare, `WellKnownEndpoints`, `OpaqueToken`) instead of its own | Test |
| 7 | mandate | Secrets, PKCE verifiers and codes compared in constant time | Test (and `AS` already) |
| 8 | mandate | Token endpoint binds `redirect_uri` to the authorization request | Test |
| 9 | mandate | One public-origin resolver for every auth surface (`RequestHost`, OIDC config manager, Test, Atproto) | all |
| 10 | tool | Persisted grant store for a connector that keeps upstream tokens: protected row, CAS commit, fleet refresh lease, expiry sweep | Atproto (future token-keeping connectors) |
| 11 | tool | Outbound HTTP client with SSRF guard, response-size bounds and timeout for user-directed endpoints | Atproto |
| 12 | tool | Bounded LRU with lease/dispose | Atproto (cf. data-family client caches) |
| 13 | init step | Custom-protocol connector registers its scheme; layer verifies at seeding (`Seeder:87-92`) — today a throw, not a fact | Atproto |
| 14 | mandate | A dev-only provider is absent from the production graph, per `KoanEnvGate` doc | Test |
| 15 | init step | Discovery/metadata caching policy declared once (Atproto fetches every sign-in; ASP.NET caches) | Atproto, Generic |
| 16 | capability | Token persistence and refresh (`SaveTokens`, refresh-ahead) as a declared capability, not a per-handler default | Generic, Atproto |

## Spec adoption

There is **no shared auth spec kit**: no abstract spec base under `tests/Suites/Auth`, `tests/Koan.Web.Auth.Tests`
or `tests/Koan.Web.Auth.Atproto.Tests` (one search for `abstract class *Spec|Base|Kit`; the only hits are
path-base fixtures in the `AS` suite). `tests/Suites/Web` holds no auth-provider specs (its `Auth` hits are
entity authorization hooks). Two auth test projects sit outside `tests/Suites` (`tests/Koan.Web.Auth.Tests`,
`tests/Koan.Web.Auth.Atproto.Tests`), both in `Koan.sln`.

| Project | Covers | Google | Discord | Microsoft | Gen | Test | Atproto |
|---|---|---|---|---|---|---|---|
| `tests/Koan.Web.Auth.Tests` (13 files) | `Seeder`, `Plan`, dispatcher, cookie builder, return URL, server-address, failure return | definition only (`ExternalConnectorDefinitionTests.cs`) | definition only | `MicrosoftOidcOptionsContributorTests.cs` (9) | ✓ unit | `JwtTokenServiceTests.cs` (2) | |
| `tests/Suites/Auth/Koan.Web.Auth.Integration.Tests` (23) | real host flows, engine swap, failure landing, custom protocol probe | | | | ✓ | ✓ (references Test connector) | |
| `tests/Suites/Auth/Koan.Web.Auth.Server.IntegrationTests` (50) | `AS` only | | | | | | |
| `tests/Suites/Auth/Koan.Web.Auth.Server.Tenancy.Tests` (2) | `AS` tenancy | | | | | | |
| `tests/Koan.Web.Auth.Atproto.Tests` (17) | protocol guards, client cache, service auth, sessions, store faults | | | | | | ✓ own |
| `tests/Suites/Integration/Identity/Koan.Identity.Logins.Tests` | `AtprotoLoginSpec.cs` | | | | | | ✓ |

No provider runs a shared flow spec; Google and Discord are tested only as definitions, and no test drives the
OAuth2 seeded path against a live endpoint other than the Test simulator.

## Confidence

- **Spot checks:** three rows per report, 18 in all, each from a different section; all matched source.
  Microsoft A4, W2, F5 (`MicrosoftAuthModule.cs:16-22`, `MicrosoftOidcOptionsContributor.cs:20-44`); Discord A2,
  W3, W8 (`Seeder:263-300`, `Plan:115-127`); Google F5, W1, W6 (`Def:16-38`, `Seeder:184-189`,
  `AuthController.cs:107`); Test W8, W2, E5 (`TestProviderOptions.cs:44`, `DevTokenStore.cs:62-77`, `:120-126`);
  Atproto E5, F7, W1 (`AtprotoSessions.cs:144`, `AtprotoHttp.cs:37`, `AtprotoSessions.cs:198-245`) plus A3; Gen W1,
  E3, G3 (`Seeder:111`/`:187`, `Plan:212-242`, `ProviderOptions.cs:41`).
- **Redone:** none.
- **Resolved by the manager:** Test F6 — no code in `src/Koan.Web.Auth` or the Test connector publishes
  `ClientSecret` to facts or logs (grep for `ClientSecret`; `AuthCompositionFacts.cs:16-18` records config key
  names only).
- **Remaining `UNSURE` (all external, †):** Google E6, W2, W4; Discord W2b; Gen W2; Atproto W2 — constant-time
  state/nonce comparison, discovery caching and back-channel lifetime inside ASP.NET handlers or CarpaNet.
- **Layer facts found while mapping (not defects analysis):** `AuthOptions.Bff`, `RateLimit`, `Tokens`,
  `ReConsent` have no reader outside `Options/` (grep); `ProviderOptions.CallbackPath` is merged
  (`ProviderOptions.cs:48`) but never read by `Seeder`; `ProviderOptions.Merge` ANDs `Enabled`, so configuration
  cannot re-enable a disabled default (`ProviderOptions.cs:41`); `ProviderClaimPolicy.Apply` runs only when
  `AuthFlowDispatcher` is registered (`src/Koan.Web.Auth/Extensions/ServiceCollectionExtensions.cs:190-194`);
  Test's `JwtSigningKey`, `JwtAlgorithm="HS256"`, `DefaultRoles`, `PersistPersona` have no reader
  (`TestProviderOptions.cs:23-29`); Atproto `Constants.PdsServiceType` is unused (`Constants.cs:17`).
