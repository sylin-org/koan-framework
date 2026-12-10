---
type: GUIDE
domain: security
title: "Security Hardening Checklist"
audience: [developers, operators, architects]
status: current
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-09
  status: reviewed
  scope: each item checked against the cited source; no runtime proof
---

# Security Hardening Checklist

Koan's defaults favour a working first run. Several of them are open until you decide otherwise. Work
through this list before exposing a host to a network you do not control. Each item names the option or
source that owns the behaviour. Vulnerability reports go to [SECURITY.md](../../SECURITY.md). Upgrading an existing application? See
the [upgrade notes for the security hardening release](upgrade-security-hardening.md).

## 1. Entities with no `[Access]` are open

An entity or verb that declares no `[Access]` gate, no `EntityAccess<T>` and has no authorization
provider resolves to `AuthorizeOptions.DefaultDecision`, which defaults to `Allow`
(`src/Koan.Data.Core/Authorization/AuthorizeOptions.cs`). Anyone who can reach an `EntityController<T>`
route, or an MCP tool for that entity, can read and write it.

Two kinds of Entity are the exception. An Entity marked `[FrameworkEntity]` (on the type or any base type)
or implementing `IAmbientExempt` is closed until it declares access with an `EntityAccess<T>`, an
entity-level `[Access]` or a floor attribute. A controller's bare `[Authorize]` does not count. Every
route, tool and stream answers 403 for it, whatever the caller's role, until then
([SEC-0046](../decisions/SEC-0046-framework-and-exempt-entities-are-closed-until-declared.md),
`src/Koan.Web/Authorization/AccessGateCache.cs`).

To make the undeclared case closed, set:

```json
{ "Koan": { "Web": { "Authorization": { "DefaultDecision": "Forbid" } } } }
```

Then declare each entity's access with `[Access(...)]` or an `EntityAccess<T>`. The resolved decision
is reported as the composition fact `koan.web.authorization.default`. See
[authorization-howto.md](./authorization-howto.md).

An open default is visible, not silent. The exposure fact lists every route and tool the host serves
with the gate it resolved, and `koan.exposure.json` (ARCH-0155) records the same list so a review diff
shows a newly open route. An open removal (an Entity whose `remove` any caller, anonymous included, may
reach) is reported at start as one warning that names each Entity, in every environment
(`src/Koan.Core/Composition/KoanOpenRemove.cs`, ARCH-0157). The host always starts: whether removal stays
open is the application's choice. Declaring `[Access(remove: ...)]` on the Entity narrows it and clears
the warning.

`Koan:Web:Authorization:RoutesDeclareAccess` (default `false`) additionally makes the host stop at start
when a routed action of the application's declares neither a gate nor `[Open("why")]`.

Media follows the same declaration. `/media/{id}` serves a media id to anyone within the request's tenant
unless the media Entity itself declares a read restriction (an `[Access]` read gate or an
`EntityAccess<T>` read constraint). Such an Entity is served, in its original, variants and cached
derivations, only to a caller the entity gate admits to read that row, an excluded caller gets the answer
for an unknown id, and the response is `Cache-Control: private`. Declare the restriction on the Entity
when its bytes are not meant for every caller.

## 2. Set the environment name explicitly

Set `ASPNETCORE_ENVIRONMENT` (or `DOTNET_ENVIRONMENT`) on every deployment; `KoanEnv` reads the host
environment name, then those two variables (`src/Koan.Core/KoanEnv.cs`).

Koan reads the environment the way .NET hosting does (ARCH-0158, [decision](../decisions/ARCH-0158-the-environment-name-is-the-hosts.md)). The name `Production` is production, and a host that sets no name is named `Production` by .NET. Every other name is a lower environment, where development conveniences run and each one logs a notice naming the environment. Name the production environment exactly `Production`: a production host called `Prod` or `Live` is a lower environment to .NET and to Koan, and runs those conveniences with a warning.

`dotnet run` uses a launch profile when the project has one. The Koan templates and the quickstart ship one that sets `Development`. A deployed host has no launch profile, so it is Production unless the deployment names another environment.

