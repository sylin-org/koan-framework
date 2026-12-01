---
uid: reference.modules.koan.web.admin
title: Koan.Web.Admin - Technical Reference
description: Development-only Admin routing, authorization, provenance projection, and sanitization contract.
packages: [Sylin.Koan.Web.Admin]
source: src/Koan.Web.Admin/
---

## Contract

`Koan.Web.Admin` is a Development-only HTTP projection, not a second runtime registry or control plane. Package
discovery registers its controllers, one MVC route convention, one authorization filter, and options validation
through the application's existing `AddKoan()` call.

The UI reads only the status API. Both API actions project current canonical framework sources directly:

| Surface | Authority |
|---|---|
| modules, settings, notes, tools | `KoanEnv.Provenance`, falling back to `ProvenanceRegistry` |
| pillar label, color, icon | `KoanPillarCatalog` |
| environment | `KoanEnv.CurrentSnapshot` |
| component health | `IHealthAggregator` when registered |
| process, memory, GC, thread pool | bounded .NET runtime APIs |

There is no Admin manifest registry, feature manager, route service, style parser, topology generator, or public
service interface. Public Admin records are the JSON wire contract; internal classes own capture and delivery.

## Activation and authorization

Every Admin controller uses one authorization filter. The filter first requires both
`IHostEnvironment.IsDevelopment()` and `KoanAdminOptions.Enabled`; otherwise it returns 404. It then delegates to
`IAuthorizationService` using `Koan:Admin:Authorization:Policy`.

When `AutoCreateDevelopmentPolicy` is true and the application has not already registered the named policy, Admin
adds a Development policy with `RequireAuthenticatedUser()`. An application policy with the same name wins. Failed
anonymous authorization challenges through the application's configured authentication scheme; an authenticated
user that fails the policy is forbidden.

Admin intentionally supplies neither an identity nor an authentication handler. Authentication remains an
application choice expressed with standard ASP.NET Core services.

## Startup-owned routes

MVC application-model construction snapshots `KoanAdminOptions.PathPrefix` and replaces the package's internal route
placeholders. The default resolved map is:

| Purpose | Route |
|---|---|
| UI and embedded assets | `/.koan/admin/{**asset}` |
| status | `/.koan/admin/status` |
| health | `/.koan/admin/health` |

The prefix accepts letters, digits, `.`, `-`, and `_`, with optional surrounding slashes removed. Route changes need
a host restart because ASP.NET Core endpoint construction is startup-owned; the package does not advertise dynamic
route reload.

## Redaction boundary

