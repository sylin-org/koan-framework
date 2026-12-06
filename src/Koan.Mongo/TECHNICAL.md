---
type: REFERENCE
domain: core
title: "Sylin.Koan.Mongo - Technical Reference"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-12-06
framework_version: v2.0.0
---

# Sylin.Koan.Mongo - Technical Reference

## Contract

- Registers `MongoBackendOptions`, `MongoClientProvider` (`IMongoClientProvider`), `MongoAdapter` (`NodeId = "mongo"`), and `MongoBackendDiscoveryAdapter` in `AddKoan()`.
- Each unique connection string receives one pooled `MongoClient` via `RouteHolder<MongoClient>`, disposed cleanly when leases return or the host disposes.
- `MongoAdapter.Probe` executes a `ping` command bounded solely by the caller's `CancellationToken` on the host's `TimeProvider`.
- Embedded connection-string credentials are stripped from the published `NodeDeclaration.Route` and stored as an optional `Secret` on `AdapterProfile.Credential`.