In Production, automatic discovery drops loopback, `localhost` and `host.docker.internal` candidates, and
the Postgres and SQL Server connectors refuse their built-in default accounts. Both need
`Koan:Discovery:AllowLocalInProduction=true` (or `Koan:AllowMagicInProduction`). Lower environments
still allow them, with a one-time notice outside Development. Configure the endpoint and credentials explicitly instead
(`src/Koan.Core/Orchestration/ServiceDiscoveryAdapterBase.cs`,
`src/Connectors/Data/Postgres/Discovery/PostgresDiscoveryAdapter.cs`,
`src/Connectors/Data/SqlServer/Discovery/SqlServerDiscoveryAdapter.cs`).

## 3. Keep `Koan:AllowMagicInProduction` false

Conveniences that are only risky in production are declared as a `KoanMagic` and refused in
Production unless consented to. `Koan:AllowMagicInProduction` is the global consent
(`Constants.Configuration.Koan.AllowMagicInProduction`, default `false`). Leave it unset. If one
capability must run in production, use that capability's own opt-in
(for example `Koan:AI:Web:AllowAnonymousInProduction`) so the exception is narrow and named.

## 4. Classification needs a production key provider

`Koan.Classification` registers `LocalFileClassificationKeyProvider` by default, which keeps keys in
`.koan/keys/classification.json` beside the data and never rotates them. At start, in Production without
consent, the gate refuses it; in Staging, Test and CI it warns
(`src/Koan.Classification/Initialization/ClassificationModule.cs`). Register your own
`IClassificationKeyProvider` over a key service you trust. `EphemeralClassificationKeyProvider` is also
local custody and is refused the same way.

## 5. Decide who reads the facts endpoint

`GET /.well-known/Koan/facts` (and the MCP resource `koan://facts`) describes the composition and
elected providers. Both ask `ObservabilityExposure.Allowed`
(`src/Koan.Web/Infrastructure/ObservabilityExposure.cs`): allowed in Development, or when
`Koan:Web:ExposeObservabilitySnapshot` is `true` (default `false`). Outside Development with the default,
the endpoint answers `404`. The same switch controls `/.well-known/Koan/observability`. If you turn it
on, restrict the route at your gateway; the endpoint itself carries no authentication.

## 6. AI HTTP endpoints

With `Koan.AI.Web` referenced, `AiController` endpoints other than `/ai/health` follow
`AiWebOptions` (`Koan:AI:Web`, `src/Koan.AI.Web/Options/AiWebOptions.cs`):

- `RequireAuthentication`: `null` (default) allows anonymous callers outside Production and requires
  an authenticated principal in Production.
- `AllowAnonymousInProduction`: `false` by default; setting it re-opens anonymous access in Production.
- `EnableModelManagement`: `null` allows install, refresh and flush outside Production and returns `403`
  in Production unless `true` and the caller is authenticated.
- `Policy` and `ModelManagementPolicy`: optional authorization policies for all or management routes.

Set `RequireAuthentication` to `true` explicitly so staging behaves like production, and set `Policy`.

## 7. MCP exposure

Koan.Mcp (`Koan:Mcp`, `src/Koan.Mcp/Options/McpServerOptions.cs`):

- `EnableStreamableHttpTransport` defaults to `false`; the HTTP door is opt-in. Several samples turn it
  on in `appsettings.json`.
- `RequireAuthentication` defaults to `false`. Without it, a caller with no credential is a visitor
  whom each tool's gate judges, so entities with the open default (item 1) are reachable.
- `PublishCapabilityEndpoint` defaults to `true`.
- `Exposure`, `AllowedEntities`, `DeniedEntities` and `ReadByAddress` (default `false`) narrow what is
  offered. A tool list contains only what the caller's identity may use, under the same `[Access]` rules
  as HTTP.

For a production host: set `RequireAuthentication` to `true` and keep `AllowedEntities` explicit.

## 8. Health endpoints are unauthenticated

`GET /health`, `/health/live` and `/health/ready` (`src/Koan.Web/Controllers/HealthController.cs`) carry
no authorization. Liveness returns a fixed body. Readiness names each adapter node with its state and a
reason kind in every environment; messages and other component detail appear only in Development.
Expose them to your orchestrator, not the internet.

## 9. Transport and network

Koan does not terminate TLS or define your network boundary. Serve over HTTPS, put the host behind your
gateway, and declare trusted-internal networks in `Koan:Web:Origin:InternalNetworks` (CIDR list) if you
use `origin:internal` access rules; the list is empty, so nothing is internal, until declared. HTTP callers
are `Remote` or `Internal`, never `Local`: `origin:local` is reachable over STDIO only
(`src/Koan.Web/Authorization/OriginOptions.cs`). Configure `UseForwardedHeaders` yourself behind a proxy.

