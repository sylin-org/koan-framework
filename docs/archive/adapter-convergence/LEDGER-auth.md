---
type: GUIDE
domain: web
title: "Adapter convergence: auth lane ledger"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-06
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

> **Next task:** None (auth lane complete: A1–A9 done; A10 dropped by Q8)
> **State:** A1–A9 committed on `dev` (`ce18fc2f1`); rulings Q1–Q19 (A10 dropped)
> **Branch base:** `edebecde8`

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| plan | Cards and design questions | Done | plan | — |
| A1 | One login, one failure answer, one cookie policy | Done | auth 1 | six suites, forge, docs-lint |
| A2 | Protocol primitives in the layer; the Test provider on them | Done | auth 2 | six suites, forge, docs-lint |
| A3 | The Test provider behind the standard gate | Done | auth 3 | six suites, forge, docs-lint |
| A4 | Provider nodes replace the plan's states (merge point 1) | Done | auth 4 | six suites, forge, docs-lint, conformance × 5 |
| A5 | The back-channel on core HTTP; discovery cached once | Done | auth 5 | six suites, forge, docs-lint |
| A6 | `IIssuerRule`; Microsoft moves | Done | auth 6 | six suites, forge, docs-lint |
| A7 | One protocol failure map | Done | auth 7 | six suites, forge, docs-lint |
| A8 | Atproto on core parts (merge point 2) | Done | auth 8 | six suites, forge, docs-lint |
| A9 | Atproto's data dependency is a node dependency | Done | `ce18fc2f1` | build 0e; Auth 256/256; Auth.Integration 71/71; Atproto 180/181 (1 live skip); Logins 14/14 |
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
| Q12 | `Disabled` on an unrequired node | Shows inactive, like `NotConfigured`; a required one stays unavailable. Added by the consultant to the `AdapterGraph` status commit; A4's spec skipped with reason until it landed as `42c43e668`; unskipped |
| Q13 | Handler lifetime | As built; no node-level handler. An owner handing it to an SDK takes it from `node.Http` at use and rebuilds its SDK client when `node.Http` is another instance; stated once on `AdapterHttp.Handler()` (core doc commit) |
| Q14 | A provider node's credential travels in its protocol's body, not a header | `AdapterHttp` owns it: `CredentialHeader` decides whether HTTP carries the credential; with none the protocol carries it and the client holds it unsent. Core-only commit `75cd8f6e2`, landed as `5a0f62385` (two specs). The self-hosted provider: no core seam, no route; its back-channel reads the bound address at use, in one place |
| Q15 | `IIssuerRule`'s shape: Microsoft's check depends on the authority, and some authorities (B2C) keep the standard check | `IIssuerRule { string ProviderId; IssuerValidator? For(ProviderOptions provider); }`, the standard `IssuerValidator` type; asked once at seeding; null keeps the standard check; two rules for one provider fail its node (`Misconfigured`); the silent "already set" return goes; Microsoft keeps its cases plus a B2C one returning null |
| Q16 | Atproto's development origins and the user-directed handler | No core change. A request to an exact `DevelopmentAllowedOrigins` origin, in Development only (`KoanEnv.Gate.DevelopmentOnly`), goes through core's ordinary `AdapterHttp.Handler`; every other request through a `UserDirected` one, chosen per request by exact origin. `DevelopmentConnectHost` stays, as an Atproto `DelegatingHandler` on the development path that rewrites the request's host and keeps the origin's Host header. No sockets, no `ConnectCallback`; the https/default-port check stays Atproto's |
| Q17 | The expiry sweep | An `AdapterWorker` on `auth:atproto`, registered with the host so the host starts and drains it, waiting on the `TimeProvider` and sweeping while the node serves; its own timer and stop code go |
| Q18 | Clients per DID | `BoundedMemo` `Forget` + `Rent`, the fits check on every rent, no core change; the occasional extra rebuild recorded here |
| Q19 | Atproto's client-identity check after the URL store is read | In A8, as a capability by interface: `IAuthProtocolReadiness { ValueTask<StepVerdict?> Ready(string providerId, ProviderOptions options, IServiceProvider services); }`, implemented only by Atproto and asked by `auth.scheme`; `EnsureClientIdentity` becomes its `Misconfigured` verdict. The `ConditionalReplace` start throw waits for A9 |

