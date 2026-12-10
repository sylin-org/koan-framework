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
source that owns the behaviour. Vulnerability reports go to [SECURITY.md](../../SECURITY.md).

## 1. Entities with no `[Access]` are open

An entity or verb that declares no `[Access]` gate, no `EntityAccess<T>` and has no authorization
provider resolves to `AuthorizeOptions.DefaultDecision`, which defaults to `Allow`
(`src/Koan.Data.Core/Authorization/AuthorizeOptions.cs`). Anyone who can reach an `EntityController<T>`
route, or an MCP tool for that entity, can read and write it.

To make the undeclared case closed, set:

```json
{ "Koan": { "Web": { "Authorization": { "DefaultDecision": "Forbid" } } } }
```

Then declare each entity's access with `[Access(...)]` or an `EntityAccess<T>`. The resolved decision
is reported as the composition fact `koan.web.authorization.default`. See
[authorization-howto.md](./authorization-howto.md).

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

The environment name is a closed vocabulary (ARCH-0154, [decision](../decisions/ARCH-0154-posture-is-a-closed-vocabulary.md)). Only `Development`, `Test`, `CI`, `Staging` and names listed under `Koan:Environment:Lower` are lower environments. `Production`, an unrecognised name (a misspelling, for example) and an absent name are all treated as Production, so a mistake fails toward the stricter posture. Name the production environment `Production`; list a custom non-production name under `Koan:Environment:Lower`.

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
