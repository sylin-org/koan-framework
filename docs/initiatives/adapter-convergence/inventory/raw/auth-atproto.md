Adapter: Auth / Atproto. Directory: src/Connectors/Web/Auth/Atproto (P = src/Connectors/Web/Auth/Atproto/). Tracked `.cs` lines: 2,675 (35 files). Sonnet worker. Paths below are relative to P unless they start with `src/`.

Reading note: the AT sign-in flow is built on the third-party SDK CarpaNet (`CarpaNet.OAuth`, `CarpaNet.Identity`), which is outside the repo and outside the shared Koan layers. Rows say `SHARED(CarpaNet...)` where the SDK does the work.

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(693) | Protocol/AtprotoSessions.cs:28 | `AtprotoSessions`, sealed, no base, no interface. Identity resolve, PAR start, callback, commit, rent/refresh claim, XRPC Send, Disconnect. |
| A1 | OWN(228) | Storage/AtprotoSessionStore.cs:21 | `AtprotoSessionStore`, implements CarpaNet `IOAuthStateStore`. Session and pending-authorization rows, CAS commit, claim, sweep. |
| A1 | OWN(207) | Protocol/AtprotoHttp.cs:16 | `AtprotoHttp : IDisposable`. SSRF-guarded socket connect, bounded handlers, bounded stream. |
| A1 | OWN(203) | Protocol/AtprotoServiceAuth.cs:21 | `AtprotoServiceAuth`, sealed partial, no base. Inbound service-auth JWT verify, did:web builder, SignIn. |
| A1 | OWN(142) | Protocol/ClientCache.cs:9 | `ClientCache<TClient>`, internal, no base. LRU cache with rent/lease/retire disposal. |
| A1 | OWN(113) | Initialization/AtprotoAuthModule.cs:35 | `AtprotoAuthModule : KoanModule`. Registers services, scheme, options; Start checks conditional-replace capability. |
| A1 | OWN(106) | Hosting/AtprotoAuthenticationHandler.cs:13 | `AtprotoAuthenticationHandler : RemoteAuthenticationHandler<AtprotoAuthenticationOptions>`. |
| A1 | OWN(98) | Protocol/AtprotoRepository.cs:58 | `AtprotoRepository : IAtprotoRepository`, repository-record Put/Delete/Upload over `AtprotoSessions.Send`. File is 155 lines. |
| A2 | MIX | Hosting/AtprotoAuthenticationHandler.cs:17,55 | Main type overrides `HandleChallengeAsync` and `HandleRemoteAuthenticateAsync` of ASP.NET `RemoteAuthenticationHandler`. Module overrides `Register`, `Start`, `Report`. |
| A2 | OWN(113) | Initialization/AtprotoAuthModule.cs:37,93,108 | Module is `KoanModule` with `[After(WebModule)]`. No separate factory type. |
| A3 | SHARED(IAuthProtocol) | Hosting/AtprotoProtocol.cs:14 | `AtprotoProtocol : IAuthProtocol` (Protocol, Validate). Declared in src/Koan.Web.Auth.Abstractions/Providers/IAuthProtocol.cs. |
| A3 | SHARED(IApplicationUrlRule) | Hosting/AtprotoApplicationUrlRule.cs:17 | Refuses an accepted app origin that cannot name a client. Declared in src/Koan.Web/Hosting/IApplicationUrlRule.cs. |
| A3 | OWN(0) | Protocol/AtprotoRepository.cs:20 | `IAtprotoRepository` is the adapter's own public interface; `IOAuthStateStore`, `IOAuthSessionStore`, `IDnsResolver` are SDK interfaces implemented at Store:21, Storage/SessionCapture.cs:12, Protocol/AtprotoDns.cs:7. |
| A4 | OWN(1) | Initialization/AtprotoAuthModule.cs:42 | `AuthProviderDefinition` with `ProviderOptions{Type="atproto", DisplayName, Scopes=[atproto], Priority=200}`. |
| A4 | N/A | - | No `Supports*` or capability `[Flags]` set. Only consumes `DataCaps.Write.ConditionalReplace` (Module:100), `InsertOnly` (Store:109), `ConditionalDelete` (Store:152). |