## Consolidation register (lane)

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| RU1 | plan | Generic JWT size, duplicate-claim and time-window checks in Atproto service auth (`AtprotoServiceAuth.cs:134-174`, `:196-202`) beside `Koan.Security.Trust`'s token validation | `Koan.Security.Trust` (auth spec 4) | outside the lane's projects; consultant |
| RU2 | plan | Four public-origin resolvers: `Koan.Web.Auth.Server/Protocol/RequestHost.cs:20`, `RequestHostOidcConfigurationManager.cs:68-86`, Test `AuthorizeController.cs:111` with `OidcDiscoveryController.cs:27`, `AtprotoSessions.cs:50-69` | `Koan.Web` `KoanWebBaseUrl` (auth spec 4) | Q10, A5/A8; A8: Atproto already reads `KoanWebBaseUrl.Resolve` (`AtprotoSessions.BaseUrl`), nothing to fold |
| RU3 | A4 | Atproto's client-identity check runs twice: as `IAuthProtocol.Validate` (now the node's verdict) and again after the URL store is read, as a throw at module start (`AtprotoProtocol.EnsureClientIdentity`) | the `auth:atproto` node's step | Done in A8 (Q19): the second check is `AtprotoProtocol.Ready`, the node's verdict |
| RU4 | A8 | Core's `AdapterHttpSpec` proves the user-directed guard on four addresses; Atproto's deleted spec named thirteen (CGNAT, the documentation and translation ranges, link-local and unique-local IPv6, a mapped loopback) against the same tables (`AdapterHttp.cs:60-75`) | core's `AdapterHttpSpec` | Done: the non-public addresses join core's user-directed theory (11 cases), core-test-only commit, landed as `e6744b044`; the three public addresses stay unproved (consultant: no test seam), since `IsPublic` is private and a connect would reach the network |
| RU5 | A8 | The development path of Atproto's transport is core's ordinary handler, which follows redirects and an ambient proxy; before, no request followed a redirect. `Validate` sees only the first request, so a development PDS that redirects is followed wherever it points | core's `HttpProfile` (a no-redirect switch without `UserDirected`) or the development path | Closed, accepted as is: Development only, on origins the developer configured; no profile switch |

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
- `Disabled` shows as unavailable, not inactive, until the consultant's `AdapterGraph` status commit lands: ruled
  (Q12) that an unrequired node whose verdict is `Disabled` shows inactive, like `NotConfigured`, and the rule joins
  that commit rather than a lane commit. `AuthProviderPlanTests.Disabled_provider_is_an_inactive_node_with_reason_disabled`
  holds it, skipped with that reason; unskip when the commit lands.
- "Pending while a custom scheme is outstanding" is an unavailable node with a scheduled retry (`NotInstalled`, not
  until-changed): the step has no pending verdict, and a scheme a connector registers later is found on the retry.
- The card names `BootstrapFailureSpec` for the host-up proof; that spec proves a different rule (a failing flow
  handler stops the host) and is unchanged. The proof is the new `ProviderNodeSpec`.
- The refusals are compiled in the plan, not in a compose-tier step: core runs Compose and Reach itself, and the plan
  already owns the one compile. The Validate step returns them.

### A5 · The back-channel on core HTTP; discovery cached once (auth 5)

