---
type: REFERENCE
domain: core
title: "Sylin.Koan.Mongo"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-12-06
framework_version: v2.0.0
---

# Sylin.Koan.Mongo

Shared MongoDB backend lifecycle, discovery, and per-route `MongoClient` pooling for Koan adapters.

- Target framework: net10.0
- License: Apache-2.0

## Install

```powershell
dotnet add package Sylin.Koan.Mongo
```

## What it provides

- Host-owned `IMongoClientProvider` backed by `RouteHolder<MongoClient>` (`BoundedMemo` with leases, bounded to 128 routes).
- Shared `MongoAdapter` source node (`"mongo"`) with host-clock ping probing (`MongoAdapter.Ask`) and canonical `MongoAdapter.Failures` `FailureMap`.
- Pure `MongoBackendOptions` binding with discovery folded into node reachability.

See [TECHNICAL.md](TECHNICAL.md) for the implementation contract.