Every provenance setting marked secret receives the constant wire value `********`; its original value is never
copied into an Admin DTO. Runtime capture is permanently sanitized and locked. The following fields are null (and may
be omitted by the application's JSON policy):

- process user name, command line, executable path, and working directory;
- machine name and domain name.

The response lists the sanitized field names and a lock reason so the omission is explainable. There is no option to
weaken this boundary. Remaining process facts are bounded diagnostics such as PID/name, uptime, CPU, memory, GC, and
thread-pool counters.

## Degraded health

If no `IHealthAggregator` is registered, or a snapshot cannot be obtained, the health document reports `Unknown`
with no components. A health projection failure does not remove the provenance/status evidence that may explain it.

## Embedded UI

The embedded HTML, CSS, and JavaScript are served only through the authorized Admin controller with `no-store` cache
control. Asset resolution uses exact embedded-resource names, rejects traversal segments, and does not enumerate the
assembly resource table per request. Rendering uses DOM `textContent`; the UI makes no service-mesh, topology,
mutation, logging, or raw-manifest request.

## Schema investigation route

`GET {studio-root}/studio/schema?entity=...` (default root `_koan`) is an action on `KoanStudioController`, so the
filter's Studio check, the Development gate (`KoanEnv.Gate.DevelopmentOnly`) and the admin policy apply exactly as they
do to `studio/context`; the literal segment outranks `studio/{**asset}`. The controller resolves the name with
`EntitySchemaInvestigation.TryResolve` (exact full name, else a unique short name, case-insensitive) and answers 404 for
a missing, unknown or ambiguous name. Otherwise it returns `EntitySchemaInvestigation.Investigate(type)` with `no-store`:
the `SchemaInvestigationReport` of DATA-0183, or Core's fallback report for an adapter that does not answer the
`data.schema.investigate` instruction. It is the first Studio action that touches a store, and it reads catalog
metadata only: no row, sample, count, DDL, readiness or provisioning. `studio/context` advertises the route as
`endpoints.schemaUrl`. The Studio UI tab that renders it is not part of this package yet.

## Capabilities route and outcome catalog

`GET {studio-root}/studio/capabilities` is a `KoanStudioController` action behind the same filter, Development gate,
Studio switch and admin policy as `studio/context`, answered with `no-store`. It returns
`KoanStudioCapabilitiesResponse`:

| Field | Authority |
|---|---|
| `activeModules` | the union of the module names in the current provenance snapshot (`IProvenanceRegistry`, falling back to `KoanEnv.Provenance`), where every retained `KoanModule` reports under its package identity, and the build-observed `KoanApplicationReferenceManifest` that `koan.lock` records direct references from: each direct reference by raw and canonical identity and both ends of each dependency edge, so packages without a `KoanModule` (meta-packages, native assets, testing kits) still count. Provenance also lists the synthetic `Sylin.Koan.Core` entry and any module name a host reports ad hoc |
| `intents`, `recipes` | the embedded outcome catalog, in catalog order |
| `recipes[].packages[].active` | a composed module identity equals the package id, compared case-insensitively with and without the `Sylin.` prefix |
| `recipes[].status` | `active` when every required (`one` / `one-or-more`) ingredient is satisfied, `partial` when some are, `available` when none are. An `all` ingredient needs every package; `single` and `any` need one |
| `recipes[].install` | the catalog's `dotnet add package` lines for unsatisfied required ingredients (the first alternative of an `any` ingredient, the inactive packages of an `all` ingredient). An ingredient satisfied by any alternative contributes no line. A free-text ingredient that names only Data connectors as examples ("any Koan Data connector") is satisfied by any composed `Koan.Data.Connector.*` identity |
| `recipes[].agentPrompt` | `Add <title> to this application: follow docs/recipes/<id>.md.` |

The response carries module identities and catalog text only: never configuration values, connection strings or secrets.
`studio/context` advertises the route as `endpoints.capabilitiesUrl`.

The catalog is `docs/reference/outcomes.json`, generated by
`dotnet run --project tools/Koan.Packaging -- outcomes --output docs/reference/outcomes.json`
and linked into this assembly as the embedded resource `Koan.Web.Admin.outcomes.json`; nothing is copied into the
package source. `KoanOutcomeCatalog` reads it once per process. It fails soft: a missing resource (the item is
conditional on the file existing locally; packing fails without it), an unreadable document or a schema other than `1` yields an empty catalog with
`catalogAvailable: false` and a corrective `catalogProblem`, so the host and the rest of the Studio keep working.

The **Capabilities & Needs** Studio tab renders the response: the composed modules, every need with its recommended
default stack and additional supported engines, and each recipe's status pill, packages, install lines and agent
prompt with copy buttons. A `<search>` landmark filters needs, recipes, packages and status.

## Focused evidence

`Koan.Web.Admin.Tests` boots real ASP.NET Core `TestServer` hosts through package discovery and `AddKoan()`. It proves
automatic mounting, the Development/disabled 404 boundary, standard challenge/forbid/success policy results, route
relocation, startup validation, permanent secret/identity sanitization, and absence of the retired control-plane
routes. `KoanStudioCapabilitiesSpec` proves the capabilities route: composed modules, one recipe per embedded catalog
entry with a known status, a fully composed recipe that is active with nothing to install, the 404 and policy
boundary, the absence of secret text, and the served tab with its `<search>` filter.
