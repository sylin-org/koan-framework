---
type: GUIDE
domain: web
title: "Adapter convergence: auth lane ledger"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: reviewed
  scope: progress record of the phase 4 auth lane on branch adapter/auth; folded into LEDGER.md at each merge
---

# Auth lane ledger

The lane's record on branch `adapter/auth`. The consultant folds it into [LEDGER.md](LEDGER.md) at each merge point.
Cards: [phase 4, auth](tasks/phase-4-auth.md).

## RESUME HERE

> **Next task:** merge point 1 (rebase onto `arch/greenfield-v2`, re-prove, message the consultant), then A5
> **State:** A1–A4 committed; core commit `c2c0a625b` (Q4, Q5) sent for cherry-pick; asked whether core's inactive rule takes `Disabled`; plan accepted with rulings Q1–Q11 (A10 dropped)
> **Branch base:** `edebecde8`

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| plan | Cards and design questions | Done | plan | — |
| A1 | One login, one failure answer, one cookie policy | Done | auth 1 | six suites, forge, docs-lint |
| A2 | Protocol primitives in the layer; the Test provider on them | Done | auth 2 | six suites, forge, docs-lint |
| A3 | The Test provider behind the standard gate | Done | auth 3 | six suites, forge, docs-lint |
| A4 | Provider nodes replace the plan's states (merge point 1) | Done | auth 4 | six suites, forge, docs-lint, conformance × 5 |
| A5 | The back-channel on core HTTP; discovery cached once | Not started | | |
| A6 | `IIssuerRule`; Microsoft moves | Not started | | |
| A7 | One protocol failure map | Not started | | |
| A8 | Atproto on core parts (merge point 2) | Not started | | |
| A9 | Atproto's data dependency is a node dependency | Not started | | |
| ~~A10~~ | Consume-once pending state in the layer | Dropped (Q8) | — | — |

## Base

On `edebecde8`, docker-free: see the table below (measured before any slice).

| Suite | Passed | Skipped | Time |
|---|---|---|---|
| `tests/Koan.Web.Auth.Tests` | 199/199 | 0 | 1 s |
| `tests/Koan.Web.Auth.Atproto.Tests` | 189/190 | 1 | 6 m 34 s |
| `tests/Suites/Auth/Koan.Web.Auth.Integration.Tests` | 64/64 | 0 | 18 s |
| `tests/Suites/Auth/Koan.Web.Auth.Server.IntegrationTests` | 109/109 | 0 | 40 s |
| `tests/Suites/Auth/Koan.Web.Auth.Server.Tenancy.Tests` | 4/4 | 0 | 21 s |
| `tests/Suites/Integration/Identity/Koan.Identity.Logins.Tests` | 14/14 | 0 | 19 s |

## Design questions sent to the consultant (2026-12-03)

Plan `c6065ef7b` accepted: A1–A9, merge points after A4 and A8.

| # | Question | Ruling |
|---|---|---|
| Q1 | Conformance for a provider node with no probe | Derive core's `AdapterConformance` per provider node, as storage's Local store does (`LocalConformance`, `adapter/storage` `4adf92a12`); a separate auth spec only after naming the inherited spec that cannot fit |
| Q2 | Scheme seeding as the provider node's step | Yes: a Validate-tier step; `AuthModule.Start` stops seeding; a failure is the node's verdict, never a throw (A4) |
| Q3 | `HttpProfile` on `AuthProviderDefinition` | Yes, with one layer default (A5) |
| Q4 | Response-size bound | Core: `HttpProfile.MaxResponseBytes` (null = unbounded), enforced by `AdapterHttp` on success, classified `InvalidResponse`; a core-only commit to the consultant |
| Q5 | The handler an SDK or ASP.NET receives | (a), from the node's own bound client (`AdapterNode.Http`) where the node declares `AdapterProfile.Http`; any core gap joins the Q4 commit; SDK case stated in core 5.5 |
| Q6 | — | Leave it |
| Q7 | Atproto's data capability | A9 waits for the data lane's D8 and for merge point 2 |
| Q8 | Consume-once part | Drop A10: Test codes on `BoundedMemo` with expiry (consume = remove, in A2); Atproto keeps its pending-row store; spec 4 amended in A2 |
| Q9 | Security.Trust JWT checks | Register row (RU1), not in phase 4 |
| Q10 | Public origin | Fold into A5 and A8 on `KoanWebBaseUrl.Resolve`; a `Koan.Web` change only after asking |
| Q11 | No-landing failure answer | Yes, in A1, listed as app-visible |