## 10. Compose the limits Koan does not ship

Koan ships no general request rate limiter, no HSTS header and no per-caller AI or MCP cost budget. It does bound the size of one AI web request and
the size, time and concurrency of MCP calls (table below). The rest belongs to
the application: register ASP.NET's rate limiter and call `services.WithRateLimit()` so Koan places it
after routing (where `[EnableRateLimiting]` metadata applies), add `UseHsts()` at your gateway or host,
and put your own budget in front of AI and MCP callers. The secure-headers middleware
(`Koan:Web:EnableSecureHeaders`, default `true`) sets `X-Content-Type-Options`, `X-Frame-Options`,
`Referrer-Policy` and, when you configure one, a `Content-Security-Policy`; it does not set HSTS.

What Koan does bound, with the real option names and defaults:

| Surface | Option | Default |
| --- | --- | --- |
| Entity collection reads | `EntityEndpointOptions.DefaultPageSize` / `MaxPageSize` | `50` / `200` |
| Media render concurrency | `Koan:Media:Web:MaxConcurrentRenders` (over the limit answers `429`; `0` is no limit) | processor count, at least `2` |
| Media stored variants per source | `Koan:Media:Web:MaxDerivationsPerSource` (a further variant is served but not stored; `0` is no cap) | `64` |
| Media render input | `MaxOutputEdge`, `MaxSourceMegapixels`, `MaxFrameCount`, `MaxSourceBytes`, `MaxOutputMegapixels` | `4096`, `100`, `600`, 256 MiB, `256` |
| AI chat output tokens | `Koan:AI:Web:MaxOutputTokens` (a request that omits it or asks for more runs with the cap; `0` is no bound) | `8192` |
| AI chat and embeddings input | `Koan:AI:Web:MaxInputCharacters` (`413`; `0` is no bound) | `200000` |
| AI embeddings inputs | `Koan:AI:Web:MaxEmbeddingInputs` (`413`; `0` is no bound) | `256` |
| MCP request body | `Koan:Mcp:MaxRequestBodyBytes` (`413`) | 1 MiB |
| MCP call time | `Koan:Mcp:CallTimeoutSeconds` (`504`) | `120` |
| MCP concurrent calls | `Koan:Mcp:MaxConcurrentCalls` (`429`) | `0`, no limit |
| Auth server dynamic registration | `RegistrationRateLimitPerMinute` per IP / `RegistrationRateLimitGlobalPerMinute` | `10` / `100` |
| Auth server device user code | `UserCodeVerificationRateLimitPerMinute` per IP | `10` |

The auth-server limiter covers only the registration and device-code endpoints. Everything else, `/mcp`
included, is yours to limit.

## 11. A `[Command]` endpoint is gated by the command

An auto-projected `[Command]` endpoint is authorized by the attributes on the command type itself
(`[Authorize]`, `[AllowAnonymous]`, filter attributes), not by the `[Access]` gate of any Entity it
touches. A command with no authorization attribute is judged only when it is projected to MCP or the
host's route-access check covers it; otherwise it is open. Put `[Authorize]` or an explicit gate on every
command that changes state (`src/Koan.Web/Controllers/CommandEndpointRegistry.cs`).

## 12. Trusted-host boundaries by design

Some mechanisms act on what the host names, not on a caller, and are not gated by `[Access]`:

- Outbox rows and embedding jobs run later, outside any request. They restore the stored context at host
  trust: the work runs as the host, with the tenant and identity the row recorded.
- The Redis function key and the Mongo inspector act on the key, command or collection the host
  configures. Do not route caller-supplied names into them.

Keep the code that names these inside the host, and do not expose them through an endpoint you build.

## 13. Data at rest and on the wire

- MCP tool results are plain text a model reads. Anything a tool returns, including text from stored
  rows, is model-facing input; do not return secrets in a field a tool can echo. Classified members are
  stripped by the same `[Access]` and `[Classified]` rules as HTTP.
- A content-addressed ETag is the SHA-256 of the object's bytes. It is a stable fingerprint of the
  content: anyone who holds it can tell whether two objects match. Treat it as non-secret.
- The web key ring (`Koan:Web:KeyRingDirectory`) is not encrypted at rest by Koan. The folder is created
  owner-only on Unix, and the keys inside are written in clear; protect the volume, or configure ASP.NET
  Data Protection with your own key protection (`ProtectKeysWith...`).
