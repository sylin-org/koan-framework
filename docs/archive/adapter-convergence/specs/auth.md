---
type: GUIDE
domain: web
title: "Layer page: auth"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: what auth keeps and consumes under the accepted core spec; written from inventory/auth.md,
    inventory/core-needs-auth.md and raw/auth-*.md; nothing is implemented
---

# Layer page: auth

Method: [README](README.md). Parent: [core](core.md), section 1 decision 3. Evidence: [auth inventory](../inventory/auth.md)
(**I**), [core needs](../inventory/core-needs-auth.md) (**N**). `Seeder` = `src/Koan.Web.Auth/Hosting/AuthSchemeSeeder.cs`,
`Plan` = `src/Koan.Web.Auth/Providers/AuthProviderPlan.cs`, `AS` = `src/Koan.Web.Auth.Server`. Not the 12-section template:
auth has no mandate or capability spec.

## 1. Why auth is not an adapter family

- **No backend election.** Each provider is its own ASP.NET scheme the user picks at sign-in; `Plan` elects only a
  default provider (`Plan:178-210`).
- **No capability negotiation.** Every connector declares a definition and nothing else (I §A A4); no `Supports*`.
- **The store's mechanics are not Koan's.** Google, Discord and Microsoft are data over `OpenIdConnectHandler` and
  `OAuthHandler<OAuthOptions>` (`Seeder:77`, `Seeder:84`); Atproto's are in the CarpaNet SDK (I, headline 4).

Chain: **auth layer** (`Koan.Web.Auth`: plan, seeding, cookie, claims, failure landing) → **protocol** (`oidc` and
`oauth2` on the ASP.NET handlers; a custom `IAuthProtocol` with its own handler) → **provider values**.

## 2. What a provider is, after

A provider is an `AuthProviderDefinition` (exists, `src/Koan.Web.Auth.Abstractions/Providers/AuthProviderDefinition.cs:11`)
plus at most one extension point.

| Provider | Today | Kept | What remains |
|---|---|---|---|
| Google | 22 | ~10 | id, name, icon, `https://accounts.google.com`, scopes `openid email profile` (`GoogleAuthModule.cs:12-18`) |
| Discord | 24 | ~12 | id, name, icon, three `discord.com/api` endpoints, scopes `identify email` (`DiscordAuthModule.cs:12-20`) |
| Microsoft | 216 | ~60 | definition + one issuer rule: consumers tenant id, `common`/`organizations`/`consumers` policy, `tid` to issuer segment (`MicrosoftOidcOptionsContributor.cs:16`, `:37-39`, `:74-104`) through `IIssuerRule` (new, section 6) |
| Generic path | 1,184 (layer) | ~1,000 | ASP.NET options and events for both protocols (`Seeder:98-162`, `:167-255`); self-hosted authority resolution. `Plan` states move to the node (section 3) |
| Test | 1,102 | ~650 | `/.testoauth` routes, persona cookie and login page, `roles`/`perms`/`claim.*` vocabulary, simulator identity shape (I, irreducible); its token side on shared primitives (section 4) |
| Atproto | 2,675 | ~1,600 | ~1,000 protocol (DID and handle resolution, PAR with DPoP, client metadata, `iss` binding, scope ceiling, XRPC, service-auth JWTs, multikey; I, irreducible) + ~600 handler, options, rows and types |

## 3. What auth consumes from core