## Consolidation register (lane)

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| RU1 | plan | Generic JWT size, duplicate-claim and time-window checks in Atproto service auth (`AtprotoServiceAuth.cs:134-174`, `:196-202`) beside `Koan.Security.Trust`'s token validation | `Koan.Security.Trust` (auth spec 4) | outside the lane's projects; consultant |
| RU2 | plan | Four public-origin resolvers: `Koan.Web.Auth.Server/Protocol/RequestHost.cs:20`, `RequestHostOidcConfigurationManager.cs:68-86`, Test `AuthorizeController.cs:111` with `OidcDiscoveryController.cs:27`, `AtprotoSessions.cs:50-69` | `Koan.Web` `KoanWebBaseUrl` (auth spec 4) | Q10, A5/A8 |
| RU3 | A4 | Atproto's client-identity check runs twice: as `IAuthProtocol.Validate` (now the node's verdict) and again after the URL store is read, as a throw at module start (`AtprotoProtocol.EnsureClientIdentity`) | the `auth:atproto` node's step | A8 |

## Entries

### A1 · One login, one failure answer, one cookie policy (auth 1)

**What changed.** `ProviderLogin` (new, `Koan.Web.Auth.Infrastructure`) holds the login's claims (identifier, name, avatar,
kept when the handler set them) and the `ExternalIdentity` with its `ProviderKeyHash`; the seeder's `ApplyClaims` and
`Login` and Atproto's `Principal` and `External` call it. `RemoteScheme` (new, `Koan.Web.Auth.Hosting`) is the common
policy of every remote scheme: sign-in to the Koan cookie, callback `/auth/{id}/callback`, `SaveTokens = false`, the
scheme-adaptive correlation cookie, and `SignInFailureReturn.Remote` as the remote-failure answer. The seeded OAuth and
OIDC schemes and Atproto's handler apply it; the seeder's own `Failed` and correlation wrap are gone.
`SignInFailureReturn.Fail` is the one answer for a sign-in that cannot complete: the landing when named, else a `Problem`
whose word is the code, `no-store`. Atproto's handler answers its challenge and callback failures through it.
`ProviderOptions.CallbackPath` is deleted with Atproto's check of it; `AuthOptions.Bff`, `RateLimit`, `Tokens` and their
option types are deleted (no reader).

**Public surface.** Added: `ProviderLogin.Claim`, `ProviderLogin.Identity`, `ProviderLogin.AvatarClaim`,
`RemoteScheme.CallbackPath`, `RemoteScheme.Configure`, `SignInFailureReturn.Fail`, `SignInFailureReturn.Remote`.
Removed: `ProviderOptions.CallbackPath`, `AuthOptions.Bff` / `RateLimit` / `Tokens`, `BffOptions`, `RateLimitOptions`,
`TokensOptions`.

**App-visible changes.**
- A sign-in that fails with no failure landing named now answers `400` (`403` for a refusal at the provider) with a
  `Problem` whose `word` is the `SignInFailure` code, `Cache-Control: no-store`. Before: the seeded schemes let ASP.NET
  throw (a `500`), Atproto answered JSON `{"error":"atproto_authentication_failed"}` on the callback and an HTML page on
  the challenge.
- `Koan:Web:Auth:Providers:{id}:CallbackPath`, `Koan:Web:Auth:Bff`, `:RateLimit` and `:Tokens` are no longer read.
- Atproto's correlation cookie follows the request scheme (as the seeded schemes' did) instead of `Secure` outside
  Development.

**Proof.**

| Suite | Passed | Skipped | Time |
|---|---|---|---|
| `Koan.Web.Auth.Tests` | 199/199 | 0 | 2 s |
| `Koan.Web.Auth.Atproto.Tests` | 189/190 | 1 | 8 m 34 s |
| `Koan.Web.Auth.Integration.Tests` | 64/64 | 0 | 11 s |
| `Koan.Web.Auth.Server.IntegrationTests` | 109/109 | 0 | 21 s |
| `Koan.Web.Auth.Server.Tenancy.Tests` | 4/4 | 0 | 25 s |
| `Koan.Identity.Logins.Tests` | 14/14 | 0 | 2 m 11 s |
| `forge-verify -DockerFree` | pass | | |
| `docs-lint` | pass | | |

