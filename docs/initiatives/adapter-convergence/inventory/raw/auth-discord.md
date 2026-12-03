Discord (OAuth2 provider) | src/Connectors/Web/Auth/Discord | 24 .cs lines (1 file: Initialization/DiscordAuthModule.cs)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | ABSENT | src/Connectors/Web/Auth/Discord/Initialization/DiscordAuthModule.cs:9 | No type over 100 lines. One type, DiscordAuthModule, 24 lines. |
| A2 | SHARED(KoanModule.Register) | DiscordAuthModule.cs:9-11 | Base KoanModule (src/Koan.Core/KoanModule.cs:22). Overrides Register (:11) and Report (:22). No repository or factory type. |
| A3 | ABSENT | DiscordAuthModule.cs:9 | Implements no I*Repository or capability interface. |
| A4 | ABSENT | DiscordAuthModule.cs:12-20 | No Supports*, Describe or capability flag set. Report at :23 calls module.Describe(Version), which is provenance, not capability. |
| E1 | N/A | DiscordAuthModule.cs:11 | No container. Scheme seeding is SHARED(AuthSchemeSeeder.Seed), src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:44. |
| E2 | N/A | DiscordAuthModule.cs:1-24 | No index. |
| E3 | N/A | DiscordAuthModule.cs:1-24 | No existing-container validation. |
| E4 | ABSENT | DiscordAuthModule.cs:1-24 | No health probe in this adapter; no HealthCheck in src/Koan.Web.Auth. |
| E5 | ABSENT | DiscordAuthModule.cs:1-24 | Holds no cache or memo. Framework cache TryAdd is at AuthSchemeSeeder.cs:76. |
| E6 | SHARED(AuthSchemeSeeder.BuildOAuthOptions) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:113-115 | Backchannel is SelfHostedBackchannelHandler over HttpClientHandler. No retry policy in src/Koan.Web.Auth. |
| F1 | ABSENT | DiscordAuthModule.cs:1-24 | Reads no ambient context and applies no scoping. |
| F2 | ABSENT | DiscordAuthModule.cs:1-24 | No managed fields. Claim building is shared (W3). |
| F3 | SHARED(JsonNode.Parse) | src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs:149 | User info parsed to JsonObject. No own converter or serializer options. |
| F4 | SHARED(AuthSchemeSeeder.Failed) | AuthSchemeSeeder.cs:332-340 | Refused sign-in via SignInRefusedException; others redirect as SignInFailure.Failed. Non-success user info throws at :147. |
| F5 | SHARED(AuthProviderPlan.Compile) | src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:99-127 | Options merged over definition defaults. Discord sets no auto value; Automatic defaults false (AuthProviderDefinition.cs:52). |
| F6 | SHARED(AuthSchemeSeeder.Seed) | AuthSchemeSeeder.cs:94 | Debug log emits provider id and protocol only. Adapter emits none. |
| F7 | ABSENT | DiscordAuthModule.cs:1-24 | No environment read. Shared code reads ASPNETCORE_URLS and port variables at AuthSchemeSeeder.cs:351-353, 371-373; no IsDevelopment or IsProduction in src/Koan.Web.Auth. |
| W1 | SHARED(AuthProviderDefinition.OAuth2) | src/Koan.Web.Auth.Abstractions/Providers/AuthProviderDefinition.cs:43-70 | Authorization URL is the value at DiscordAuthModule.cs:16. PKCE on via AuthSchemeSeeder.cs:111. State is generated inside ASP.NET OAuthHandler, outside the repo. No nonce on OAuth2. |
| W2 | SHARED(OAuthOptions) | AuthSchemeSeeder.cs:106-107 | Token exchange performed by ASP.NET OAuthHandler at TokenEndpoint. No id_token, so no signature, issuer or audience check. |
| W2b | UNSURE | AuthSchemeSeeder.cs:332 | Constant-time state comparison: searched src/Koan.Web.Auth for FixedTimeEquals and CryptographicOperations, no hits. The state check lives in ASP.NET OAuthHandler, not read. |
| W3 | SHARED(AuthSchemeSeeder.ApplyClaims) | AuthSchemeSeeder.cs:263-300 | sub or id to NameIdentifier; name or username to Name; avatar or picture to avatar. Role and extra claims only if MapRolesAndClaims, via UserInfoMapper.Map (src/Koan.Web.Auth/Infrastructure/UserInfoMapper.cs:8). |
| W4 | N/A | DiscordAuthModule.cs:16-18 | OAuth2 has no discovery document. Endpoints are hard-coded in the definition. |
| W5 | SHARED(AuthSchemeSeeder.BuildOAuthOptions) | AuthSchemeSeeder.cs:108-110 | ClientId and ClientSecret from ProviderOptions (src/Koan.Web.Auth.Abstractions/Options/ProviderOptions.cs). Callback fixed at /auth/{id}/callback. Adapter sets no secret or redirect. |
| W6 | SHARED(AuthSchemeSeeder.BuildOAuthOptions) | AuthSchemeSeeder.cs:102 | Sign-in scheme is AuthenticationExtensions.CookieScheme. SaveTokens not set in this branch. No refresh code in repo. |
| W7 | SHARED(AuthSchemeSeeder.Failed) | AuthSchemeSeeder.cs:157-162, 332-340 | Remote failure to Failed. Access denied redirected at :158-162. Logging of failure not traced further. |
| W8 | SHARED(AuthProviderPlan.Compile) | src/Koan.Web.Auth/Providers/AuthProviderPlan.cs:115-127 | No environment gate. Inactive ("configuration-required") unless configured, since Automatic is false. |

Project file (src/Connectors/Web/Auth/Discord/Koan.Web.Auth.Connector.Discord.csproj)
- Target net10.0; Nullable and ImplicitUsings enabled; description "Discord OAuth2 auth provider adapter for Koan.Web.Auth (self-registering defaults)."
- ProjectReference: src/Koan.Core/Koan.Core.csproj, src/Koan.Web.Auth.Abstractions/Koan.Web.Auth.Abstractions.csproj, src/Koan.Web.Auth/Koan.Web.Auth.csproj.
- No PackageReference, no bundled assets.

G. What is left
- G1 Discord-specific values: authorization endpoint https://discord.com/api/oauth2/authorize (DiscordAuthModule.cs:16).
- G1 token endpoint https://discord.com/api/oauth2/token (DiscordAuthModule.cs:17).
- G1 user-info endpoint https://discord.com/api/users/@me (DiscordAuthModule.cs:18).
- G1 scopes "identify" and "email" (DiscordAuthModule.cs:19).
- G1 provider id "discord" and display name "Discord" (DiscordAuthModule.cs:13-14).
- G1 icon path /icons/discord.svg (DiscordAuthModule.cs:15).
- G1 priority 150 (DiscordAuthModule.cs:20).
- G2 Adapter holds no generic logic. The definition feeds shared OAuth2 wiring: BuildOAuthOptions (AuthSchemeSeeder.cs:98-165, about 68 lines) and ApplyClaims (AuthSchemeSeeder.cs:263-300, about 38 lines).
- G3 Report override passes Version to module.Describe (DiscordAuthModule.cs:23). Version is not declared in this file; its source was not traced.
