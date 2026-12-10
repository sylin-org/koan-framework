---
id: ARCH-0156
slug: carried-context-is-admitted-before-restore
domain: ARCH
status: Accepted
date: 2026-12-10
title: A carried context value from a peer is admitted before it is restored; a carried tenant must exist on the receiving host
related:
  - ARCH-0100
  - ARCH-0113
  - ARCH-0099
---

# ARCH-0156: A carried context value from a peer is admitted before it is restored; a carried tenant must exist on the receiving host

## Context

Durable context carriage (ARCH-0100, moved beneath Core by ARCH-0113) restores an opaque bag at a
stated `ContextIngressTrust`. The registry validates axis identities and trust, then each carrier
parses its own value. Nothing asks whether the value names something that exists.

For tenancy that gap is real. `TenantContextCarrier.Restore` turns any well-formed `v1:id:<id>` into
`Tenant.Use(id)`. A message from a peer that names a phantom or deleted tenant runs its handler, and
writes, under a tenant this host has never created. Only Communication restores below
`HostTrusted`: a signed mesh delivery is `Authenticated`. Every local durable restore (jobs, outbox,
cache eviction, embedding and media work, held transactions) restores at `HostTrusted` what this
host captured itself.

The assessment raised further concerns, checked against the code before this decision:

- The explicit host token needs no new rule. On Transport and Events, `ScopeContextPlan.Restore`
  re-binds the subject's scope, and binding a non-`[HostScoped]` subject under host scope already
  throws `ScopeRequiredException`.
- The data-route axis needs none either. An unknown source fails in the adapter resolver, the adapter
  goes through the provider catalogue, and partition names are already validated.
- "Active" tenant cannot be checked: `TenantRecord` has no lifecycle status. Existence is the only
  fact the registry holds.
- A holder of the mesh key can name any tenant that does exist. That is what `Authenticated` means;
  narrowing it needs per-publisher keys, which is a separate decision.

Tenant existence lives in durable data, so a check is asynchronous. `Restore` is synchronous and
must stay so: it pushes `AsyncLocal` state, and state pushed inside an awaited method does not
reach that method's caller.

**The business sentence:** work from another host runs only under a tenant this host knows.

## Decision

1. **The carrier contract gains one admission step.** `IKoanContextCarrier` gets a
   default-interface member, `ValueTask Admit(string captured, CancellationToken ct) => default`.
   Existing carriers compile and behave unchanged.

2. **The registry owns when admission runs.** `KoanContextCarrierRegistry.Admit(bag, trust, ct)`
   returns at once for a `HostTrusted`, null, or empty bag. Otherwise it validates the bag exactly as
   `Restore` does (identities, unknown axes, trust), then awaits each present axis's `Admit` in
   ordinal order. It restores nothing. A refusal or failure is recreated at the boundary as a safe
   `KoanContextCarrierException`; cancellation propagates.

3. **A new refusal kind.** `KoanContextCarrierException.AdmissionRefused(axisKey)` and
   `FailureKind.AdmissionRefused`. The message names the axis and the correction (create the value on
   this host, or stop sending work under it), never the carried value.

4. **The ingress awaits admission, then restores synchronously.** `CommunicationIngress.Dispatch`
   awaits `contextCarriers.Admit(envelope.Context, ingressTrust, ct)` after pushing its host scope and
   before either restore path. The restores stay synchronous in the same method, so their scopes
   stay in the handler's flow. Host-trusted restores elsewhere are untouched and pay nothing.

5. **The tenant carrier checks existence.** `TenantContextCarrier.Admit` admits the host token. For a
   tenant id it reads `TenantRecord.Get(id, ct)` under `Tenant.None()`; the record is `[HostScoped]`,
   the same registry the inbound HTTP resolvers read. A miss throws `AdmissionRefused`. The receiving
   host's own Open-posture local tenant (`dev`) is admitted without a row, because that tenant never
   has one; the Open posture is already confined to Development (ARCH-0128).

## Consequences

- **Positive:** a peer cannot start work under a tenant this host does not have. The delivery fails
  before any context is restored or any handler runs, and the log carries the axis, not the id.
- **Positive:** the rule is held in one place by shape. A future carrier whose value must exist
  overrides one method; the registry decides when it runs.
- **Negative:** one registry read per authenticated delivery that carries a tenant. It is not cached:
  a cache would admit a tenant after it is deleted.
- **Operational:** every host that receives a tenant's mesh work must hold that tenant's
  `TenantRecord`. Specs that publish under an uncreated tenant over a signed external adapter must
  seed the record first.
- **Unchanged:** a holder of the mesh key can still name any tenant that exists.

## Rejected

- **A synchronous `Validate(string)` inside `Restore`.** Existence lives in durable data, so it would
  force sync-over-async on the delivery path, and it would run on every host-trusted local restore.
- **An async `RestoreAdmitted` on the registry that admits and then restores.** Restoration pushes
  `AsyncLocal` state; inside an awaited method that state is discarded when the method returns, so the
  handler would run without its context. Admission and restoration are therefore two calls.
- **Checking tenant lifecycle ("active").** There is no status on `TenantRecord` to check.
- **Refusing the host token unless the subject is `[HostScoped]`.** Already enforced by the scope
  re-bind on Transport and Events.
- **Per-publisher keys in this change.** They address who may name which tenant, a different question.
  Left for its own decision.

## Coalescence

- **Owner:** `Koan.Core/Context` (`IKoanContextCarrier`, `KoanContextCarrierRegistry`,
  `KoanContextCarrierException`) for the step and its timing; `Koan.Tenancy` for the tenant rule;
  `Koan.Communication` for the one ingress that restores below `HostTrusted`.
- **Closest pattern:** the registry's existing identity and trust validation, now shared by `Admit`
  and `Restore`.

## References

- ARCH-0100 (durable carriage); ARCH-0113 (carriage beneath Core); ARCH-0099 (tenancy posture);
  ARCH-0128 (Open posture confined to Development).
