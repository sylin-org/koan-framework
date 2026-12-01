# Sylin.Koan.Web.Admin

**See what your Koan application actually composed while you develop it.** The package adds one authenticated,
read-only dashboard over Koan's canonical provenance, health, environment, and bounded process facts. It is active
only in the `Development` host environment.

## Install

```powershell
dotnet add package Sylin.Koan.Web.Admin
```

Keep the application's existing Koan bootstrap:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();
```

The package is discovered from the reference and mounts automatically. It does not add another registration method
or endpoint-mapping step. The application must provide a standard ASP.NET Core authentication scheme. In
Development, the default `KoanAdmin` policy accepts any authenticated user unless the application registers a policy
with that name.

Open `/.koan/admin/` for the provenance and health dashboard, or open `GET /_koan` for the Unified Development
Studio (facts, entities, client module preview, and surfaces). The package also exposes:

- `/.koan/admin/status` for the complete read-only dashboard payload;
- `/.koan/admin/health` for the current Koan health snapshot;
- `/_koan/studio/context` for the Development Studio context payload;
- `/_koan/studio/schema?entity=Customer` for how one Entity binds its store's schema, the same report as
  `Customer.Schema.Investigate()`. It reads catalog metadata only: no row, no count, no DDL and no provisioning. An
  unknown or ambiguous name answers 404; pass the Entity's full type name to disambiguate.
- `/_koan/studio/capabilities` for the **Capabilities & Needs** tab: the module identities this host composed, and
  every outcome need and recipe from `docs/reference/outcomes.json` marked `active`, `partial`, or `available` here,
  with the `dotnet add package` lines still missing and a one-line agent prompt.

## State your need, not package IDs

The Studio's **Capabilities & Needs** tab starts from what you want the application to do (store and query data,
search by meaning, sign people in, add durable AI agents, ship a single binary) rather than from package names. Each
need lists its recipes, the recommended default stack, and the additional supported engines. Filter the list, copy the
install lines for anything not yet composed, or copy the agent prompt (`Add <title> to this application: follow
docs/recipes/<id>.md.`) into a coding agent. The Outcome Quick-Router in
`docs/reference/capability-map.md` routes the same recipes; `outcomes --check` verifies that it links every
recipe exactly once.

The catalog is embedded at build time from `docs/reference/outcomes.json`. A build without it still starts: the tab
reports the catalog as unavailable and lists only the composed modules.

## Use the application's authorization policy

Register the named policy with ordinary ASP.NET Core authorization:

```csharp
builder.Services.AddAuthorization(options =>
    options.AddPolicy("KoanAdmin", policy => policy.RequireRole("developer")));
```

Or select another policy in configuration:

```json
{
  "Koan": {
    "Admin": {
      "Authorization": {
        "Policy": "LocalDiagnostics"
      }
    }
  }
}
```

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Koan:Admin:Enabled` | `true` | Enables routes when the host is also in Development |
| `Koan:Admin:PathPrefix` | `.koan` | Moves the Admin UI and both APIs together |
| `Koan:Admin:StudioEnabled` | `true` | Enables the `GET /_koan` Unified Development Studio when the host is in Development |
| `Koan:Admin:StudioRoute` | `_koan` | Root route segment for the Development Studio |
| `Koan:Admin:Authorization:Policy` | `KoanAdmin` | Standard ASP.NET Core policy required by every request |
| `Koan:Admin:Authorization:AutoCreateDevelopmentPolicy` | `true` | Creates the authenticated-user default when the named policy is absent |

For example, `PathPrefix=ops` moves the Admin root to `/ops/admin/`, and `StudioRoute=studio` moves the Development Studio to `/studio`. Route configuration is read during startup; restart
the host after changing it. An invalid prefix, studio route, or blank policy rejects startup with the configuration correction.

## Safety boundary

Non-Development and disabled hosts return 404. Secrets are always replaced with `********`. User name, command line,
executable and working paths, machine name, and domain are never projected. Authorization is still required in
Development: the environment boundary is not an authentication substitute.

This package does not generate Compose/Aspire topology, scaffold clients, stream logs, mutate resources, expose a raw
manifest, or model a service mesh. Applications and their standard deployment tools own topology; Admin reports only
the runtime truth Koan already knows.

See [`TECHNICAL.md`](./TECHNICAL.md) for the wire, lifecycle, and ownership contract.
