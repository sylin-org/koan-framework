---
id: ARCH-0157
slug: an-open-remove-is-warned-of-never-refused
domain: ARCH
status: Accepted
date: 2026-12-10
title: An open remove is warned of at start, in every environment, and never refuses the host
related:
  - ARCH-0155
  - ARCH-0128
  - SEC-0020
---

# ARCH-0157: An open remove is warned of at start, in every environment, and never refuses the host

## Context

ARCH-0155 made what a host exposes a composition fact. Its fifth decision added a start check: an
Entity whose removal any caller may reach was announced at start, and in Production the host
refused to start unless the application set a consent key.

That refusal broke the application grammar Koan teaches first:

```csharp
public class Todo : Entity;
[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

`dotnet run` with no launch profile and no environment name is Production, as in any ASP.NET Core
application. The quickstart and the `koan-web`, `koan-semsearch` and `koan-agent` templates run
exactly that way, so a developer's first run ended in an exception at start. The nightly NativeAOT
probe failed for the same reason.

Two principles were crossed:

- **Access to an application's Entities is the application's decision.** SEC-0020 leaves an
  undeclared action open. A framework that then refuses to start is deciding for the application.
  The framework's part is to make the consequence visible.
- **A production gate is for a framework convenience that is risky only in production** (ARCH-0128):
  a development key, a discovered local service, a derived base URL. An open Entity action is none
  of those. It is the application's declared, or undeclared, access, and it is the same in every
  environment.

## Decision

1. **An open remove never refuses the host.** The start check logs one warning that names each
   Entity whose removal is open to any caller, and how to narrow it (`[Access(remove: ...)]`). It
   does so in every environment, and the host starts.
2. **There is no consent key.** `Koan:Web:Authorization:AllowOpenRemove` is removed. A setting whose
   only use was to permit the default has nothing left to permit.
3. **A failed exposure collection warns.** When the exposure could not be collected, the start check
   warns that open removals are unknown and points at the startup facts. The host starts.
4. **The exposure fact is unchanged.** The exposure section, `koan.exposure.json` and its drift
   report (ARCH-0155 decisions 1 to 4 and 6) stand as they are. They remain the place a review reads
   what is open.

This supersedes the Production consent in ARCH-0155 decision 5. The rest of ARCH-0155 stands.

## Consequences

- The canonical two-line application starts under `dotnet run` with no environment set, and says
  once that its removal is open.
- An application that wants the closed posture already has the means: `[Access]` per Entity,
  `Koan:Web:Authorization:DefaultDecision=Forbid` for the undeclared case, and
  `Koan:Web:Authorization:RoutesDeclareAccess` to stop at start on an undeclared route. Those are
  the application's own settings, chosen by the application.
- A deployment that sets the removed key is unaffected: the key is no longer read.
- The warning appears in Development as well. A first run shows it, which is where a developer
  learns the default.

## Proof

- `KoanExposureSpec`: an open remove is warned of by name and the host starts, in Development,
  Staging, Test and Production; a gated removal is not announced.
- `KoanOpenRemoveUncollectedSpec`: a failed collection warns and starts; an empty or unset record
  says nothing.
- `ExposureSectionSpec`: a Production web host with an open remove starts and reports it in the
  exposure.
- The NativeAOT probe (`scripts/aot-verify.ps1`) runs an undeclared Entity controller as a
  published Production binary.
