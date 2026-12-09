auth-google — src/Connectors/Web/Auth/Google — 22 `.cs` lines (1 file: Initialization/GoogleAuthModule.cs); .csproj and README/TECHNICAL not counted

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(22) | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:9 | Only type `GoogleAuthModule` (22 lines), base `KoanModule`, no interfaces. No type over 100 lines. |
| A2 | SHARED(KoanModule.Register) | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:11 | Base `KoanModule` at src/Koan.Core/KoanModule.cs:22. Overrides `Register` (:11) and `Report` (:20). No adapter factory type. |
| A3 | ABSENT | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:9 | No Koan capability interface implemented. |
| A4 | ABSENT | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:12 | No `Supports*`, `Describe(...)` or capability flags set. Protocol is declared through `AuthProviderDefinition.Oidc`, which sets `Type = AuthProviderProtocols.Oidc` at src/Koan.Web.Auth.Abstractions/Providers/AuthProviderDefinition.cs:32. |
| E1 | N/A | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:44 | No container. Scheme seeding from the plan is shared (`AuthSchemeSeeder.Seed`), not adapter work. |
| E2 | N/A | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:9 | No index concept for an auth provider. |
| E3 | N/A | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:9 | No existing container to validate. |
| E4 | ABSENT | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:9 | No health check registered. `grep` for `IHealthCheck` / `AddHealthChecks` in src/Koan.Web.Auth found none. |
| E5 | ABSENT | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:9 | Adapter holds no cache or memo. |
| E6 | UNSURE | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:176 | Adapter sets no backchannel. Seeder `BuildOidcOptions` sets none for real providers (:176-191). Handler HttpClient lifetime and retry are Microsoft code, not in repo. Looked in seeder and adapter. |
| F1 | SHARED(AuthSchemeSeeder.BuildOidcOptions) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:196 | Correlation and nonce cookie path adapted to request path base; `CallbackPath` built as `/auth/{id}/callback` (:189). Adapter reads no ambient context. |
| F2 | SHARED(AuthSchemeSeeder.ApplyClaims) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:263 | Sub/name/avatar mapping and `email_verified` handling (:283-288) are shared. Adapter handles no managed fields. |
| F3 | SHARED(AuthSchemeSeeder.BuildOidcOptions) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:236 | User info parsed with `JsonNode.Parse` (:237). No adapter serializer or converter. |
| F4 | SHARED(AuthSchemeSeeder.Failed) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:332 | `SignInRefusedException` goes to `Refuse`; other failures redirect to failure landing. No message matching. Adapter does no mapping. |
| F5 | SHARED(AuthProviderDefinition.Oidc) | src/Koan.Web.Auth.Abstractions/Providers/AuthProviderDefinition.cs:18 | Adapter passes id, name, icon, authority, scopes, priority 200. `automatic`, `available` not passed: defaults false and true (:14-15). |
| F6 | ABSENT | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:20 | Adapter emits only `module.Describe(Version)`, the assembly version (KoanModule.cs:50). No credential or body logged. |
| F7 | ABSENT | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:1 | Adapter reads no environment. |
| W1 | SHARED(AuthSchemeSeeder.BuildOidcOptions) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:184 | `ResponseType = "code"`, `UsePkce = true` (:187). Seeder comment at :27 says state, nonce and PKCE are framework-owned. Handler is `OpenIdConnectHandler` (:84). |
| W2 | UNSURE | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:232 | Seeder comment says the handler validates signature, issuer, audience, nonce, expiry. Handler is not in repo. Constant-time comparison not established. |
| W3 | SHARED(AuthSchemeSeeder.ApplyClaims) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:263 | Claims mapped to `ExternalIdentity` by `Login` (:303). Userinfo fetched via `GetClaimsFromUserInfoEndpoint = true` (:190). |
| W4 | UNSURE | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:179 | `Authority` set to `https://accounts.google.com` (from definition). Custom `ConfigurationManager` only when self-hosted (:205). Discovery cache is the Microsoft handler default, not in repo. |
| W5 | SHARED(AuthSchemeSeeder.BuildOidcOptions) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:182 | `ClientId`/`ClientSecret` from configuration overlay (`ProviderOptions.ClientId`, src/Koan.Web.Auth.Abstractions/Options/ProviderOptions.cs:21). Redirect URI is `CallbackPath` (:189), path base via `ReturnUrlPolicy.UnderPathBase` (:131). Adapter supplies no secret. |
| W6 | SHARED(AuthController.Logout) | src/Koan.Web.Auth/Controllers/AuthController.cs:107 | Sign-out clears the cookie scheme. Cookie is `SignInScheme` (AuthSchemeSeeder.cs:178). `SaveTokens = false` (:188): no token persistence or refresh. |
| W7 | SHARED(AuthSchemeSeeder.Failed) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:332 | Maps failures to `Refuse`/failure landing (:334-339). `Failed` writes no log. Also `OnAccessDenied` (:243-247). |
| W8 | ABSENT | src/Connectors/Web/Auth/Google/Initialization/GoogleAuthModule.cs:12 | No environment gate in adapter. Shared gate is the `Available` flag (AuthProviderPlan.cs:115-120), defaulting true (AuthProviderDefinition.cs:15). Google passes no `available: false`. |

G1 (store-specific spelling, Google-only):
- Provider id `"google"`, display name `"Google"`, icon `"/icons/google.svg"` — GoogleAuthModule.cs:13-15.
- Authority `"https://accounts.google.com"` — GoogleAuthModule.cs:16.
- Scopes `["openid", "email", "profile"]` — GoogleAuthModule.cs:17.
- Priority `200` — GoogleAuthModule.cs:18. Same as the default at AuthProviderDefinition.cs:24.
- Csproj project references (no PackageReference): `Koan.Core`, `Koan.Web.Auth.Abstractions`, `Koan.Web.Auth`; net10.0, Nullable and ImplicitUsings enabled.

G2 (generic logic in the adapter):
- `Register` builds an OIDC definition and registers it as a singleton — GoogleAuthModule.cs:11-18 (~8 lines).
- `Report` delegates to `module.Describe(Version)` — GoogleAuthModule.cs:20-21 (~2 lines).
- No other logic. The adapter is declarative.

G3 (surprises):
- `priority: 200` repeats the default of `AuthProviderDefinition.Oidc` — GoogleAuthModule.cs:18 vs AuthProviderDefinition.cs:24.
- `Report` uses fully qualified `Koan.Core.Provenance.ProvenanceModuleWriter` while `using Koan.Core;` is present — GoogleAuthModule.cs:1, :20.
- Csproj `ItemGroup` indentation is inconsistent with the `PropertyGroup` — Koan.Web.Auth.Connector.Google.csproj.
- No `TODO`, `HACK`, dead code or unread flags found.

Summary: UNSURE rows = 3 (E6, W2, W4).