## E. Schema and lifecycle (container = session row, pending-authorization row, client-metadata document)

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | SHARED(Entity.Save/Insert + data provisioning) | Storage/AtprotoSession.cs:15 | Two `[FrameworkEntity]` Entity types; adapter has no provisioning code. Start (Module:93) throws if elected store lacks ConditionalReplace. |
| E2 | SHARED(Index attribute) | Storage/AtprotoSession.cs:28 | `[Index]` on `ExpiresAt` of both entities (AtprotoAuthorizationState.cs:20); failure handling is the data layer's. |
| E3 | MIX | Initialization/AtprotoAuthModule.cs:100 | Checks only the store capability at Start; no check of row shape. OWN(~8). |
| E4 | ABSENT | - | No health contributor or probe in this directory. |
| E5 | OWN(142) | Protocol/ClientCache.cs:9 | Client cache keyed by DID, LRU, bounded by `AtprotoOptions.CachedClients` (default 1024, Options:20); evicted on replace, retire, grant change (Sessions:408). |
| E5 | OWN(1) | Protocol/AtprotoDns.cs:9 | DnsClient `UseCache = true`, unbounded by adapter code; TXT lookups only. |
| E5 | ABSENT | Protocol/AtprotoSessions.cs:144 | Auth-server discovery is built with `TimeSpan.Zero` cache lifetime, so metadata is fetched on every Resolve; no cache. |
| E5 | OWN(0) | Storage/AtprotoSessionStore.cs:15 | Doc comment: "nothing is held in the process" for sessions and pending state; every read is a keyed read. |
| E6 | OWN(50) | Protocol/AtprotoHttp.cs:38 | One `SocketsHttpHandler` (no redirects, no proxy, custom ConnectCallback), two `HttpClient`s, one `Timeout` of `RequestTimeoutSeconds`; singleton. |
| E6 | OWN(25) | Protocol/AtprotoSessions.cs:555 | Only retries: one DPoP-nonce retry in Send, Revoke (634) and PAR (236); DnsClient `Retries = 1` (AtprotoDns.cs:10). No general HTTP retry. |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | N/A | Storage/AtprotoSession.cs:15 | Rows implement `IAmbientExempt`, so no tenant/context scoping applies; adapter reads no `EntityContext`. |
| F1 | OWN(3) | Protocol/AtprotoSessions.cs:65 | Reads ambient `IHttpContextAccessor.HttpContext` to derive the base URL for client identity. |
| F2 | OWN(30) | Storage/AtprotoSessionStore.cs:208 | Grant and pending state protected with Data Protection purposes `...Session.v1` and `...State.v1`; row ids are SHA-256 of kind+value (Storage/StorageKeys.cs:16). |
| F3 | OWN(0) | Storage/AtprotoSessionStore.cs:34 | `System.Text.Json` default options on SDK types `OAuthSessionData` and `OAuthStateData`; no own converters. |
| F4 | OWN(40) | Protocol/AtprotoSessions.cs:181 | `Classified(...)` maps any step exception to `AtprotoSignInException(SignInFailure,...)`; no message-text matching in sign-in. |
| F4 | OWN(10) | Protocol/AtprotoRepository.cs:149 | PDS refusal becomes `AtprotoRepositoryException` with status and XRPC error name; `NeedsGrant` matches names `InsufficientScope`, `InvalidToken`, `ExpiredToken` (:55). |
| F4 | OWN(5) | Protocol/AtprotoSessions.cs:492 | Matches `OAuthException.ErrorCode == "invalid_grant"` and `"resource_metadata_fetch_failed"` (:210), SDK codes, not message text. |
| F5 | SHARED(AddKoanOptions) | Initialization/AtprotoAuthModule.cs:39 | `Koan:Web:Auth:Atproto` section; provider section `Koan:Web:Auth:Providers:atproto`. Own option validation in `AtprotoProtocol.Validate` (Hosting/AtprotoProtocol.cs:18, ~75 lines). |
| F5 | OWN(75) | Protocol/AtprotoClientIdentity.cs:28 | `auto`-like: client_id derives from base URL when `ClientId` unset (https metadata URL, or dev localhost profile). |
| F6 | OWN(5) | Hosting/AtprotoAuthenticationHandler.cs:43 | Logs failure code and exception type name only; comment :88 says SDK exceptions can carry provider bodies, so they are not logged. Store logs DID (Store:93). |
| F7 | SHARED(KoanEnv.Gate.DevelopmentOnly) | Protocol/AtprotoHttp.cs:37 | Used at Http:37, Sessions:46, Protocol:28, Module:83, UrlRule:23. No raw `IsDevelopment`. No environment variable reads. |

