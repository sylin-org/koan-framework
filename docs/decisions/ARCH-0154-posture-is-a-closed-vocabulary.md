---
id: ARCH-0154
slug: posture-is-a-closed-vocabulary
domain: ARCH
status: Superseded
superseded_by: ARCH-0158
date: 2026-12-09
title: Environment posture is a closed vocabulary; an unrecognised or absent name is Production
related:
  - ARCH-0128
---

# ARCH-0154: Environment posture is a closed vocabulary; an unrecognised or absent name is Production

> **Status: Superseded by [ARCH-0158](ARCH-0158-the-environment-name-is-the-hosts.md).** The environment name is the host's; there is no closed vocabulary. Content is unchanged.

Amends ARCH-0128. Its law stands: Production is the gate, and a `KoanMagic` still runs in
Development, Staging, Test and CI.

## Context

ARCH-0128 made posture a named decision and chose Production as the gate, for a recorded reason: an
earlier gate on `!IsDevelopment()` broke Test, Staging and CI. That reason still holds. The test
hosts run under `Test` by default, and about 410 spec files rely on auto-provisioning and local
discovery being allowed there.

The gate recognises Production by one exact name. Every other value, including a misspelling
(`Prod`, `Live`, `prd`), a custom name, and no name at all, is treated as a lower environment and
runs every convenience with a notice. ARCH-0128 describes the unset case as fail-closed; that is
true of `DevelopmentOnly` and not of a magic.

So the law says "Production is the gate" and the code says "the string `Production` is the gate".
A deployment that names its environment anything else has the published development mesh key,
anonymous AI endpoints, local service adoption and automatic DDL, and is told so in a log line.

An alternative was considered and rejected: allow a magic only in Development and require consent
everywhere else. It would have closed the same hole by reversing ARCH-0128, against its stated
reason, and every test host would have needed consent configuration to do what it does today.

## Decision

1. **The lower environments are named.** `Development`, `Test`, `CI` and `Staging` are recognised,
   case-insensitively. An application adds its own with `Koan:Environment:Lower` (a list). Nothing
   else is a lower environment.

2. **Anything else is Production.** A name outside the vocabulary, an empty name and an absent name
   resolve to Production posture. `KoanEnv.IsProduction` is true for them, and the gate refuses a
   magic without consent exactly as it does for `Production`.

3. **The refusal names the remedy.** When a magic is refused under an unrecognised name, the message
   states the name it saw and both corrections: use a recognised name, or list this one under
   `Koan:Environment:Lower`.

4. **The posture is a fact.** Composition reports the resolved posture and how it was reached
   (`recognised`, `declared lower`, `unrecognised, treated as Production`, `absent, treated as
   Production`), so `/.well-known/Koan/facts` and `koan://facts` show it.

5. **A hostless process is not exempt.** A console tool or job runner with no `IHostEnvironment` and
   no environment variable is in Production posture. A test host that wants a lower posture already
   names one.

## Consequences

- **Positive:** the failure mode changes from "silently permissive" to "refused with a correction".
  A deployment that misnames Production gets Production.
- **Positive:** no existing test host changes: they name `Test` or `Development`.
- **Breaking:** a team running a lower environment under a custom name (`QA`, `UAT`, `Preview`)
  starts refusing conveniences until it lists the name. One configuration line; the refusal says
  which.
- **Breaking:** `EnvironmentGateSpec` pins the empty name as `AllowedWithNotice`. That pin is the
  behaviour this decision changes, and the spec is updated with it.
- **Not addressed here:** ARCH-0128 still lets the published development mesh key authenticate
  envelopes in Staging, Test and CI. Whether a credential should be a magic at all is a separate
  question. It is recorded in the hardening plan as an owner ruling, not decided by this ADR.

## Coalescence

- **Owner:** `Koan.Core` (`KoanEnv.ComputeSnapshot`, `KoanEnvGate.Decide`). One owner, two methods.
- **Keeps:** `KoanMagic`, consent, `DevelopmentOnly`, and every call site.

## References

- ARCH-0128.
