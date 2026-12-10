---
id: ARCH-0158
slug: the-environment-name-is-the-hosts
domain: ARCH
status: Accepted
date: 2026-12-10
title: The environment name is the host's; Production is the name Production, and first-run surfaces ship a Development launch profile
related:
  - ARCH-0128
  - ARCH-0154
  - ARCH-0157
---

# ARCH-0158: The environment name is the host's; Production is the name Production, and first-run surfaces ship a Development launch profile

Supersedes ARCH-0154.

The law of ARCH-0128 is unchanged: Production is the gate, and a `KoanMagic` runs in every other
environment.

## Context

ARCH-0154 made posture a closed vocabulary. `Development`, `Test`, `CI` and `Staging` were lower
environments; an application listed any other lower name under `Koan:Environment:Lower`; every
other name, and no name, was Production.

It was written to protect a production host running under a misspelled or custom name (`Prod`,
`Live`), which .NET does not treat as Production and which therefore ran every development
convenience.

It did so by taking over a concept that is not Koan's:

- **The environment name belongs to .NET hosting and to the application.** .NET's contract is that
  the name `Production` is production, and that a host with no name is given that name. A second
  vocabulary on top of it is a Koan-specific part where a standard one exists.
- **It told teams how to name environments.** A team with a `QA` or `UAT` environment got
  Production restrictions until it found a Koan setting.
- **It is the same overreach ARCH-0157 removed.** The framework was overriding a choice that is the
  application's, and failing a host for it.

A separate problem was found beside it. `dotnet run` with no launch profile runs as Production,
because that is what .NET names an unnamed host. The quickstart and the `koan-web`,
`koan-semsearch` and `koan-agent` templates shipped no launch profile, so a developer's first run
was a Production host. That is a property of those first-run surfaces, not of the gate.

## Decision

1. **Production is the host's own answer.** `KoanEnv` reads `IHostEnvironment.IsProduction()`,
   `IsDevelopment()` and `IsStaging()`. Where no host environment exists, it compares the name read
   from `DOTNET_ENVIRONMENT` or `ASPNETCORE_ENVIRONMENT`. There is no list of recognised names.
2. **`Koan:Environment:Lower` is removed**, with the posture label on the environment snapshot.
3. **A convenience that runs outside Development and Production says where it ran.** The notice
   names the environment and states that it is not named Production. A production host under
   another name is told once per convenience, in its own log. It is not refused.
4. **A refusal says how an unnamed host is read.** The Production refusal text states that a host
   with no environment name runs as Production, and names `DOTNET_ENVIRONMENT=Development`.
5. **First-run surfaces run as Development.** The `koan-web`, `koan-semsearch` and `koan-agent`
   templates ship `Properties/launchSettings.json`, and the single-file quickstart ships
   `app.run.json`, each setting `ASPNETCORE_ENVIRONMENT=Development`. This is what `dotnet new web`
   does. A deployed host has no launch profile and stays Production by default.

## Consequences

- A custom environment name is a lower environment again, with a notice for each convenience that
  runs there.
- A production host that is not named `Production` runs development conveniences and is warned. The
  hardening guide tells operators to name production `Production`.
- A host built with no environment at all, such as a console application on a bare
  `ServiceCollection`, is a lower environment, as it was before ARCH-0154.
- `DevelopmentOnly` surfaces are unchanged: they exist only under the name `Development`.

## Proof

- `PostureVocabularySpec`: only the name Production is Production; `Test`, `CI`, `Staging`, `QA`,
  `UAT`, `Local` and `Prod` are lower and announce themselves; Development is silent; the refusal
  names its remedy; development-only surfaces are not widened.
- `MultiHostIsolationSpec`: a read outside every host has no environment name and is not Production.