## W. Auth only

| Q | Code | Where | Note |
|---|---|---|---|
| W1 | MIX | Protocol/AtprotoSessions.cs:154 | Handle path: SDK `OAuthSession.AuthorizeAsync` makes PKCE, state, DPoP key, PAR (:172). Own: identity resolve, scope ceiling, `RequirePar` (:188). |
| W1 | OWN(65) | Protocol/AtprotoSessions.cs:198 | Server-first (no identifier) path hand-builds PKCE `Pkce.Generate/GenerateState` (SDK helper), DPoP key, PAR POST with nonce retry; state stored in own row. |
| W1 | SHARED(RemoteAuthenticationHandler.GenerateCorrelationId) | Hosting/AtprotoAuthenticationHandler.cs:30 | Browser correlation cookie from ASP.NET; nonce is DPoP nonce only (no OIDC nonce; AT has none). Properties protected with `PropertiesDataFormat` (Module:82). |
| W2 | SHARED(CarpaNet.OAuth.CallbackAsync) | Protocol/AtprotoSessions.cs:354 | Code exchange, DPoP binding and PKCE verifier handled in SDK. No id_token/JWKS: sub from token set. Own checks: iss param, state count, DID/PDS/issuer binding (:337, :356). |
| W2 | UNSURE | Protocol/AtprotoSessions.cs:337 | Own `!=` string compares of issuer, state, DID; constant-time use inside the SDK token exchange could not be seen. Looked for FixedTimeEquals in directory: none. |
| W2 | OWN(75) | Protocol/AtprotoServiceAuth.cs:134 | Inbound service-auth JWT: size, alg ES256/ES256K, duplicate keys, aud, lxm, exp/iat/nbf, signature over DID-document key (lines 52-81, 119-130). |
| W2 | OWN(96) | Protocol/AtprotoSigningKey.cs:16 | Multikey/base58 decode, secp256k1 and P-256 low-S ECDSA verify via BouncyCastle; own base58 because SDK's is private (:79). |
| W3 | OWN(10) | Protocol/AtprotoSessions.cs:88 | Principal: NameIdentifier=DID, `sub`, DID claim, handle (as Name) when it reverse-resolves; no user-info endpoint. `External` hashes DID for `ProviderKeyHash` (:99). |
| W3 | SHARED(LoginArrival.Arrive) | Hosting/AtprotoAuthenticationHandler.cs:66 | Links the external identity to a person (SEC-0040), also in ServiceAuth.SignIn (:93). Lives in src/Koan.Web.Auth/Infrastructure/LoginArrival.cs. |
| W4 | MIX | Protocol/AtprotoSessions.cs:132 | DID doc via SDK `IdentityResolver` (PLC directory, did:web, DNS TXT via `AtprotoDns`); auth server via SDK `AuthorizationServerDiscovery`; own consistency checks (issuer match, PAR present, URL validate). OWN(20). |
| W4 | ABSENT | Protocol/AtprotoSessions.cs:144 | No metadata caching: discovery objects built per call with zero cache time. |
| W4 | OWN(27) | Controllers/AtprotoMetadataController.cs:11 | Serves the client-metadata document (`client_id`, `redirect_uris`, `dpop_bound_access_tokens`, `token_endpoint_auth_method=none`). |
| W5 | SHARED(KoanWebBaseUrl, AuthOptions) | Protocol/AtprotoSessions.cs:55 | ClientId from options else derived from `KoanWebBaseUrl`; redirect URI derived from client id (AtprotoClientIdentity.cs:62). No secrets: public client, `ClientSecret` rejected (Protocol:24). |
| W6 | MIX | Storage/AtprotoSessionStore.cs:21 | Upstream grant stored as protected row with CAS version; cookie session is ASP.NET `SignInScheme = CookieScheme` (Module:59), ServiceAuth uses `context.SignInAsync` (:96). |
| W6 | OWN(100) | Protocol/AtprotoSessions.cs:428 | `Ready`: refresh-ahead 30 s, row-level claim with lease, wait loop, `Refresh` (:487) rotates token once per fleet. |
| W6 | OWN(55) | Protocol/AtprotoSessions.cs:587 | `Disconnect`: claim row, revoke refresh token at issuer (DPoP request + nonce retry), delete or empty row. Local cookie logout not here. |
| W7 | MIX | Hosting/AtprotoAuthenticationHandler.cs:97 | `SignInFailureReturn.Redirect/Refuse` (shared) else own inline HTML page (:51, :77) or `RemoteFailure` JSON 400 (Module:75). Logs code and type only. |
| W8 | SHARED(KoanEnv.Gate.DevelopmentOnly) | Hosting/AtprotoProtocol.cs:28 | Dev origins, dev handles, dev PLC directory, localhost client profile rejected outside Development at validation; provider itself is not hidden in production. |