| Core part | Auth use | Copies it removes |
|---|---|---|
| `BoundedMemo` with expiry and leases (core 5.1) | Discovery documents per authority; Atproto clients per DID, rented while a request uses them | `RequestHostOidcConfigurationManager.cs:88`; `ClientCache.cs` (~130); Test's unbounded dictionaries (`DevTokenStore.cs:18`) |
| `AdapterNode`, five states (core 5.2, 5.3) | One node per provider, **not a required node**: its state shows in facts and health detail and never makes the host unready; no probe, so the reach tier is skipped. `Plan` today → node: `unavailable` → unavailable; `disabled` (`explicitly-disabled`) → inactive, reason `disabled`; `inactive` (`configuration-required`) → inactive, reason `not configured`; eligible → ready, or pending while a custom scheme or a data dependency is outstanding | The state half of `Plan:99-176`; `Seeder:87-92` becomes a compose-tier check that reports on the node instead of throwing |
| `AdapterHttp` handler, `HttpProfile` (core 5.5, 12 Q3) | The handler alone, set as `BackchannelHttpHandler` on the ASP.NET OIDC and OAuth options, for token, userinfo and discovery calls; Atproto's user-directed fetches with the no-redirect, no-private-address option. Each provider definition passes an `HttpProfile` (timeouts, secret headers and query keys, provider bodies never captured, no secret expected for a public client); there is no `AdapterProfile`. Atproto keeps its DPoP nonce resend (`AtprotoSessions.cs:555`): a protocol step, not a transport retry | `SelfHostedBackchannelHandler` wrapping (`Seeder:113`); `AtprotoHttp.cs:26-206` (~145) |
| `CredentialResolver`, `Secret` (core 5.6, mandate Secrets) | Client id and secret per provider; the `HttpProfile` says no secret is expected for Atproto's public client; fixed-time compare wherever a secret or verifier is checked | `ProviderOptions` secret read (`Seeder:182`); Atproto's own refusal (`AtprotoProtocol.cs:24`); Test's `string.Equals` (`TokenController.cs:33`, `:82`) and source defaults (`TestProviderOptions.cs:12-13`) |
| `KoanEnv.Gate` (core mandate Environment) | Test provider presence, as a `KoanMagic` (decision 1); Atproto's dev origins and dev PLC, `DevelopmentOnly` | Test `IsActive` (`TestProviderOptions.cs:44`); Atproto ×5 already on it (I §F F7) |
| `AdapterFailureKind` → `SignInFailure` (core 5.8) | One protocol failure map in the auth layer: OAuth and OIDC error codes and SDK codes (`invalid_grant`) to kinds, kinds to `SignInFailure` | `Seeder.Failed` (`Seeder:332`), Atproto `Classified` (`AtprotoSessions.cs:181`), Test's OAuth error writers |
| `AdapterWorker`, `TimeProvider` (core 5.9, 5.10) | Expired pending-state and session sweeps; token and JWT time checks | `AtprotoSessionSweep.cs` (41); Test sweep on lookup (`DevTokenStore.cs:120-126`); `AS` `OAuthArtifactCleanupService` |

Not consumed: probe (no provider has one, I §E E4), names (auth names nothing, N), routes and `auto` (no connection
strings; `Automatic` means "active without configuration", `Plan:125`).

## 4. What stays in the auth layer, and what belongs elsewhere

| Part | Owner | Copies it removes |
|---|---|---|
| Discovery and metadata caching, on `BoundedMemo` with expiry | `Koan.Web.Auth` | Gen per-base manager; Atproto's per-sign-in fetch (`AtprotoSessions.cs:144`, `TimeSpan.Zero`) |
| Consume-once codes with TTL: no layer part (consultant ruling Q8). Test's codes are a core `BoundedMemo` with expiry, consumed by removal; Atproto keeps its pending-row store | the code's owner | `DevTokenStore.cs`; `AtprotoSessionStore.cs:27-68`; `AS` `AuthorizationCode` stays an entity of the server |
| PKCE, state and nonce verification; base64url | `Koan.Web.Auth` (moved from `AS` `Pkce.cs:22`, `OpaqueToken.cs`; `AS` already references it) | Test `TokenController.cs:36-48`, `:129-134` |
| Claims and identity: `ProviderLogin` (new) builds the principal and `ExternalIdentity` from provider, subject, name, avatar, verified emails | `Koan.Web.Auth` (from `Seeder:263-316`, made public) | Atproto `AtprotoSessions.cs:88-104` |
| One remote-failure answer and one correlation-cookie policy, public to custom handlers | `Koan.Web.Auth` (`Seeder.Failed`, `RequestSchemeAdaptiveCookieBuilder`) | Atproto `AtprotoAuthModule.cs:61-75`, `:83` |
| Public origin and path base | `Koan.Web` (`KoanWebBaseUrl`, `ApplicationPaths`) | four resolvers (I, "same check": `AS` `RequestHost.cs:20`, Gen, Test, Atproto) |
| Signing keys, JWT signing, generic JWT time and size checks | `Koan.Security.Trust` | Test per-process key (`JwtTokenService.cs:30`); Atproto checks (`AtprotoServiceAuth.cs:134-174`) |

## 5. Atproto as a consumer of data

