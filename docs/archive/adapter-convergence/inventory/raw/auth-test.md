Adapter: Auth Test (local OAuth2/OIDC simulator) | dir: src/Connectors/Web/Auth/Test | total .cs lines: 1,102 (13 files, excl. bin/obj)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(226) | src/Connectors/Web/Auth/Test/Infrastructure/JwtTokenService.cs:24 | JwtTokenService: no base, no interfaces. |
| A1 | OWN(178) | src/Connectors/Web/Auth/Test/Controllers/AuthorizeController.cs:16 | AuthorizeController: base ControllerBase (MVC). No Koan interface. |
| A1 | OWN(142) | src/Connectors/Web/Auth/Test/Infrastructure/DevTokenStore.cs:9 | DevTokenStore: no base, no interfaces. Nested ClaimEnvelope (line 11). |
| A1 | OWN(141) | src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:24 | TestAuthModule: base KoanModule (src/Koan.Core/KoanModule.cs:22). |
| A1 | OWN(136) | src/Connectors/Web/Auth/Test/Controllers/TokenController.cs:14 | TokenController: base ControllerBase. Nested TokenRequest record (line 16). |
| A2 | SHARED(KoanModule.Register, KoanModule.Report) | src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:26,39 | Main type overrides both virtuals (KoanModule.cs:53,66). No factory type. |
| A3 | SHARED(AuthProviderDefinition) | src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:33 | No I*Repository. Registers two AuthProviderDefinition singletons (OAuth2 and OIDC). |
| A4 | OWN | src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:131 | Priority 26 (OIDC) and 25 (OAuth2). MapRolesAndClaims=true (line 133). |
| A4 | OWN | src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:107 | AddTool capability "auth.providers.test". No Supports* values. |
| E1 | N/A | src/Connectors/Web/Auth/Test/Infrastructure/JwtTokenService.cs:30 | No store container. Per-process ES256 keyring generated at construction (EcdsaKeyRing.Generate). |
| E2 | N/A | - | No index. |
| E3 | N/A | - | No existing container to validate. |
| E4 | ABSENT | - | No health check or readiness probe in the 13 files. |
| E5 | OWN(~45) | src/Connectors/Web/Auth/Test/Infrastructure/DevTokenStore.cs:18 | _codes and _tokens: unbounded ConcurrentDictionary. Codes removed only on redeem (line 73); tokens swept on lookup (124-126). |
| E5 | OWN | src/Connectors/Web/Auth/Test/Infrastructure/JwtTokenService.cs:30 | Singleton ES256 keyring, regenerated each process; never rotated, never persisted. |
| E6 | ABSENT | - | No outbound client, no retry, no pooling. |
| F1 | MIX | src/Connectors/Web/Auth/Test/Controllers/AuthorizeController.cs:111 | Base URL: SHARED(KoanWebBaseUrl.Resolve) (src/Koan.Web/Hosting/KoanWebBaseUrl.cs:155). Request.PathBase read own (lines 39, 27 of OidcDiscoveryController). |
| F2 | SHARED(ResourceServerExemptAttribute) | src/Connectors/Web/Auth/Test/Controllers/TokenController.cs:13 | Each controller carries it (Authorize 15, UserInfo 11, Discovery 19). Declared in src/Koan.Web.Auth. |
| F3 | ABSENT | src/Connectors/Web/Auth/Test/Controllers/OidcDiscoveryController.cs:51 | Default ASP.NET JSON. Explicit JWK member projection only. No own converters. |
| F4 | OWN(~20) | src/Connectors/Web/Auth/Test/Infrastructure/JwtTokenService.cs:215 | Catches SecurityTokenException (debug log, false) and Exception (warning). OAuth errors as JSON in TokenController. No message-text matching. |
| F5 | SHARED(AddKoanOptions) | src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:30 | Binds Koan:Web:Auth:TestProvider. No connection resolution, no "auto" option. BootSettingSource.Auto only in provenance (line 95). |
| F6 | MIX | src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:39 | Report via SHARED(ProvenanceModuleWriter). Logs the authorization code value at debug (TokenController.cs:35,39,45). Client secret not published here. |
| F6 | UNSURE | src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:129 | Searched Koan.Web.Auth for ClientSecret publication; did not establish whether ProviderOptions.ClientSecret reaches facts or logs. |
| F7 | SHARED(KoanEnv.Gate.DevelopmentOnly) | src/Connectors/Web/Auth/Test/Initialization/TestAuthModule.cs:46 | Uses the named gate, not IsDevelopment. Config read via Koan.Core.Configuration.ReadWithSource (line 42). |
| W1 | OWN(~30) | src/Connectors/Web/Auth/Test/Controllers/AuthorizeController.cs:19 | Start is the client's job. Endpoint receives state (44,117), nonce (47) and PKCE challenge (112). Generates none. |
| W1 | OWN | src/Connectors/Web/Auth/Test/Controllers/AuthorizeController.cs:54 | PKCE method (S256 only) checked only after the cookie branch (lines 35-50 return earlier). |
| W2 | OWN(~50) | src/Connectors/Web/Auth/Test/Controllers/TokenController.cs:35 | Single-use code redeem (DevTokenStore.cs:73). Redirect_uri not bound to the authorize request (TryRedeemCode returns no redirect). |
| W2 | OWN | src/Connectors/Web/Auth/Test/Controllers/TokenController.cs:43 | PKCE and client_secret compared with string.Equals Ordinal. Not constant-time. Server Pkce.VerifyS256 uses FixedTimeEquals. |
| W2 | SHARED(EcdsaKeyRing) | src/Connectors/Web/Auth/Test/Infrastructure/JwtTokenService.cs:37 | ID token signed ES256 (JwtTokenService.cs:65). Validation pinned to ES256 (line 134). |
| W3 | OWN(~55) | src/Connectors/Web/Auth/Test/Controllers/AuthorizeController.cs:123 | ParseExtras: roles, perms, claim.* query params with caps. Userinfo sub=email (UserInfoController.cs:28). |
| W4 | OWN(~22) | src/Connectors/Web/Auth/Test/Controllers/OidcDiscoveryController.cs:22 | Discovery built per request. No caching. Endpoints derived from request host and PathBase (lines 26-27). |
| W5 | MIX | src/Connectors/Web/Auth/Test/Options/TestProviderOptions.cs:12 | SHARED(AddKoanOptions). Default ClientSecret "test-secret" in source (line 13). Redirect allow-list empty means any /auth/*/callback path (AuthorizeController.cs:93). |
| W6 | OWN(~15) | src/Connectors/Web/Auth/Test/Controllers/AuthorizeController.cs:105 | Persona cookie _tp_user read raw as "username|email", unsigned (Constants.cs:17). Forced login clears it (line 31). No refresh, no sign-out. |
| W7 | OWN(~20) | src/Connectors/Web/Auth/Test/Controllers/AuthorizeController.cs:100 | Authorize errors are plain-text BadRequest. Token errors are JSON. Logs redirect host and client_id (lines 56, 63, 100). |
| W8 | MIX | src/Connectors/Web/Auth/Test/Options/TestProviderOptions.cs:44 | IsActive = Enabled || SHARED(KoanEnv.Gate.DevelopmentOnly). Details in section G and below. |

W8 detail (the provider is not absent from DI or the production graph; it is refused per request):
- Each endpoint returns NotFound when !IsActive: AuthorizeController.cs:22, TokenController.cs:22, UserInfoController.cs:17, OidcDiscoveryController.cs:25, OidcDiscoveryController.cs:48, StaticController.cs:17.
- Enabled defaults to false (TestProviderOptions.cs:11). Setting it true activates the simulator in any environment, including Production; no environment check accompanies it (TestProviderOptions.cs:9-10).
- Both AuthProviderDefinitions and JwtTokenService, DevTokenStore and the controllers register unconditionally (TestAuthModule.cs:28-36; StaticController registered at line 31).
- Automatic and Available are set from the same IsActive value (TestAuthModule.cs:135-136); reason text names "Development" (line 139).
- Gate doc asks guarded surfaces to be absent from the production DI graph, not merely unreachable (src/Koan.Core/KoanEnvGate.cs:180-183). This adapter is unreachable, not absent.

G1 (store-specific spelling):
- Hash token = hex SHA-256 of "username|email|guid" (src/Connectors/Web/Auth/Test/Infrastructure/DevTokenStore.cs:95).
- Auth codes are Guid.CreateVersion7 "n" format (DevTokenStore.cs:57).
- ID token claims: sub=email, name, email, jti, iat, nonce; iss/aud (JwtTokenService.cs:49-66).
- Client-credentials principal "{client_id}@service" with aud=JwtAudience (TokenController.cs:94,103).
- Discovery document fields fixed to this simulator (OidcDiscoveryController.cs:28-42).
- Route constants under /.testoauth (Infrastructure/Constants.cs:7-13).
- Persona cookie name _tp_user (Constants.cs:17); custom claim prefix "claim." (line 20).
- Query aliases roles / Koan.roles, perms / permissions / Koan.permissions (AuthorizeController.cs:143-148).
- Login page: wwwroot file with embedded-resource fallback (StaticController.cs:18-34).
- Userinfo payload shape incl. email_verified=true always (UserInfoController.cs:28).
- Dev persona default "dev"/"dev@example.com" (AuthorizeController.cs:107).
- Default client "test-client"/"test-secret" and audience/issuer strings (TestProviderOptions.cs:12-13,30-31).

G2 (generic logic):
- Code issue and single-use redeem with TTL (DevTokenStore.cs:31-77, ~45 lines).
- PKCE S256 verify (TokenController.cs:36-48, ~12). Same concept: src/Koan.Web.Auth.Server/Protocol/Pkce.cs:22-29, constant-time.
- Base64Url encode (TokenController.cs:129-134, ~6). Same concept: OpaqueToken.Base64Url used by Pkce.cs:25.
- Redirect URI allow-list match (AuthorizeController.cs:67-102, ~35).
- Forced-login prompt handling (AuthorizeController.cs:27-32, ~6).
- Client-credentials grant with scope intersection (TokenController.cs:66-119, ~50).
- ParseExtras roles, permissions and claim caps (AuthorizeController.cs:123-176, ~54).
- JWT validation parameters and claim extraction (JwtTokenService.cs:120-225, ~105; excluded-claim set 180-196).
- ID token build (JwtTokenService.cs:46-68, ~23).
- Hash token issue and expiry sweep (DevTokenStore.cs:93-98, 120-132, ~20).
- Discovery build (OidcDiscoveryController.cs:22-43, ~22).
- Redirect to login with query copy (AuthorizeController.cs:39-49, ~11).
- Token error mapping (TokenController.cs:31-64, ~34).
- Provenance items and tool registration (TestAuthModule.cs:39-108, ~70).
- Provider definition construction (TestAuthModule.cs:110-140, ~31).

G3 (surprises):
- TestProviderOptions.JwtSigningKey and JwtAlgorithm "HS256" (TestProviderOptions.cs:28-29): no reader in the 13 files. Signing is ES256 (JwtTokenService.cs:27).
- DefaultRoles and PersistPersona (TestProviderOptions.cs:23-24): no reader in the 13 files.
- Overloads with no caller in the 13 files: IssueCode 8-arg (DevTokenStore.cs:31-34) and TryRedeemCode 6-arg (62-67).
- PKCE method check happens after the cookie branch (AuthorizeController.cs:54); the login-redirect path does not validate code_challenge_method.
- Comment says "Authorize ... details omitted" (AuthorizeController.cs:119) while TokenController logs the code value (TokenController.cs:35).
- Keys regenerate per process (JwtTokenService.cs:30): issued ID tokens fail after restart.
- Historical comment on the removed HS256 path (JwtTokenService.cs:11-13).
- TODO/HACK: none in the 13 files.

UNSURE rows: 1 (F6, ClientSecret publication).