## G. What is left

### G1 Store-specific (here: protocol-specific) spelling
- DID/handle to PDS resolution and reverse-binding: Protocol/AtprotoSessions.cs:132-152 (~20 lines); handle check :113-123; DNS TXT adapter Protocol/AtprotoDns.cs:7-19 (19).
- PDS then authorization-server discovery, PAR endpoint required, entryway fallback: Protocol/AtprotoSessions.cs:144-150, :206-221 (~25).
- PAR push with `dpop_jkt`, DPoP nonce retry, authorization URL of `client_id`+`request_uri` only: Protocol/AtprotoSessions.cs:224-260, `RequirePar` :188-194 (~45).
- Client-metadata document and client_id derivation including the `http://localhost?redirect_uri=` dev profile: Protocol/AtprotoClientIdentity.cs:28-72 (~45), Controllers/AtprotoMetadataController.cs:11-26.
- Callback binding of DID/PDS/issuer and `iss` parameter check (RFC 9207): Protocol/AtprotoSessions.cs:263-269, :337-338.
- Scope model: `atproto` base scope plus declared ceiling: Protocol/AtprotoSessions.cs:271-296 (~25).
- XRPC send with DPoP proof and nonce retry on 401: Protocol/AtprotoSessions.cs:543-576 (~35).
- Token revocation with DPoP at issuer's revocation endpoint: Protocol/AtprotoSessions.cs:632-646, :622-628 (~25).
- `invalid_grant` on refresh ends the session: Protocol/AtprotoSessions.cs:489-497.
- Service-auth token semantics (`lxm`, `aud`, ES256/ES256K, plain did:plc/did:web only): Protocol/AtprotoServiceAuth.cs:134-194 (~60), did:web builder :38-45.
- `#atproto` verification-method key decode and low-S verify: Protocol/AtprotoSigningKey.cs:38-77 (~40).
- Record Put/Delete/Upload XRPC names: Protocol/AtprotoRepository.cs:83-114 (`com.atproto.repo.putRecord`, `deleteRecord`, `uploadBlob`).
- Claims: DID as subject, handle as name: Protocol/AtprotoSessions.cs:88-96.
- Provider/callback/metadata paths and purposes: Infrastructure/Constants.cs:5-17.