**What changed.** Each eligible OIDC and OAuth2 provider's node declares a route, its authority (OIDC) or token
endpoint (OAuth2), and `AdapterProfile.Http`: the definition's new `AuthProviderDefinition.Http`, or the layer's one
default `ProviderHttp.Default` (30 s; the protocol's secret query keys and the `DPoP` header never captured; no
`ReadCodes` or `RetryWait`, so provider bodies are never read; 1 MiB per response; no credential header) (ruling Q3).
Both maintained schemes receive the node's bound client's handler as `BackchannelHttpHandler` (ruling Q5); the
`new HttpClientHandler()` back-channel is gone. The step seeds the scheme again when `node.Http` is another instance
(ruling Q13). A self-hosted provider (relative endpoints: the Test provider) declares no route and no `Http`: its
back-channel is `SelfHostedBackchannelHandler`, the one reader of the bound address (`BoundBase`: the server's
addresses, else the `ASPNETCORE_*` variables, through `ServerAddressResolver`). It sends a relative request at use to
that address under the request's path base, through a bare client of the provider's profile
(`AdapterHttp.Handler(profile, time)`), and answers a corrective error when the host has bound none; it no longer falls
back to the public URL or `localhost`. Its node's step is its readiness: while the host is starting it waits for
`ApplicationStarted`, and a host that started without an address leaves it `Unreachable`, retried. Deleted: the
seeder's boot-time endpoint resolution (`ResolveServerAbsolute`, `ServerAddressResolver.ToAbsolute`) and its address
read, and the manager's own back-channel base. `RequestHostOidcConfigurationManager` fetches discovery through the
back-channel and holds the documents in one `BoundedMemo` per path base for ten minutes on the host clock, in place of
its own per-base `ConfigurationManager` cache; `RequestRefresh` forgets the current path base. An http OIDC authority is the `AuthSchemeSeeder.HttpAuthority` `KoanMagic`: allowed outside
Production, refused there unless `Koan:AllowMagicInProduction=true`, and a refusal is the node's `Misconfigured`
verdict. Public origins (ruling Q10, RU2): the server's `RequestHost` and the self-hosted manager resolve through
`KoanWebBaseUrl.Resolve` alone (their own request-host fallbacks are deleted); the Test provider already did.

**Public surface.** `AuthProviderDefinition` gains `HttpProfile? Http`. `AuthSchemeSeeder.Seed(route, node, services)`
(was `clientSecret`), `AuthSchemeSeeder.Forget`, `AuthSchemeSeeder.HttpAuthority` (internal type). The manager takes a
required `KoanWebBaseUrl` and a `TimeProvider`, and no back-channel base. `SelfHostedBackchannelHandler(profile,
services, time)` and its `BoundBase`; `ProviderHttp.SelfHosted`; `AuthProviderRoute.Http` and `.SelfHosted` (all
internal).

**App-visible changes.**
- An OIDC provider with an `http://` authority in Production is unavailable (`Misconfigured`) unless the host sets
  `Koan:AllowMagicInProduction=true`. It used to serve, with metadata checks off.
- Back-channel calls take the profile's 30 s bound (was the handler's 100 s default), and a response over 1 MiB fails.
- The Test provider is pending until the host has started, and unavailable (`Unreachable`, retried) when the host
  started without a bound address; it used to serve and then reach `localhost` or the public URL at sign-in.

**Proof.**

| Suite | Passed | Skipped | Time |
|---|---|---|---|
| `Koan.Web.Auth.Tests` | 218/219 | 1 | 3 s |
| `Koan.Web.Auth.Atproto.Tests` | 192/193 | 1 | 1 m 34 s |
| `Koan.Web.Auth.Integration.Tests` | 71/71 | 0 | 18 s |
| `Koan.Web.Auth.Server.IntegrationTests` | 109/109 | 0 | 26 s |
| `Koan.Web.Auth.Server.Tenancy.Tests` | 4/4 | 0 | 12 s |
| `Koan.Identity.Logins.Tests` | 14/14 | 0 | 16 s |
| `forge-verify -DockerFree` | pass | | |
| `docs-lint` | pass | | |

