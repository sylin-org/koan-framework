Generic OIDC/OAuth (in shared layer `src/Koan.Web.Auth`), no connector source
Files (11 .cs, 1184 lines): src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs (375), Hosting/RequestHostOidcConfigurationManager.cs (131), Hosting/IOidcOptionsContributor.cs (14), Hosting/SelfHostedBackchannelHandler.cs (52), Hosting/ServerAddressResolver.cs (99), Infrastructure/UserInfoMapper.cs (64), Infrastructure/ProviderClaimPolicy.cs (38), Providers/AuthProviderPlan.cs (256), src/Koan.Web.Auth.Abstractions/Providers/AuthProviderDefinition.cs (79), Options/ProviderOptions.cs (54), Providers/IAuthProtocol.cs (22). Connector source dir src/Connectors/Web/Auth/Oidc holds only bin/obj.

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(375) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:39 | `AuthSchemeSeeder`, static internal class; no base, no interfaces. |
| A1 | OWN(256) | src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:10 | `AuthProviderPlan`, sealed; implements `IAuthProviderCatalog`. Record `AuthProviderRoute` at :256. |
| A1 | OWN(131) | src/Koan.Web.Auth/Hosting/RequestHostOidcConfigurationManager.cs:23 | sealed; implements `IConfigurationManager<OpenIdConnectConfiguration>`. Other types in the set are under 100 lines. |
| A2 | SHARED(OAuthHandler, OpenIdConnectHandler) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:77 | Seeder is static, no base, overrides nothing. Registers ASP.NET scheme types; Koan adds no handler base class. |
| A3 | OWN(256) | src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:10 | Implements Koan `IAuthProviderCatalog`. Consumes `IAuthProtocol` and `IOidcOptionsContributor`; implements neither. |
| A4 | ABSENT | src/Koan.Web.Auth.Abstractions/Options/ProviderOptions.cs:6 | No `Supports*` property or capability flag in the set. Protocol is a string: `Type` = `oidc` or `oauth2`. |
| E1 | OWN(53) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:44 | Runs at startup from `AuthModule.Start` (src/Koan.Web.Auth/Initialization/AuthModule.cs:36). One ASP.NET scheme per eligible route. |
| E2 | N/A | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:44 | No store, no index. |
| E3 | OWN(68) | src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:115 | Composition-time checks, no I/O: required fields per protocol (:212-242) throw; custom `IAuthProtocol.Validate` corrections throw (:129-139). |
| E4 | ABSENT | src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:99 | No health check in the named files (grep). Plan summary is logged once at startup. |
| E5 | OWN(15) | src/Koan.Web.Auth/Hosting/RequestHostOidcConfigurationManager.cs:88 | Caches one `ConfigurationManager` per backchannel base; rebuilt when the base changes. `AuthProviderPlan._routes` is built once, immutable (:12, :67). |
| E6 | MIX | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:113 | Wraps ASP.NET's default `HttpClientHandler` in own `SelfHostedBackchannelHandler` (52 lines). No retry or pooling code here. |
| F1 | MIX | src/Koan.Web.Auth/Hosting/RequestHostOidcConfigurationManager.cs:68 | Reads request scheme, host and PathBase per challenge, and `SHARED(KoanWebBaseUrl.Resolve)`. No tenant or partition scoping. |
| F2 | MIX | src/Koan.Web.Auth/Infrastructure/ProviderClaimPolicy.cs:18 | Own policy: stamps provider-qualified subject, drops provider roles unless `MapRolesAndClaims`, drops reserved roles. Uses SHARED `SignInProof`, `AuthSubject`. |
| F3 | OWN(10) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:149 | Userinfo parsed with `JsonNode.Parse`; OIDC keeps raw `RootElement` text. No converters or serializer options here. |
| F4 | OWN(29) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:332 | `Failed`: `SignInRefusedException` to `SignInFailureReturn`, other failures to named landing. No exception-message matching. |
| F5 | OWN(236) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:98 | Builds ASP.NET options from `ProviderOptions` (:98-255). Eligibility in AuthProviderPlan.cs:99-176. "auto" = `Automatic` flag (AuthProviderPlan.cs:125). |
| F6 | OWN(9) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:94 | Debug log per seeded scheme (protocol, provider id). Missing-field errors name fields, not values (AuthProviderPlan.cs:148). No secret or userinfo body logged. |
| F7 | OWN(6) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:351 | Reads `ASPNETCORE_URLS`, `ASPNETCORE_HTTPS_PORTS`, `ASPNETCORE_HTTP_PORTS` (also :371-373). No IsDevelopment or IsProduction in the set. |
| W1 | MIX | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:105 | OIDC: ResponseType "code" (:184), UsePkce (:187), nonce cookie (:197), prompt via OnRedirectToIdentityProvider. OAuth2: UsePkce (:111), redirect in OnRedirectToAuthorizationEndpoint. State and nonce by SHARED handler. |
| W2 | UNSURE | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:232 | OIDC: id_token checks in SHARED(OpenIdConnectHandler), not read; ValidateIssuer and ValidateAudience unset here. OAuth2: code exchange only. Constant-time compare not established. |
| W3 | OWN(102) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:263 | Same for both protocols: sub/id, name, avatar, email_verified from userinfo. Roles, permissions, claims only if `MapRolesAndClaims`; `koan*` claims dropped (:298). |
| W4 | MIX | src/Koan.Web.Auth/Hosting/RequestHostOidcConfigurationManager.cs:95 | OIDC absolute authority: SHARED default ConfigurationManager. Relative authority: own manager, cached per base (:88). OAuth2: no discovery; endpoints from config. |
| W5 | MIX | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:110 | CallbackPath `/auth/{id}/callback` for both (:110, :189). ClientSecret read from config (:109, :183); no secret store. Redirect under PathBase (:131). |
| W6 | MIX | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:102 | SignInScheme = `Koan.cookie` for both (AuthenticationExtensions.cs:10). OIDC SaveTokens=false (:188). OAuth2 SaveTokens not set here. Refresh and sign-out absent from the set. |
| W7 | OWN(29) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:332 | Same `Failed` handler for both (:157, :242). Non-2xx userinfo throws via EnsureSuccessStatusCode (:147); body not logged. |
| W8 | ABSENT | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:44 | No environment gate in the set. The simulator gate is in the Test connector: src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:114. |

