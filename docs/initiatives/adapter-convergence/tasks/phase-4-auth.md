---
type: GUIDE
domain: web
title: "Adapter convergence: phase 4 cards (auth)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: reviewed
  scope: task cards for the auth family, cut from specs/auth.md; paths and counts are as of authoring (branch
    adapter/auth at edebecde8) and must be verified
---

# Phase 4: auth

Read [BOOTSTRAP.md](../BOOTSTRAP.md), [specs/core.md](../specs/core.md), then [specs/auth.md](../specs/auth.md).
Auth is not an adapter family (core 1, decision 3): it has no mandate or capability spec, and consumes core parts.
The lane works on branch `adapter/auth` in its own worktree. Each card is one slice and one commit, with the lane's
record in [LEDGER-auth.md](../LEDGER-auth.md) (not `LEDGER.md`). Merge points are marked.

The projects are `Koan.Web.Auth.Abstractions`, `Koan.Web.Auth`, `Koan.Web.Auth.Server`, the five connectors under
`src/Connectors/Web/Auth` (Atproto, Discord, Google, Microsoft, Test) and their tests: `tests/Koan.Web.Auth.Tests`,
`tests/Koan.Web.Auth.Atproto.Tests`, `tests/Suites/Auth/*` (three projects) and
`tests/Suites/Integration/Identity/Koan.Identity.Logins.Tests` (Atproto login). The lane does not edit `Koan.Core`,
`Koan.Testing`, `Koan.Web` or `Koan.Data.*`; a change there goes to the consultant first.

**Every card's proof**: build of the projects touched and of every project referencing them (`Koan.Identity*`,
`Koan.Tenancy.Web`), the six auth suites above, `pwsh scripts/forge-verify.ps1 -DockerFree`,
`pwsh scripts/docs-lint.ps1`. Base counts are in the lane ledger.

## A1 · One login, one failure answer, one cookie policy

**Spec.** auth 4 (claims and identity; failure answer and cookie policy), 6 rows 1–5, 7 step 1.
**Deliver.** `ProviderLogin` (new, public, `Koan.Web.Auth`): from provider, subject, name and avatar it builds the principal's claims and the `ExternalIdentity` (`ProviderKeyHash` once). The seeder's `ApplyClaims`
and `Login` (`AuthSchemeSeeder.cs:263-316`) become its callers' mapping only. The remote-failure answer (`Seeder.Failed`,
`:332`) becomes public on `SignInFailureReturn`: landing when named, else `400`, `no-store`, the `SignInFailure` code.
The correlation-cookie policy (`RequestSchemeAdaptiveCookieBuilder`, app-root path base, scheme-adaptive) is public
for a custom handler. `SaveTokens = false` on both schemes. Callback is always `/auth/{id}/callback`.
Atproto adopts all four (`AtprotoSessions.cs:88-104`, `AtprotoAuthModule.cs:57-84`).
**Delete.** `ProviderOptions.CallbackPath` and Atproto's check of it (`AtprotoProtocol.cs:22`); Atproto's own principal
and identity builder, cookie settings and `OnRemoteFailure` JSON; `AuthOptions.Bff`, `RateLimit`, `Tokens`,
`ReConsent` and their option types (no reader).
**Proof.** Auth.Tests, Integration.Tests (failure landing, both protocols against the Test simulator), Atproto.Tests,
Identity.Logins.Tests; a spec that a failed callback with no landing answers `400` with the code on both a seeded
and the Atproto scheme.

## A2 · Protocol primitives in the layer; the Test provider on them