On the rebased tip (`arch/greenfield-v2` `cff1daca5`, which carries core's `2506db103`), with builds of Koan.Identity,
Koan.Identity.Tenancy, Koan.Identity.Web, Koan.Tenancy.Web and Koan.Identity.Tests clean. Two proof runs overlapped
by accident: every suite passed in both, forge was red in one and green in the other, and green again run alone.
Auth.Tests counts 219 (the skip is A4's `Disabled` spec, Q12). Forge was red four times in a row on SqliteVec's
warm-path timing (17–30 s against its budget) while other sessions loaded the machine, then green three times without
the core line, then green with it: load, not the change (a comment-only edit to the same file was green too).

New specs: `AuthSchemeSeederTests.An_http_authority_is_refused_in_Production_unless_the_host_accepts_the_magic` (4 cases),
`AuthSchemeSeederTests.Each_scheme_sends_its_back_channel_through_the_node_bound_client`,
`AuthSchemeSeederTests.A_self_hosted_provider_has_no_route_and_is_ready_once_the_host_has_bound_an_address`,
`AuthSchemeSeederTests.A_self_hosted_provider_whose_host_started_without_an_address_is_unreachable`,
`AuthSchemeSeederTests.SelfHostedBackchannelHandler_without_a_bound_address_fails_correctively`,
`RequestHostOidcConfigurationManagerTests.Discovery_is_fetched_once_per_path_base_until_it_expires_or_a_refresh_is_asked`.
Moved: the manager's "no internal address" spec is the handler's corrective spec; the handler's rewrite spec runs
against a bound server; `ServerAddressResolverTests` test `ResolveBase` (`ToAbsolute` is deleted). `PlanHost` binds an
address unless a spec registers its own `IServer`.

**Deviations.**
- The self-hosted handler addresses relative OAuth2 endpoints against `PlaceholderBaseUri` as the scheme's
  `HttpClient.BaseAddress` (and the manager's discovery address), because `HttpClient` sends no relative URI; the
  handler alone turns the placeholder into the bound address. It is not a node route.
- A self-hosted (relative) authority is not the `HttpAuthority` magic: it is the application itself, reached at its
  bound address, and the Test provider's own gate (A3) already decides whether it exists.
- Needed core: a credential with no `CredentialHeader` was refused when a client was built. Ruled (Q14) into
  `AdapterHttp`: the header decides whether HTTP carries the credential, and with none the protocol does
  (core-only commit `75cd8f6e2`, landed as `5a0f62385`; the lane's cherry-pick dropped at the rebase).

### A4b · The `Disabled` spec unskipped (auth 4b)

Core's status rule landed (`42c43e668`): a disabled node nobody requires shows inactive. A4's
`AuthProviderPlanTests.Disabled_provider_is_an_inactive_node_with_reason_disabled` is unskipped and passes. Proof on
`42c43e668`: Auth.Tests 219/219, Atproto 192/193, Integration 71/71, Server 109/109, Tenancy 4/4, Logins 14/14, forge
and docs-lint pass.

### A6 · `IIssuerRule`; Microsoft moves (auth 6)

**What changed.** `IIssuerRule` (new, `Koan.Web.Auth.Hosting`) replaces `IOidcOptionsContributor`, which handed a
connector the whole `OpenIdConnectOptions`. The seeder asks the provider's one rule once, when it seeds the OIDC
scheme, and installs the answer as `TokenValidationParameters.IssuerValidator`; null keeps the standard check
(ruling Q15). The validator is always the layer's: the contributor's silent return when a validator was already set is
gone. Two rules for one provider make the provider's node `Misconfigured` before anything is seeded, naming both rule
types. Microsoft's contributor becomes `MicrosoftIssuerRule`, with the same tenant checks; a B2C or non-https authority
returns null, as it used to leave the validator unset. Google and Discord were already definitions only.

**Public surface.** Added `IIssuerRule` (`ProviderId`, `For(ProviderOptions)`). Removed `IOidcOptionsContributor`.
`MicrosoftOidcOptionsContributor` is renamed `MicrosoftIssuerRule` (`Configure(options, config)` becomes
`For(provider)`; `ConsumersTenantId` kept).

**App-visible changes.**
- A connector that set an issuer validator through `IOidcOptionsContributor` must register an `IIssuerRule` instead.
- A second issuer rule for one provider is that provider's `Misconfigured` verdict; it used to apply in registration
  order, the first validator silently winning.

**Proof.**

| Suite | Passed | Skipped | Time |
|---|---|---|---|
| `Koan.Web.Auth.Tests` | 221/221 | 0 | 1 s |
| `Koan.Web.Auth.Atproto.Tests` | 192/193 | 1 | 58 s |
| `Koan.Web.Auth.Integration.Tests` | 71/71 | 0 | 11 s |
| `Koan.Web.Auth.Server.IntegrationTests` | 109/109 | 0 | 16 s |
| `Koan.Web.Auth.Server.Tenancy.Tests` | 4/4 | 0 | 5 s |
| `Koan.Identity.Logins.Tests` | 14/14 | 0 | 9 s |
| `forge-verify -DockerFree` | pass | | |
| `docs-lint` | pass | | |

Builds of Koan.Identity, Koan.Identity.Tenancy, Koan.Identity.Web, Koan.Tenancy.Web and Koan.Identity.Tests are clean.
Auth.Tests 219 → 221: one spec deleted, a two-case theory and one fact added.

`MicrosoftIssuerRuleTests` (was `MicrosoftOidcOptionsContributorTests`) keeps the eight tenant-check specs and the
seeding spec (`The_seeded_microsoft_scheme_takes_the_rule_as_its_issuer_validator`); it adds
`An_authority_outside_the_rule_keeps_the_standard_check` (B2C and http) and `Two_issuer_rules_for_one_provider_fail_its_node`.

**Deviations.**
- `Does_not_overwrite_caller_supplied_issuer_validator` is deleted, not kept: it proved the silent return the card
  deletes. The two-rules spec takes its place.
- The two-rules check sits in the provider's step (`ProviderScheme`), so its verdict names the rules and the
  correction, rather than the step's generic "scheme could not be built"; both it and the seeder read the rules through
  `AuthSchemeSeeder.IssuerRules`.

### A7 · One protocol failure map (auth 7)

**What changed.** `ProtocolFailures` (new, `Koan.Web.Auth.Infrastructure`) is the layer's one map, on core's
`FailureMap`. It gives the protocol's error codes (RFC 6749, RFC 9126, RFC 9449) their `AdapterFailureKind`, reads the
maintained handlers' code from `Data["error"]` (`AuthenticationFailureException`, `OpenIdConnectProtocolException`),
maps a failed connection to `Unreachable` and a call that ran out of time to `Timeout`, and keeps a back-channel
`AdapterFailureException`'s own meaning. One table turns a kind into a `SignInFailure`: `Forbidden` is `AccessDenied`;
`Unreachable`, `Timeout`, `RateLimited`, `Overloaded`, `InvalidResponse` and `Transient` are `ProviderUnreachable`;
`Unknown` is the caller's; every other kind is `Failed`. The seeded schemes' remote failure (`SignInFailureReturn.Remote`)
classifies through it, where it answered `Failed` for everything. Atproto builds its map with `ProtocolFailures.With`,
adding its SDK's `resource_metadata_fetch_failed` (`Unreachable`) as data; its exchanges with the provider (discovery,
metadata, PAR) classify through it, what the map cannot name staying `ProviderUnreachable` as before. Its own code
matching is gone: the entryway fallback reads the map's `Unreachable` (a server whose resource metadata cannot be
fetched is tried as its own authorization server, and fails its metadata read next if it is truly down), a callback `error` is classified by the map, and a
refresh refused with `invalid_grant` is the map's `ProtocolFailureKind.GrantRejected`.

**Public surface.** Added `ProtocolFailures` (`Codes`, `Map`, `With<TException>`, `Classify`, `SignIn`) and
`ProtocolFailureKind` (`GrantRejected`). Atproto: `AtprotoSessions.Failures` (internal); `Classified` becomes
`Exchanged` (through the map) and `Resolving` (identity resolution).

**App-visible changes.**
- A seeded OAuth2 or OIDC sign-in that fails because the provider is unreachable, slow, limiting or answering
  `server_error`/`temporarily_unavailable` lands with `provider_unreachable`; it landed with `sign_in_failed`.
- An Atproto callback carrying `server_error` or `temporarily_unavailable` lands with `provider_unreachable` (was
  `sign_in_failed`); an Atproto exchange the provider refuses with a protocol code (`invalid_client`, `invalid_request`)
  lands with `sign_in_failed` (was `provider_unreachable`).

**Proof.**

| Suite | Passed | Skipped | Time |
|---|---|---|---|
| `Koan.Web.Auth.Tests` | 254/254 | 0 | 2 s |
| `Koan.Web.Auth.Atproto.Tests` | 192/193 | 1 | 5 m 26 s |
| `Koan.Web.Auth.Integration.Tests` | 71/71 | 0 | 15 s |
| `Koan.Web.Auth.Server.IntegrationTests` | 109/109 | 0 | 21 s |
| `Koan.Web.Auth.Server.Tenancy.Tests` | 4/4 | 0 | 6 s |
| `Koan.Identity.Logins.Tests` | 14/14 | 0 | 13 s |
| `forge-verify -DockerFree` | pass | | |
| `docs-lint` | pass | | |

The first run failed `FailedSignInReturn`'s unhealthy-provider case: I had mapped `resource_metadata_fetch_failed` to
`NotFound`, but the SDK raises it for any failed fetch (the fixture's 503), so it landed `sign_in_failed`. Mapped to
`Unreachable`, Atproto and Logins were run again green; the other suites and forge do not reach that code.

New spec: `ProtocolFailuresTests` (the table: ten codes, seven exceptions, twelve kinds, a connector's SDK codes, and
the seeded remote failure landing with the map's code, two cases).

**Deviations.**
- `ProtocolFailureKind.GrantRejected` is a part the card does not name. Atproto's refresh ends a session only when the
  provider refuses the grant, not on any `Unauthenticated` (an `invalid_client` does not end a person's session), so
  `invalid_grant` carries core's family refinement (`FailureMeaning.FamilyKind`) instead of a code compare.
- Atproto's identity resolution stays one fixed answer, `handle_unresolved` (`Resolving`): it is not an exchange with
  the provider, and a handle that resolves nowhere fails as a connection, which the map would call
  `provider_unreachable`.
- The Test provider's OAuth error writers produce codes and classify nothing, so they are unchanged.

### A8 · Atproto on core parts (auth 8, merge point 2)

**What changed.**
- **Transport.** `AtprotoHttp` is core's handlers and Atproto's own checks. Every request is checked by `Validate`
  (absolute, no user info or fragment, https on the default port unless an allowed development origin) and then sent
  by exact origin (Q16): an exact `DevelopmentAllowedOrigins` origin in Development through `AdapterHttp.Handler` with
  the ordinary profile, wrapped in `ConnectHost`, which sends it to `DevelopmentConnectHost` when one is set, with the
  origin's Host header; every other one through `AdapterHttp.Handler` with `UserDirected = true` (no redirect, no
  proxy, public addresses alone, refused as `AdapterFailureException` `Forbidden`). Both profiles: the request
  timeout, `RetrySchedule.None` (a refresh rotates its token as the provider answers), the `DPoP` header and the
  protocol's secret query keys never captured. The protocol client bounds a successful body with the profile's
  `MaxResponseBytes` (`MaximumProtocolResponseBytes`) and any buffered response with `MaxResponseContentBufferSize`;
  the streaming client has no bound of its own and `Send` keeps the caller's. The sockets, the connect callback, the
  address tables and `PublicAddress` are gone (R12).
- **Clients.** `ClientCache` is gone: a DID's client is a `BoundedMemo<string, AtprotoClient>` entry, rented per
  operation (`await using`), created once however many requests ask (Q18). The fits check (the client identity and the
  stored grant) runs on every rent; a client that does not fit is forgotten and rented again, at most five times, then
  the request fails with a `TimeoutException`, to be tried again. A retired client is `Forget`; a signed-in one is
  admitted by `Forget` + `Rent` and disposed if another was admitted first. `ClientsHeld` counts live clients, each
  counted from its build to its first disposal (the memo has no count).
- **Sweep.** `AtprotoSessionSweep` is an `AdapterWorker` on `auth:atproto` (Q17), built with the node from the provider
  catalog and registered as a hosted service, so the host starts and drains it (10 s). It waits for the node to serve,
  then sweeps every ten minutes on the `TimeProvider` while it does. Its timer and stop code are gone.
- **Clock.** Every clock read is the host's `TimeProvider`: the pending authorization's expiry, the claim deadline
  and its pause (`Task.Delay` on the provider), the claim lease and the claimed check (`StoredSession.ClaimedAt(now)`,
  was `Claimed`), session expiry on read, write and end, the settling bound, and whether a token is due (from the
  grant's `ExpiresAt`, where the SDK's `TokenSet.IsExpired` read the system clock).
- **Readiness.** `IAuthProtocolReadiness` (new, `Koan.Web.Auth.Abstractions`) is asked by `ProviderScheme` when the
  provider's protocol implements it (Q19). Atproto's `Ready` waits for the host to have started when the identity
  derives from an accepted URL (Koan.Web reads the store as it starts), then runs the client-identity check on what the
  store held; a provider with no identity it can publish is `Misconfigured`, retried, since an accept needs no restart.
  `EnsureClientIdentity`, its start throw and the module's `[After(WebModule)]` are gone (RU3). The `ConditionalReplace`
  start throw stays for A9.
- `Constants.PdsServiceType` is gone.

**Public surface.** Added `IAuthProtocolReadiness`. `AtprotoHttp`'s constructor takes an optional `TimeProvider`;
`PublicAddress` is gone. Internal: `AtprotoSessions` and `AtprotoSessionStore` take a `TimeProvider`;
`AtprotoClient` takes a release callback; `StoredSession.Claimed` is `ClaimedAt(now)`; `ClientCache` is gone.

**App-visible changes.**
- A production host whose stored URL names no AT client starts; the `atproto` provider is unavailable,
  `Misconfigured`, with the same correction, until a URL that names one is accepted. The start refused before.
- A request to a destination that resolves to a non-public address fails with `AdapterFailureException`
  (`Forbidden`), and a protocol document over the bound with core's `InvalidResponse` ("larger than the profile's
  MaxResponseBytes"); both were `InvalidOperationException` or `HttpRequestException` with Atproto's own messages.
- In Development, an https origin sent to `DevelopmentConnectHost` has its certificate checked against the connect
  host; the socket rewrite kept the origin's name for TLS. An http origin (the Docker case) is unchanged.
- The first sweep runs once the provider's node serves, not as the host starts.

**Proof.**

| Suite | Passed | Skipped | Time |
|---|---|---|---|
| `Koan.Web.Auth.Tests` | 255/255 | 0 | 1 s |
| `Koan.Web.Auth.Atproto.Tests` | 179/180 | 1 | 1 m 4 s |
| `Koan.Web.Auth.Integration.Tests` | 71/71 | 0 | 13 s |
| `Koan.Web.Auth.Server.IntegrationTests` | 109/109 | 0 | 19 s |
| `Koan.Web.Auth.Server.Tenancy.Tests` | 4/4 | 0 | 7 s |
| `Koan.Identity.Logins.Tests` | 14/14 | 0 | 11 s |
| `forge-verify -DockerFree` | pass | | |
| `docs-lint` | pass | | |

Builds: the touched projects, `Koan.Identity`, `Koan.Identity.Tenancy`, `Koan.Identity.Web`, `Koan.Tenancy.Web` and
`Koan.Identity.Tests`, all clean. Atproto's total falls from 193 to 180: sixteen cases left with the cache and the
address table, three came in.

Spec changes: `ClientCacheSpec` is `ClientLeases`, its two world specs kept (the bound on clients held, a failed send's
client forgotten and rebuilt) and the three generic cache specs gone with the cache. `ProtocolGuards` loses the
thirteen `PublicAddress` cases (RU4) and gains two: a destination that is not an allowed development origin is refused
as user-directed in Production and in Development, and an allowed development origin reaches a live fixture through the
connect host with the origin's Host header. `ResponseLimits` reads core's bound message. `AcceptedClientIdentity`'s
three start-refusal specs are node verdicts read through `Refusal()`. `AuthProviderPlanTests` gains one: a protocol that
declares readiness gives its provider's node the verdict it returns.

**Deviations.**
- Rent gives up after five rents that find another request's client (`Constants.CommitAttempts`), so a DID whose row
  keeps changing cannot hold a request; the card names no bound.
- `Forget` removes whatever client the DID holds, so a request that retires its client may retire a newer one another
  request just built, which is then rebuilt once more (Q18).
- The bounded client also sets `MaxResponseContentBufferSize`, because core bounds only a successful body and the
  protocol client buffers error bodies too.
- RU5: the development path follows redirects (see the register).

### A9 · Atproto's data dependency is a node dependency — Done

**Commit:** `ce18fc2f1` (2026-12-06).

**Changed.**
- `Koan.Web.Auth.Abstractions` (`AuthProviderDefinition.cs`) & `Koan.Web.Auth` (`AuthProviderPlan.cs`): added optional `IReadOnlyList<NodeDependency>? Dependencies = null` on `AuthProviderDefinition`, attached to `NodeDeclaration.Dependencies` when the provider is eligible (`refusal is null`) and omitted when refused.
- `Connectors/Web/Auth/Atproto`: `AtprotoAuthModule` declares `Dependencies: [NodeDependency.OnCapability<IDataDefaultSource>()]` on `AuthProviderDefinition` and deletes its `Start` override (no more host start-time throw when `AtprotoSession`'s store lacks conditional replacement). `AtprotoProtocol.Ready` checks `Data<AtprotoSession, string>.Capabilities.ConditionalReplace` (the O(1) bound capabilities from `CapabilityBinding.Of(store)`) and returns `StepVerdict.CouldNot(AdapterReason.MissingDependency, ..., untilChanged: true)` with a correction. (`DataCaps` was already deleted in D6; `AtprotoSessionStore` reads bound `.InsertOnly` and `.ConditionalDelete` with fallbacks.)
- Tests: added `StoreDependency` in `Koan.Web.Auth.Atproto.Tests` proving a host on a store without `ConditionalReplace` starts cleanly, declares the `IDataDefaultSource` node dependency, leaves `auth:atproto` `Unavailable (MissingDependency)` with a correction, and keeps `/health/ready` 200 OK; added `Provider_definition_dependencies_attach_to_the_node_when_eligible_and_omit_when_refused` in `AuthProviderPlanTests`.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: 0 errors; `Koan.Web.Auth.Tests`: **256/256**; `Koan.Web.Auth.Integration.Tests`: **71/71**; `Koan.Identity.Logins.Tests`: **14/14**; `Koan.Web.Auth.Atproto.Tests`: **180/181** (1 opt-in live-provider skip).