## G1. Store-specific spelling (protocol-specific)

- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:98-111: OAuthOptions property set (endpoints, CallbackPath, UsePkce).
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:127-162: OAuthEvents (OnRedirectToAuthorizationEndpoint, OnCreatingTicket, OnRemoteFailure, OnAccessDenied).
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:176-191: OpenIdConnectOptions (ResponseType, ResponseMode, RequireHttpsMetadata, GetClaimsFromUserInfoEndpoint).
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:224-247: OpenIdConnectEvents (OnRedirectToIdentityProvider, OnUserInformationReceived).
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:53-54: OAuthPostConfigureOptions and OpenIdConnectPostConfigureOptions.
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:113-115: OAuth BackchannelHttpHandler wrapper.
- src/Koan.Web.Auth/Hosting/RequestHostOidcConfigurationManager.cs:95-98: ConfigurationManager, OpenIdConnectConfigurationRetriever, HttpDocumentRetriever.
- src/Koan.Web.Auth/Hosting/RequestHostOidcConfigurationManager.cs:104-120: clones OpenIdConnectConfiguration, copies SigningKeys.
- src/Koan.Web.Auth/Hosting/SelfHostedBackchannelHandler.cs:25-51: rewrites RequestUri per outgoing request.
- src/Koan.Web.Auth/Hosting/ServerAddressResolver.cs:61-90: parses Kestrel bind syntax (`+`, `*`, `[::]`).
- src/Koan.Web.Auth/Infrastructure/ProviderClaimPolicy.cs:24-37: ClaimTypes.Role, RoleClaimType.
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:316: SHA-256 of subject for ProviderKeyHash.

## G2. Generic logic