**Spec.** auth 4 (PKCE, state, nonce, base64url), 6 row 8, 7 step 2; core mandate Secrets; register R11.
**Deliver.** `Pkce` and the base64url function move from `Koan.Web.Auth.Server` (`Protocol/Pkce.cs`,
`Protocol/OpaqueToken.cs`) to `Koan.Web.Auth`, public; the server consumes them. Every secret or verifier comparison
goes through `Secret` (fixed-time): the server's hand-written compare (`OAuthProtocolEndpoints.cs:550-554`, R11) and
Test's (`TokenController.cs:33`, `:43`, `:82`). Test's token endpoint binds `redirect_uri` to the code at redemption
(`DevTokenStore` stores it). Test's codes live in a `BoundedMemo` with expiry; redeeming removes the code (ruling Q8).
Spec 4's consume-once row is amended: no layer part; Atproto keeps its pending-row store.
**Delete.** Test's `Base64UrlEncode` and PKCE block (`TokenController.cs:36-48`, `:129-134`); the server's
`FixedTimeEquals` helper; Test's unread options `JwtSigningKey`, `JwtAlgorithm`, `DefaultRoles`, `PersistPersona` and the
unused 8-argument `IssueCode` / 6-argument `TryRedeemCode` overloads.
**Proof.** Auth.Server.IntegrationTests (PKCE, refresh, hardening), Integration.Tests, Auth.Tests; a spec that a code
redeemed with another `redirect_uri` is `invalid_grant` on the Test provider.

## A3 · The Test provider behind the standard gate

**Spec.** auth 3 (`KoanEnv.Gate`), 7 decision 1; core mandate Secrets (no default credential outside the gate).
**Deliver.** The Test provider declares one `KoanMagic`. Development: on. Staging, Test, CI: on when
`Koan:Web:Auth:TestProvider:Enabled=true`. Production: on only when enabled and the magic is unlocked, with a boot
warning. Off means absent: definitions, controllers and token services are not registered, rather than registered and
answering 404 (`TestProviderOptions.cs:44`, six `!IsActive` checks). The default `test-client` / `test-secret` stay a
development default declared under the same magic.
**Delete.** `TestProviderOptions.IsActive` and the per-endpoint `NotFound` checks.
**Proof.** Integration.Tests; a spec per environment row of the decision (four hosts).

## A4 · Provider nodes replace the plan's states (merge point 1)

**Spec.** auth 3 (`AdapterNode`, `CredentialResolver`, `Secret`), 7 step 3; core 5.2, 5.3, 5.6.
**Deliver.** One `NodeDeclaration` per provider (`auth:{id}`, family `auth`, `Required = false`, no owner probe), with
`AdapterProfile.Credential` resolving the client secret. A compose-tier step maps today's plan: connector unavailable →
unavailable; explicitly disabled → inactive, `Disabled`; configuration required → inactive, `NotConfigured`; eligible →
ready, or pending while a custom scheme is outstanding. Scheme seeding is the node's Validate-tier step (ruling Q2);
`AuthModule.Start` stops seeding. Missing required fields and an `IAuthProtocol.Validate`
correction become the node's `Misconfigured` verdict, not a throw; a provider the seeder cannot register reports on its
node instead of throwing (`AuthSchemeSeeder.cs:87-92`). The secret reaches ASP.NET options from `node.Credential`.
`AuthProviderInfo`, the discovery controller and composition facts read the node's status.
**Delete.** `AuthProviderRoute`'s state and reason strings; `Plan:99-176` state compile (election stays); the
`ProviderOptions.ClientSecret` read in the seeder.
**Proof.** Core's `AdapterConformance` derived per provider node, as `LocalConformance` does for a node with no probe
(ruling Q1); Auth.Tests (`AuthProviderPlanTests` rewritten as node specs), Integration.Tests (`BootstrapFailureSpec`:
a misconfigured provider leaves the host up, its node unavailable, readiness healthy), Logins.Tests.

## A5 · The back-channel on core HTTP; discovery cached once

**Spec.** auth 3 (`AdapterHttp` handler, `HttpProfile`, `BoundedMemo`), 4 (discovery caching), 6 row 7.
**Deliver.** Each provider definition carries an `HttpProfile` with one layer default (timeout, secret query keys,
provider bodies never captured; ruling Q3). The provider node declares `AdapterProfile.Http`, and the handler both schemes
receive as `BackchannelHttpHandler` comes from the node's bound client (`AdapterNode.Http`; ruling Q5);
`SelfHostedBackchannelHandler` stays only as the outer rewrite for a relative (self-hosted) endpoint. Discovery
documents for a self-hosted authority are held in one `BoundedMemo` with expiry
(`RequestHostOidcConfigurationManager.cs:88-102`). `RequireHttpsMetadata = false` for an http authority is a `KoanMagic`
refused in Production only (`AuthSchemeSeeder.cs:181`). The server's and Test's public origin come from
`KoanWebBaseUrl.Resolve` (ruling Q10, RU2).
**Delete.** The `new HttpClientHandler()` back-channel (`AuthSchemeSeeder.cs:114`); the manager's own per-base cache.
**Proof.** Auth.Tests (`ServerAddressResolverTests`, `RequestHostOidcConfigurationManagerTests`), Integration.Tests
both protocols; a spec that an http authority is refused under Production.

