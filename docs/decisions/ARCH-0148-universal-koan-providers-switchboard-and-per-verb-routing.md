---
id: ARCH-0148
slug: universal-koan-providers-switchboard-and-per-verb-routing
domain: Architecture
status: Accepted
date: 2026-11-27
title: Universal Koan:Providers configuration switchboard and capability-aware per-verb AI routing
amends:
  - AI-0041
  - ARCH-0114
related:
  - AI-0015
  - AI-0019
  - AI-0043
  - AI-0044
  - ARCH-0044
  - ARCH-0084
---

# ARCH-0148: Universal Koan:Providers configuration switchboard and capability-aware per-verb AI routing

## Context

Each Koan pillar historically exposed its own provider-selection key (`Koan:Data:*`, `Koan:Vector:*`, `Koan:Storage:*`, `Koan:Cache:*`, `Koan:Communication:*`, `Koan:Ai:*`), forcing operators to learn separate configuration shapes when swapping backends in `appsettings.json` or environment variables.

In AI, the problem was sharper: choosing one global runtime (for example, `anthropic-cli` for reasoning and tool calling) could break capabilities that runtime does not implement (`Evaluate` on local `onnx`, or `Imagine` on `openai-cli`, `gemini-cli`, `gemini`, `openai`, or `comfyui`) if global preference forced every verb onto one provider without checking capability support.

**The business sentence:** configure any pillar's provider from one `Koan:Providers` switchboard, override individual AI verbs where needed, and let unsupported verbs fall back automatically to a capable runtime.

```json
{
  "Koan": {
    "Providers": {
      "Data": "postgres",
      "Vector": "qdrant",
      "Storage": "s3",
      "Cache": "redis",
      "Communication": "rabbitmq",
      "Ai": "anthropic-cli",
      "Ai.Imagine": "gemini-cli",
      "Ai.Evaluate": "onnx"
    }
  }
}
```

## Decision

1. **Adopt `Koan:Providers` as the universal cross-pillar provider switchboard.** `KoanProviderPreferences` (`Koan.Core`) reads `Koan:Providers:<Pillar>` and sub-key overrides in both dotted (`Koan:Providers:Ai.Imagine`) and nested (`Koan:Providers:Ai:Imagine`) forms alongside legacy per-pillar keys (`Koan:<Pillar>:Provider`) across `Data`, `Vector`, `Storage`, `Cache`, `Communication`, and `Ai`:
   - `Data`: `Koan:Providers:Data` (and named source sub-keys via `GetSubKeys`) in `DataSourceRegistry`.
   - `Vector`: `Koan:Providers:Vector` in `VectorService`.
   - `Storage`: `Koan:Providers:Storage` (and profile sub-keys) in `StorageModule`.
   - `Cache`: `Koan:Providers:Cache`, `Cache.Local`, and `Cache.Remote` in `CacheServices`.
   - `Communication`: `Koan:Providers:Communication`, `Communication.Transport`, and `Communication.Events` in `CommunicationServiceCollectionExtensions`.
   - `Ai`: `Koan:Providers:Ai` and capability-namespaced overrides (`Ai.Understand`, `Ai.Imagine`, `Ai.Judge`, `Ai.Evaluate`, `Ai.Embed`, `Ai.Tools`, etc.) applied at startup by `AiModule`.
2. **Apply strict precedence from explicit per-call intent down to capability-aware default fallback.** When resolving an AI operation in `ProtocolAdapterResolver` and `AiCategoryRouter`:
   1. Explicit per-call `Source` or active `AiCategoryScope`.
   2. Per-capability live selection (`IAiEndpointCatalog.GetSelectedSource(capability)`), seeded from `Koan:Providers:Ai.<Verb>` / `Koan:Providers:Ai:<Verb>` / `Koan:Ai:Providers:<Verb>` or `Ai.Sources.Select(provider, verb)`.
   3. Global default AI selection (`Koan:Providers:Ai` / `SelectedSourceId`), **only if** the selected source is enabled and its adapter implements and supports the requested capability (`SupportsCapability`).
   4. Capability-based election among registered adapters that support the requested capability.
3. **Preserve automatic capability delegation without code changes.** Globally selecting a text-only runtime such as `anthropic-cli` routes `Chat`, `Understand`, and `Tools` to `anthropic-cli` while cleanly delegating `Evaluate` (to `onnx`) and `Imagine` (to `openai-cli`, `gemini-cli`, `gemini`, `openai`, or `comfyui`) when those providers are referenced. Explicit per-call or per-capability selections remain strict (`AI-0041`) and fail loudly if the named source lacks the capability.

## What this amends

- **AI-0041:** qualifies unqualified default fallback so a global `Koan:Providers:Ai` default only binds capabilities its adapter actually supports, delegating unsupported capabilities to capable providers instead of failing or blocking multi-capability composition.
- **ARCH-0114:** adds `Koan:Providers` as the unified configuration surface governing provider election across pillars while preserving Reference = Intent activation and concern-owned election.

## Consequences

- **Positive:** Swapping a storage engine, vector store, cache, message transport, or AI runtime is a one-line configuration change under `Koan:Providers`, with no application code edits.
- **Positive:** Text-only frontier CLIs (`anthropic-cli`) compose seamlessly alongside local `onnx` evaluators (`AI-0043`) and image generators (`openai-cli`, `gemini-cli`, `comfyui`).
- **Negative / Trade-offs:** Both dotted (`Ai.Imagine`) and nested (`Ai:Imagine`) keys are supported, requiring `KoanProviderPreferences` to check both forms consistently.

## Coalescence

- **Owner:** `Koan.Core` (`KoanProviderPreferences`), `Koan.AI` (`AiModule`, `AiEndpointCatalog`, `ProtocolAdapterResolver`, `AiCategoryRouter`), and pillar modules (`Koan.Data.Core`, `Koan.Data.Vector`, `Koan.Storage`, `Koan.Cache`, `Koan.Communication`).
