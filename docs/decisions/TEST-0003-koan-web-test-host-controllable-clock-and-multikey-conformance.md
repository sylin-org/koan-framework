---
id: TEST-0003
slug: koan-web-test-host-controllable-clock-and-multikey-conformance
domain: Testing
status: Accepted
date: 2026-11-27
title: Introduce KoanWebTestHost with TestServer, authenticated principal clients, FakeTimeProvider clock control, and multi-key EntityConformanceSpecs<TEntity, TKey>
related:
  - TEST-0001
  - TEST-0002
  - ARCH-0122
  - DATA-0172
---

# TEST-0003: Introduce KoanWebTestHost with TestServer, authenticated principal clients, FakeTimeProvider clock control, and multi-key EntityConformanceSpecs<TEntity, TKey>

## Context

`KoanTestHost` (`Koan.Testing.Hosting`) previously wrapped generic `IHost` only — offering no `TestServer`, no helper to issue HTTP requests as specific `ClaimsPrincipal` personas/roles/tenants without boilerplate authentication handlers, and no built-in controllable `FakeTimeProvider` clock. In addition, `EntityConformanceSpecs<TEntity>` was constrained to `where TEntity : Entity` (`string` keys only), preventing `Guid`, `int`, and `long` keyed entities from running the standard conformance suite.

**The business sentence:** spin up an in-memory Koan web host in three lines with `KoanWebTestHost.Start(...)`, send authenticated requests via `host.AsUser("alice", roles: ["agent"])`, advance `host.Time` to test `[Ttl]` and schedules deterministically, and run conformance specs across any `TKey`.

## Decision

1. **Introduce `KoanWebTestHost` (`Koan.Testing.Integration` in `Koan.Testing.Hosting`).** Wraps `WebApplication` + `TestServer`, registers a controllable `FakeTimeProvider` (`host.Time` / `host.AdvanceTime(...)` wired into DI `TimeProvider`, `EntityContext.Clock`, and `JobScheduler`), and provides `.CreateClientAs(ClaimsPrincipal)` / `.AsUser(subject, roles, tenantId)` backed by an isolated test authentication scheme.
2. **Generalize `EntityConformanceSpecs<TEntity, TKey>` (`Koan.Testing`).** Extracts key-agnostic conformance assertions to `EntityConformanceSpecs<TEntity, TKey> where TEntity : class, IEntity<TKey>, new() where TKey : notnull`, keeping `EntityConformanceSpecs<TEntity> : EntityConformanceSpecs<TEntity, string>` binary- and source-compatible.

## Consequences

- **Positive:** Eliminates custom `WebApplicationFactory` and test-auth boilerplate in Web, MCP, SSE, TTL, and State Machine specs while extending conformance coverage to `Guid`, `int`, and `long` entities.

## Coalescence

- **Owners:** `Koan.Testing.Hosting` (`KoanWebTestHost`) and `Koan.Testing` (`EntityConformanceSpecs<TEntity, TKey>`).