## A6 · `IIssuerRule`; Microsoft moves

**Spec.** auth 6 row 6, 7 step 4.
**Deliver.** `IIssuerRule` (new, `Koan.Web.Auth`): `ProviderId` and `Validate(issuer, token)`. The layer installs it as the
issuer validator; two rules for one provider fail that provider's node (`Misconfigured`). Microsoft's validator
(`MicrosoftOidcOptionsContributor.cs:47-146`) becomes its rule; Google and Discord keep only their definitions.
**Delete.** `IOidcOptionsContributor` and its seeder loop (`AuthSchemeSeeder.cs:249-253`); the silent "a validator is
already set" return (`MicrosoftOidcOptionsContributor.cs:24-25`).
**Proof.** Auth.Tests (`MicrosoftOidcOptionsContributorTests` → rule specs, nine cases kept), Integration.Tests.

## A7 · One protocol failure map

**Spec.** auth 3 (`AdapterFailureKind` → `SignInFailure`); core 5.8.
**Deliver.** One `FailureMap` in `Koan.Web.Auth` from OAuth and OIDC error codes (`access_denied`, `invalid_grant`,
`invalid_client`, `temporarily_unavailable`, …) to `AdapterFailureKind`, and one table from kind to `SignInFailure`.
The seeded schemes' remote failure and Atproto's `Classified` (`AtprotoSessions.cs:181-186`) classify through it;
Atproto adds its SDK codes (`resource_metadata_fetch_failed`) as data.
**Delete.** Atproto's own code matching (`AtprotoSessions.cs:210`, `:492`) beyond the map.
**Proof.** Auth.Tests (a `FailureClassification`-style table spec), Atproto.Tests (`FailedSignInReturn`).

## A8 · Atproto on core parts (merge point 2)

**Spec.** auth 3 (`BoundedMemo` leases, `AdapterHttp` user-directed, `AdapterWorker`, `TimeProvider`), 7 step 5;
register R12.
**Deliver.** Atproto's clients per DID in a `BoundedMemo` with leases; its outbound calls through an `AdapterHttp` with
`UserDirected = true` (R12), bodies never captured and bounded by `HttpProfile.MaxResponseBytes` (core, ruling Q4); the expiry sweep on `AdapterWorker`; every clock read on the host
`TimeProvider`. The DPoP nonce resend stays Atproto's (a protocol step).
**Delete.** `ClientCache` (142), `AtprotoHttp`'s sockets, connect callback and guard (`AtprotoHttp.cs:26-76`);
`AtprotoSessionSweep` as a hosted service; `Constants.PdsServiceType`.
**Proof.** Atproto.Tests (`ClientCacheSpec` → lease specs on the memo, `ProtocolGuards`, `ResponseLimits`,
`StoreFaults`), Identity.Logins.Tests (`AtprotoLoginSpec`).

## A9 · Atproto's data dependency is a node dependency

**Spec.** auth 5; core 4, 5.2.
**Deliver.** The Atproto provider node depends on the data capability its rows need (conditional replace, insert-only,
conditional delete), read from the entity's `CapabilityBinding`. A store without it leaves the provider unavailable,
`MissingDependency`, with a correction; the host starts.
**Delete.** The four `Data<AtprotoSession, string>.Capabilities.Has(DataCaps.…)` reads (`AtprotoAuthModule.cs:99`,
`AtprotoSessionStore.cs:109`, `:152`, `:195`) and the start-time refusal.
**Proof.** Atproto.Tests (`StoreFaults`, `TestStore`), Logins.Tests; a host on a store without conditional write
starts with the provider unavailable and readiness healthy.
**Depends on** the data lane's D8 (per-entity capability binding) and merge point 2 (ruling Q7).