Counts match the base: the two changed specs replace the two they rewrite, and the `CallbackPath` assertion left
`ProtocolGuards` inside an existing spec. Times are with all six suites and forge running side by side. Built clean:
the touched projects, the connectors, `Koan.Identity`, `Koan.Identity.Tenancy`, `Koan.Identity.Web`, `Koan.Tenancy.Web`.

New or changed specs: `FailureLandingSpec.Without_a_landing_a_failed_callback_answers_its_code_as_a_problem` (seeded
scheme), `FailedSignInReturn.Without_a_landing_a_failure_answers_its_code_as_a_problem` (Atproto challenge and callback).

**Deviations.**
- `AuthOptions.ReConsent` stays: `AuthController.cs:62` reads it. The inventory and spec 6 counted it unread.
- Verified emails stay in the seeder's userinfo mapping, not in `ProviderLogin` (spec 4 names them there): only the
  OIDC userinfo path has them, and Atproto has none, so a shared part would carry one caller's rule.
- `RemoteScheme.Configure` creates the scheme's `Events` when the handler left them null (Atproto's options do): the
  first run of `Identity.Logins` caught it as a `500` on every challenge.
- Atproto's "more access is needed" page (missing scopes after a step-up) stays; it is a kept sign-in, not a failure.

### A2 · Protocol primitives in the layer; the Test provider on them (auth 2)

**What changed.** `Pkce` moves from `Koan.Web.Auth.Server` to `Koan.Web.Auth.Infrastructure`, public: `MethodS256`,
`IsValidChallenge`, `Challenge(verifier)`, `Verify(verifier, challenge)`; the comparison is `Secret` equality (fixed
time). The authorization server and the Test provider verify through it. Base64url is the BCL's
`System.Buffers.Text.Base64Url` everywhere; `OpaqueToken.Base64Url` and Test's `Base64UrlEncode` are deleted. The
server's browser-binding check (R11) and Test's client-secret checks (authorization code and client credentials)
compare through `Secret`. Test's token endpoint redeems a code only at the `redirect_uri` it was issued for. Test's
codes live in a core `BoundedMemo` with a five-minute expiry on the host `TimeProvider`; redeeming removes the code
(ruling Q8). Spec 4's consume-once row is amended to the ruling.

**Public surface.** Added: `Koan.Web.Auth.Infrastructure.Pkce`, `DevTokenStore.Grant`, `DevTokenStore.CodeLifetime`,
`DevTokenStore.TryRedeemCode(code, out Grant)`. Changed: `DevTokenStore.IssueCode` takes the `redirect_uri` instead of a
lifetime (one overload). Removed: the 8-argument `IssueCode`, both `TryRedeemCode` out-list overloads,
`TestProviderOptions.JwtSigningKey`, `JwtAlgorithm`, `DefaultRoles`, `PersistPersona`.

**App-visible changes.**
- The Test provider refuses a code redeemed at another `redirect_uri` (`invalid_grant`), and an empty configured or
  presented client secret never matches.
- `Koan:Web:Auth:TestProvider:JwtSigningKey`, `:JwtAlgorithm`, `:DefaultRoles` and `:PersistPersona` are no longer
  read (they never were).

**Proof.**

| Suite | Passed | Skipped | Time |
|---|---|---|---|
| `Koan.Web.Auth.Tests` | 199/199 | 0 | 1 s |
| `Koan.Web.Auth.Atproto.Tests` | 189/190 | 1 | 1 m 11 s |
| `Koan.Web.Auth.Integration.Tests` | 66/66 | 0 | 13 s |
| `Koan.Web.Auth.Server.IntegrationTests` | 109/109 | 0 | 21 s |
| `Koan.Web.Auth.Server.Tenancy.Tests` | 4/4 | 0 | 5 s |
| `Koan.Identity.Logins.Tests` | 14/14 | 0 | 18 s |
| `forge-verify -DockerFree` | pass | | |
| `docs-lint` | pass | | |

Integration.Tests gains the two new specs (64 → 66).

New specs: `TestProviderCodeSpec.A_code_redeemed_at_another_redirect_uri_is_invalid_grant`,
`TestProviderCodeSpec.A_code_is_redeemed_once` (Integration.Tests, on the Kestrel host `FailureLandingSpec` starts).

**Deviations.**
- The card moved base64url into the layer; the BCL already has it (`Base64Url.EncodeToString`), so it is deleted rather
  than moved.
- `OpaqueToken` stays in the server: only the server mints opaque handles.
- Atproto names `CarpaNet.OAuth.Crypto.Pkce` in full: the SDK generates Atproto's verifier, and its `Pkce` now meets the
  layer's in the same file.