### G2 Logic that reads as generic (lines approximate)
- Bounded LRU cache with rent/lease/retire disposal: Protocol/ClientCache.cs:9-141 (~130).
- SSRF guard: IP-range tables, resolve-then-connect-to-vetted-address, no redirects: Protocol/AtprotoHttp.cs:26-76 (~50).
- Response-size bounding (buffered handler and streaming `BoundedStream`): Protocol/AtprotoHttp.cs:93-110, :126-206 (~95).
- Row-level claim/lease protocol for single-process refresh across a fleet (claim, refresh, settle, release, wait loop, pause): Protocol/AtprotoSessions.cs:428-521 (~95) with Storage/SessionClaim.cs (55) and Store.cs:119-127, 176-206 (~40).
- Optimistic-concurrency (Version CAS) session row commit with bounded retry: Protocol/AtprotoSessions.cs:380-397 (~18), Storage/AtprotoSessionStore.cs:101-117, 224-227 (~25).
- Pending-state store: protect, TTL read, consume-once by delete, hashed key: Storage/AtprotoSessionStore.cs:27-68 (~42), Storage/StorageKeys.cs (22).
- Expired-row sweep with paging and conditional-delete fallback: Storage/AtprotoSessionStore.cs:130-174 (~45), Hosting/AtprotoSessionSweep.cs (41).
- Generic bearer/JWT claim checks (size, duplicate names, exp/iat/nbf windows): Protocol/AtprotoServiceAuth.cs:134-174, 196-202 (~50).
- Failure-classification wrapper and sanitized failure pages: Protocol/AtprotoSessions.cs:181-186; Hosting/AtprotoAuthenticationHandler.cs:37-52, 72-79 (~30).
- Option and URL validation (https only, port, path, userinfo, ranges): Hosting/AtprotoProtocol.cs:18-52, 71-93 (~75).
- Session SDK store adapter that holds one grant in memory with subject pinning and verify-first hook: Storage/SessionCapture.cs (57).
- Scope ceiling check and subset math: Protocol/AtprotoSessions.cs:271-296, 534-536 (~30).
- Error-body-to-exception mapping for HTTP JSON APIs with Transient flag: Protocol/AtprotoRepository.cs:44-56, 133-153 (~35).
- Principal and external-identity builders (claims set, SHA-256 key hash): Protocol/AtprotoSessions.cs:88-104 (~17).
- Base-URL derivation at use (configured, accepted, per-request): Protocol/AtprotoSessions.cs:50-69 (~20).
- Correlation-cookie and state-format configuration repeated per scheme: Initialization/AtprotoAuthModule.cs:57-84 (~28).

### G3 Surprises
- `AtprotoSessions.Send` recovers an expired session by `lease.Retire()` on every failure, including a non-auth network error (Protocol/AtprotoSessions.cs:570-575).
- Server-first path hard-codes `https://bsky.social` when no identifier is given (Hosting/AtprotoAuthenticationHandler.cs:33).
- Comment states the SDK's base58 helpers are private, so the decoder is duplicated (Protocol/AtprotoSigningKey.cs:79).
- Comment states the SDK assumes the initial server is the PDS and is worked around (Protocol/AtprotoSessions.cs:342-343, :196-197).
- `Constants.PdsServiceType` is defined (Infrastructure/Constants.cs:17); no use found in the directory.
- `AtprotoAuthenticationHandler` indentation at :19-37 is off by two spaces (formatting only).
- Directory holds `EXPLORATION.md`, `README.md`, `TECHNICAL.md` and an `evidence` folder, not read per the rules.