Atproto keeps its grant and pending authorization in two `[FrameworkEntity]` rows and refuses to start unless the
elected store can replace conditionally (`AtprotoAuthModule.cs:93-100`, reading `DataCaps.Write.ConditionalReplace`).
After: the Atproto provider node declares a dependency on the data node of `AtprotoSession`, naming
`IConditionalWriteRepository` (core 5.2). The check reads that entity's `CapabilityBinding` (core 4), never a
`DataCaps` value. A store without it leaves the provider **unavailable** with reason "missing dependency" and a
correction; the host still starts. The fleet-wide refresh claim (`AtprotoSessions.cs:428-521`, ~230 lines with the
CAS commit) moves onto the data tool core 12 Q5 names, when jobs are reviewed; until then Atproto keeps it.

## 6. Disagreements, decided

| Disagreement (I, "same question") | Decision | Changes |
|---|---|---|
| Correlation cookie: app root and scheme-adaptive vs callback path, `Lax`, env-gated secure | App root path base, scheme-adaptive, one policy | Atproto |
| `ProviderOptions.CallbackPath`: ignored vs honoured only if equal to a constant | Always `/auth/{id}/callback`; the option is removed | Atproto (its constant already equals it, `Constants.cs:9`) |
| Remote failure with no landing named: ASP.NET's answer vs JSON 400 | Landing if named; else `400`, `no-store`, the `SignInFailure` code | Gen, Atproto |
| `SaveTokens`: `false` (oidc) vs unset (oauth2) | `false` for every scheme; a provider that keeps upstream tokens uses its own grant row | Gen (oauth2 stated) |
| Subject and `ProviderKeyHash` built in two places | One `ProviderLogin`; the protocol supplies the subject (DID for Atproto) | Atproto |
| Issuer rule: whole `OpenIdConnectOptions` handed over; an earlier validator silently wins | `IIssuerRule` (new): `Validate(issuer, token)`; a second rule for one provider fails composition | Microsoft; `IOidcOptionsContributor` removed |
| `RequireHttpsMetadata`: off for any http authority vs https-only outside Development | http metadata is a `KoanMagic` through `KoanEnv.Gate` (refused in Production only) | Gen |
| Test vs `AS`: verifier and secret compare, code binding, base64url | Test moves now onto the layer's PKCE and base64url, `Secret` compare, and `redirect_uri` bound at redemption. Folding Test into `AS` (plus a persona login page) is a later, separate decision | Test |
| Dev-only surface present in Production | The standard gate (decision 1, section 7) | Test |

## 7. Removed, order of work, decisions

**Removed:** `AuthProviderPlan`'s state strings; `IOidcOptionsContributor`; `ProviderOptions.CallbackPath`;
`AuthOptions.Bff`, `RateLimit`, `Tokens`, `ReConsent` (no reader, I, Confidence); Test's `JwtSigningKey`,
`JwtAlgorithm`, `DefaultRoles`, `PersistPersona`, its `Base64UrlEncode` and default credentials; Atproto's
`ClientCache`, `AtprotoHttp` socket handling, cookie and failure wiring, and `Constants.PdsServiceType`.

**Order of work** (after core steps 1–3 and 5):
1. `ProviderLogin`, public `Failed` and cookie policy, `SaveTokens`, callback path: Gen first, then Atproto.
2. PKCE, state and base64url move from `AS` into `Koan.Web.Auth`; Test and `AS` consume them; `Secret` compares.
3. Provider nodes replace `Plan` states; Atproto's data dependency becomes a node dependency.
4. `IIssuerRule`; Microsoft moves.
5. Atproto onto `BoundedMemo` leases and `AdapterHttp` with the user-directed option.
6. Proved on the **generic path** (both protocols, a real round trip against the Test simulator, as
   `tests/Suites/Auth/Koan.Web.Auth.Integration.Tests` does today) and **Atproto** (custom protocol, data dependency).

Decided by the owner on 2026-12-02.

| # | Question | Decision |
|---|---|---|
| 1 | Test provider outside Development: `Enabled=true` opens it anywhere today (`TestProviderOptions.cs:10`), a split recorded in WEB-0045 | The standard gate. The provider declares a `KoanMagic` and passes it to `KoanEnv.Gate`. Development: on. Staging, Test and CI: on when `Enabled=true`. Production: on only when `Enabled=true` and the magic is unlocked, with a warning at boot. No one should run it in Production; a host that unlocks it has said it knows what it is doing. WEB-0045's split stays, now stated through the gate. |