### Core commit for rulings Q4 and Q5 (`c2c0a625b`, sent for cherry-pick)

Only `src/Koan.Core`, `tests/Suites/Core` and `specs/core.md`. `HttpProfile.MaxResponseBytes` bounds a successful body
in `AdapterHttp`'s pipeline (declared length at once, undeclared as read; `InvalidResponse`). `AdapterHttp.Handler()`
hands a bound client's own pipeline to an SDK or ASP.NET, with the credential for the route's origin. The async-suffix
spec's external list gains the two `HttpContent` overrides. Proof: Core.Tests 540/540 (5 new), Core.Probe.Tests 20/20,
forge, docs-lint.

### A3 · The Test provider behind the standard gate (auth 3)

**What changed.** `TestProviderGate` (new, Test connector) is the one decision, made once per host:
Development on; Staging, Test, CI on with `Koan:Web:Auth:TestProvider:Enabled=true`; Production on only with that and
`Koan:AllowMagicInProduction=true` (its `KoanMagic`, read from the host's configuration), and the module warns at boot.
Off, a convention takes the simulator's controllers out of the MVC application model, and its two provider
definitions are unavailable with the gate's reason. The module's report reads the same gate.

**Public surface.** Added: `TestProviderGate` (`Magic`, `Verdict`, `Serves`, `Reason`). Removed:
`TestProviderOptions.IsActive`; the controllers' `NotFound` checks and their unused constructor parameters.

**App-visible changes.**
- Production with `TestProvider:Enabled=true` alone no longer serves the simulator: it also needs
  `Koan:AllowMagicInProduction=true`, and then the host logs a warning at boot.
- Off, the simulator's routes answer 404 from routing (no controller) instead of from the controller.

**Proof.**

| Suite | Passed | Skipped | Time |
|---|---|---|---|
| `Koan.Web.Auth.Tests` | 199/199 | 0 | 1 s |
| `Koan.Web.Auth.Atproto.Tests` | 189/190 | 1 | 1 m 10 s |
| `Koan.Web.Auth.Integration.Tests` | 70/70 | 0 | 12 s |
| `Koan.Web.Auth.Server.IntegrationTests` | 109/109 | 0 | 20 s |
| `Koan.Web.Auth.Server.Tenancy.Tests` | 4/4 | 0 | 5 s |
| `Koan.Identity.Logins.Tests` | 14/14 | 0 | 11 s |
| `forge-verify -DockerFree` | pass | | |
| `docs-lint` | pass | | |

Integration.Tests gains the four gate specs (66 → 70).

New spec: `TestProviderGateSpec` (Integration.Tests), one test per row of the decision, seven hosts across Development,
Staging, Test and Production, each checking the login page, the token endpoint and the providers offered.

**Deviations.**
- "Not registered" is held at the application model, not in DI: `KoanModule.Register` has no host configuration, and
  a static environment snapshot would make one process's hosts share one answer. `DevTokenStore` and
  `JwtTokenService` stay registered and are never constructed when off; the definitions are registered and
  unavailable, which A4 turns into an inactive node.

### A4 · Provider nodes replace the plan's states (auth 4, merge point 1)

**What changed.** `AuthProviderPlan` stays the compile and election owner and declares one node per provider in the
host's graph: `auth:{id}`, family `auth`, not required, no probe, its profile's credential the client secret
(`CredentialResolver.Optional.FromOptions("Koan:Web:Auth:Providers:{id}:ClientSecret", …)`). What configuration
refuses is compiled once into a `StepVerdict`, never a throw: connector unavailable → `NotInstalled`; `Enabled=false` →
`Disabled`; neither explicit nor automatic → `NotConfigured` (inactive); missing fields, an unknown protocol, or an
`IAuthProtocol.Validate` correction → `Misconfigured`. Each node runs one Validate-tier step, `ProviderScheme`
(`auth.scheme`, ruling Q2): the refusal if there is one, else the provider's scheme, seeded for OIDC and OAuth2 with
`node.Credential` (the seeder no longer reads `ProviderOptions.ClientSecret`), or registered by the connector. A scheme
that cannot be built leaves the node `Misconfigured`; an eligible custom provider with no registered scheme leaves it
`NotInstalled`, retried. `AuthModule.Start` resolves the plan and no longer seeds. The challenge and bind actions await
the node and answer `503` `provider_unavailable` when it is not ready (the correction goes to the facts and the log,
never the response). Discovery lists an eligible provider whose node has not failed. The per-provider composition
observation is gone: the node's `koan.node.status` fact is the provider's state.

**Public surface.** `AuthProviderInfo` loses `State`, `Reason` and `Correction`, and gains `Node` (`AdapterNode`) and
`Status` (the node's). `AuthProviderPlan` takes `AdapterGraph` and `IServiceProvider`; `AuthProviderRoute` carries
`Refusal` (`StepVerdict?`) and `ElectionReason`. `AuthSchemeSeeder.Seed(route, clientSecret, services)` seeds one
provider (the all-routes `Seed(services)` is deleted). New: `ProviderScheme` (internal).

**App-visible changes.**
- A provider whose configuration is incomplete, whose protocol is unknown, or whose connector registers no scheme no
  longer stops the host: its node `auth:{id}` is unavailable with the correction, `/health/ready` stays healthy (no one
  requires a provider), discovery does not offer it, and its challenge answers `404` (refused by configuration) or
  `503` with word `provider_unavailable` (node not ready).
- Facts `koan.auth.provider.{eligible|inactive|…}` (subject `auth:provider:{id}`) are replaced by `koan.node.status`
  with subject `auth:{id}`. `koan.auth.provider.selected` and `koan.auth.provider.none` stay.
- Atproto in Production: a configured `Koan:Web:ApplicationUrl` that cannot name a client (plain HTTP, a port of its
  own) no longer refuses the start; `auth:atproto` is unavailable with the same correction
  (`AcceptedClientIdentity`'s two specs now read the node). The check after the application's URL store is read
  (`AtprotoProtocol.EnsureClientIdentity`, at module start) still throws: register RU3, A8.
- Unchanged throws, because they are the host's composition rather than one provider's: a duplicate protocol
  validator, a connector replacing `oidc`/`oauth2`, and an unknown or ineligible `PreferredProviderId`.

**Proof.**

| Suite | Passed | Skipped | Time |
|---|---|---|---|
| `Koan.Web.Auth.Tests` | 211/211 | 0 | 3 s |
| `Koan.Web.Auth.Atproto.Tests` | 192/193 | 1 | 4 m 4 s |
| `Koan.Web.Auth.Integration.Tests` | 71/71 | 0 | 17 s |
| `Koan.Web.Auth.Server.IntegrationTests` | 109/109 | 0 | 24 s |
| `Koan.Web.Auth.Server.Tenancy.Tests` | 4/4 | 0 | 6 s |
| `Koan.Identity.Logins.Tests` | 14/14 | 0 | 23 s |
| `forge-verify -DockerFree` | pass | | |
| `docs-lint` | pass | | |

Auth.Tests gains the twelve conformance specs (199 → 211); Atproto.Tests gains three (190 → 193); Integration.Tests
gains `ProviderNodeSpec` (70 → 71). Referencers built: Koan.Identity, Koan.Identity.Tenancy, Koan.Identity.Web,
Koan.Tenancy.Web, Koan.Identity.Tests.

New specs: `ProviderConformance` derived for `auth:google`, `auth:microsoft`, `auth:discord` and `auth:test`
(Auth.Tests, 4 × 3) and `AtprotoConformance` for `auth:atproto` (Atproto.Tests, 3), ruling Q1;
`ProviderNodeSpec.A_provider_that_cannot_serve_degrades_its_node_and_never_stops_the_host` (Integration.Tests). Plan and
seeder specs rewritten as node specs (refusals and node statuses in place of throws); `AuthEngineSwapSpec` and
`CustomProtocolSpec` read the node facts.

**Deviations.**
- `Disabled` shows as unavailable, not inactive: core's status rule turns only `NotConfigured` into inactive. Asked the
  consultant whether `Disabled` joins that rule (a one-line core change with one spec); until then the card's
  "explicitly disabled → inactive" holds only as the reason.
- "Pending while a custom scheme is outstanding" is an unavailable node with a scheduled retry (`NotInstalled`, not
  until-changed): the step has no pending verdict, and a scheme a connector registers later is found on the retry.
- The card names `BootstrapFailureSpec` for the host-up proof; that spec proves a different rule (a failing flow
  handler stops the host) and is unchanged. The proof is the new `ProviderNodeSpec`.
- The refusals are compiled in the plan, not in a compose-tier step: core runs Compose and Reach itself, and the plan
  already owns the one compile. The Validate step returns them.
