# Security policy

Koan ships to nuget.org as the `Sylin.Koan*` package family and is consumed by applications that
trust it with their data plane, background work, and agent surfaces. Security reports are taken
seriously and handled quietly.

## Supported versions

| Version | Supported |
|---|---|
| 2.x (latest published version of each package on nuget.org) | yes |
| 1.x and earlier | no — update to the 2.x train first |

Koan 2.x is the stable .NET 10 release train. Each package owns its own published version, so fixes
ship as new versions of the packages that changed; there is no long-term-support fork.

Before exposing a host, read the [security hardening checklist](docs/guides/security-hardening.md):
several defaults favour a fast first run and need an explicit decision in production.

## Reporting a vulnerability

**Do not open a public issue for a security report.**

Use [GitHub private vulnerability reporting](https://github.com/sylin-org/koan-framework/security/advisories/new)
on this repository. Include:

- the resolved `Sylin.*` package versions (`dotnet list package`);
- the capability involved (data connector, Jobs, MCP, Web/Auth, …);
- a minimal reproduction and the composition facts (`/.well-known/Koan/facts`) if runtime
  behavior is involved.

What to expect: the report stays private to the advisory until a fixed package version is published;
we acknowledge it, triage it, and coordinate disclosure with you in the advisory thread.
We credit reporters in the release notes by default — say so if you prefer otherwise.

## Scope notes

- **Supply chain**: releases are built only by the GitHub Actions `Release` workflow from the
  fast-forwarded `main` commit and carry nuget.org repository signatures (the only package signature; there is no author signing, provenance attestation or SBOM).
  Report anything that suggests a build or publish path outside that boundary.
- **Agent surfaces** (MCP): for declared access, advertisement is enforcement — a caller's tool list
  contains only what its identity may use. An entity that declares no `[Access]` or `EntityAccess<T>` follows
  `Koan:Web:Authorization:DefaultDecision`, which defaults to `Allow`; set it to `Forbid` to close that case. Reports about access-rule bypass on MCP or Web surfaces are high
  priority.
