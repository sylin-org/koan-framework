---
type: ASSESSMENT
domain: web
title: "Auth family: what it needs from the core adapter layer"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: classification from the auth inventory (auth.md and raw/auth-*.md) against specs/data.md section 13; no new source reading beyond those reports
---

# Auth: needs from the core adapter layer

Source: [auth.md](auth.md) (rows cited as `auth.md §X Qn`) and its raw reports. Six "adapters": Google, Discord,
Microsoft, the generic OIDC/OAuth path in `src/Koan.Web.Auth` (Gen), Test, Atproto.

**Are auth connectors adapters?** Mostly not, in the ARCH-0151 sense. There is no backend election: each provider
is its own ASP.NET scheme that the user picks at sign-in, and `AuthProviderPlan` only elects a *default* provider
(`Plan:178-210`). There is no capability negotiation: every connector's A4 is "definition only", no `Supports*`
(`auth.md §A A4`). Three of five connectors are pure data over two maintained ASP.NET handlers (`auth.md` headline 1–2).
The "store" is a remote identity protocol whose mechanics ASP.NET or CarpaNet own. Atproto is the exception: it
implements `IAuthProtocol`, runs its own handler, and is a *consumer* of the data layer
(it refuses to start without `ConditionalReplace`, `AtprotoAuthModule.cs:100`). The chain is auth layer → protocol
(oidc / oauth2 / custom) → provider values; core parts matter mainly to Gen and Atproto.

## Section 13 items

| Core part (data.md §13) | Auth needs it | Copies today | What auth needs that data's wording does not cover |
|---|---|---|---|
| Bounded single-flight async memo | yes | 3: Gen config manager per back-channel base (`RequestHostOidcConfigurationManager.cs:88`), Atproto `ClientCache` (`ClientCache.cs:9`), Test unbounded dictionaries (`DevTokenStore.cs:18`) | Rent/lease with disposal of an entry still in use when evicted or retired (Atproto rent/lease/retire); per-entry expiry |
| Dependency graph, node states, init pipeline | yes | 2: `AuthProviderPlan` states unavailable/disabled/inactive/eligible with reason and correction (`Plan:99-176`); Atproto Start check (`AtprotoAuthModule.cs:93-100`) | A provider node that depends on a data entity's capability; a custom-protocol scheme that must exist before seeding (`Seeder:87-92`, a throw today) |
| Capability binding by interface | differently | 0 capability interfaces; 2 extension interfaces: `IOidcOptionsContributor` (Microsoft), `IAuthProtocol` (Atproto) | Auth binds protocol extensions, not store capabilities; it consumes data capabilities (`DataCaps.Write.*` read by value in Atproto, `auth.md §A A4`) |
| Connection resolution, discovery, `auto`, bounded client cache | differently | 0 connection strings; `auto` = `Automatic` flag (`Plan:125`); client cache only in Atproto (`ClientCache.cs`, keyed by DID) | "auto" means "active without configuration" (Test in Development), not "discover a server"; clients are per remote principal, not per route |
| One probe contract | no (today) | 0: E4 ABSENT for all six (`auth.md §E E4`) | Nothing today; a provider-reachability probe would be the auth case |
| HTTP client: retry scope, timeout, bounded capture, redaction | yes | 2: Gen wraps the ASP.NET back-channel (`Seeder:113`, `SelfHostedBackchannelHandler`); Atproto own (`AtprotoHttp.cs:26-206`) | SSRF guard and no redirects for user-directed endpoints; protocol-driven single retry (DPoP nonce, `AtprotoSessions.cs:555`); provider bodies never logged (`AtprotoAuthenticationHandler.cs:88`) |
| Credential resolution | yes | 2 paths: `ProviderOptions` merge (`ProviderOptions.cs:36`, `Seeder:182`); Test defaults in source (`TestProviderOptions.cs:12-13`) | Per-provider client id/secret pairs; a public client where a secret must be *absent* (`AtprotoProtocol.cs:24`) |
| Name composition | no | 0: auth names nothing in a store; Atproto row ids are SHA-256 keys over data entities (`StorageKeys.cs:16`) | — |
| Failure classification from native codes | differently | 4: `Seeder.Failed` (`Seeder:332`), Atproto `Classified` (`AtprotoSessions.cs:181`), Microsoft issuer exception, Test OAuth JSON errors | Target vocabulary is the user-facing `SignInFailure` landing (`src/Koan.Web.Auth/Infrastructure/SignInFailure.cs:7`), not transient/permanent retry kinds; sources are SDK error codes (`invalid_grant`) |

## Parts not in that list

| Part | Copies today | Other family plausibly needs it | Where it belongs |
|---|---|---|---|
| Secret handling: constant-time compare, redaction in logs and facts | 2: `AS` `OAuthProtocolEndpoints.cs:550-554`; Test `TokenController.cs:33` (non-constant) | yes: AI keys (I9), messaging signing (M8) | core |
| Clock, expiry and sweep of expired items | 4: Test `DevTokenStore.cs:120-126`; Atproto refresh-ahead and `AtprotoSessionSweep.cs`; JWT time checks `AtprotoServiceAuth.cs:134-174`; `AS` `OAuthArtifactCleanupService` | yes: data TTL, cache expiry | core |
| Environment gating of development conveniences | 2: `TestProviderOptions.cs:44`; Atproto ×5 (`auth.md §F F7`) | yes: every family | core (exists as `KoanEnv.Gate`) |
| Fleet-wide claim/lease over a row | 1: Atproto `AtprotoSessions.cs:428-521`, `SessionClaim.cs` | yes: jobs, messaging consumers | core |
| Purpose-scoped protection of persisted state | 2: Atproto `AtprotoSessionStore.cs:208`; `AS` encrypted key store (`PersistedIssuerKeyStore.cs:24`) | plausibly: storage, cache at rest | core |
| Public origin / path base resolution | 4 resolvers (`auth.md` "same check" table) | yes, but Web and MCP, not adapter families | Koan.Web, not core adapter layer |
| Signing keys and JWT signing/verification | 3: `AS` keys, Test on `EcdsaKeyRing`, Atproto own secp256k1 (`AtprotoSigningKey.cs`) | yes: messaging signing | Koan.Security.Trust, not core adapter layer |
| Metadata / discovery document caching | 2: Gen (`RequestHostOidcConfigurationManager.cs:88`), Atproto none (`AtprotoSessions.cs:144`) | no | auth layer (on the core memo) |
| Consume-once pending state with TTL (state, codes) | 3: Atproto `AtprotoSessionStore.cs:27-68`, Test `DevTokenStore.cs:31-77`, `AS` `AuthorizationCode` | no | auth layer |
| PKCE, state, nonce and code verification | 2: `AS` `Pkce.cs:22`, Test `TokenController.cs:36-48` (+ ASP.NET, CarpaNet) | no | auth layer |
| Claims to `ExternalIdentity` mapping | 2: `Seeder:263-316`, Atproto `AtprotoSessions.cs:88-104` | no | auth layer |