- src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:99-176: eligibility compile (state, reason, correction), about 78 lines.
- src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:178-210: default election: explicit, then priority, then id.
- src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:212-242: required-field validation per protocol, about 31 lines.
- src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:36-65: catalog compile and config overlay.
- src/Koan.Web.Auth.Abstractions/Options/ProviderOptions.cs:36-52: field-wins merge.
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:263-300: claim application, about 38 lines.
- src/Koan.Web.Auth/Infrastructure/UserInfoMapper.cs:8-54: roles, permissions, claims with case-insensitive distinct, about 47 lines.
- src/Koan.Web.Auth/Hosting/ServerAddressResolver.cs:25-54: base-URL fallback chain (URLS, then HTTPS and HTTP ports).
- src/Koan.Web.Auth/Hosting/RequestHostOidcConfigurationManager.cs:88-102: rebuild-on-change cache, about 15 lines.
- src/Koan.Web.Auth/Hosting/RequestHostOidcConfigurationManager.cs:68-86: public base and backchannel base resolution, about 19 lines.
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:64-65: idempotent seeding check.
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:355-358: path-base rewrite of resolved endpoint.
- src/Koan.Web.Auth/Infrastructure/ProviderClaimPolicy.cs:18-34: provider-subject stamp and role filtering, about 17 lines.
- src/Koan.Web.Auth/Hosting/SelfHostedBackchannelHandler.cs:27-48: placeholder-host URI rewrite, about 22 lines.

## G3. Surprises (facts only)

- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:111: comment "parity gap: the hand-rolled OAuth2 path shipped NO PKCE" (history note).
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:32-35, :70, :82: manual PostConfigure call because TryAdd bypasses the pipeline.
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:181: RequireHttpsMetadata is false for any non-https absolute authority; no environment check.
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:139: with no userinfo endpoint, json is "{}" and sub must come from the id_token.
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:147: userinfo non-2xx throws a bare EnsureSuccessStatusCode exception.
- src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:199-203: relative authority throws if IHttpContextAccessor is not registered.
- src/Koan.Web.Auth.Abstractions/Options/ProviderOptions.cs:41: Enabled merges with AND, so an overlay cannot re-enable a disabled baseline.
- src/Koan.Web.Auth/Extensions/ServiceCollectionExtensions.cs:191-194 (outside set): ProviderClaimPolicy.Apply runs only when AuthFlowDispatcher is registered.
- No TODO, HACK, FIXME, dead flag or IsDevelopment/IsProduction found in the named files.

## Extension points for a provider connector

- `IOidcOptionsContributor` (src/Koan.Web.Auth/Hosting/IOidcOptionsContributor.cs:10-13): `Configure(OpenIdConnectOptions, ProviderOptions)` per provider id; runs inside BuildOidcOptions (AuthSchemeSeeder.cs:249-253), before the OIDC PostConfigure (:82). Used by Microsoft connector (src/Connectors/Web/Auth/Microsoft/Hosting/MicrosoftOidcOptionsContributor.cs:14). No OAuth2 equivalent.
- `AuthProviderDefinition` (src/Koan.Web.Auth.Abstractions/Providers/AuthProviderDefinition.cs:11-70): record with `Oidc(...)` and `OAuth2(...)` factories, Defaults, Automatic, Available. Connectors register it (TestAuthModule.cs:34-36).
- `IAuthProtocol` (src/Koan.Web.Auth.Abstractions/Providers/IAuthProtocol.cs:11-21): custom protocol, Validate only. Names `oidc` and `oauth2` are reserved (AuthProviderPlan.cs:28-33). Example: src/Connectors/Web/Auth/Atproto/Hosting/AtprotoProtocol.cs:14. The custom scheme must be registered by the connector, or seeding throws (AuthSchemeSeeder.cs:87-92).
- Challenge entry for every eligible provider: `AuthController.Challenge` (src/Koan.Web.Auth/Controllers/AuthController.cs:26).

## Scope note

Beyond the named files, I read short excerpts of three connector files (TestAuthModule.cs, MicrosoftOidcOptionsContributor.cs, AtprotoProtocol.cs) to name extension points and the environment gate. These are other adapters; treat those citations as evidence of extension use only.

UNSURE rows: 1 (W2).
