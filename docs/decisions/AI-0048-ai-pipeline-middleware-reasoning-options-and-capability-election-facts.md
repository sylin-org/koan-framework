---
id: AI-0048
slug: ai-pipeline-middleware-reasoning-options-and-capability-election-facts
type: ARCHITECTURE
domain: ai
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-02
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: IAiMiddleware pipeline composition, AiReasoningEffort and ThinkingBudgetTokens forwarding, startup ai.elected.* runtime facts and BootInfo, and InMemoryAi strict schema stub mode
title: Introduce IAiMiddleware pipeline interception, provider-neutral reasoning options, startup capability election facts, and strict InMemoryAi schema mode
related:
  - AI-0043
  - AI-0044
  - AI-0047
  - ARCH-0148
---

# AI-0048: Introduce IAiMiddleware pipeline interception, provider-neutral reasoning options, startup capability election facts, and strict InMemoryAi schema mode

## Context

Dogfooding `Koan.AI` across multi-step agentic workloads, reasoning models, startup diagnostics, and deterministic schema tests exposed four gaps on the existing facade and runtime surfaces:

1. **No cross-cutting pipeline interception seam existed.** Applications wanting custom redaction, quota checks, prompt auditing, or deterministic test interception around `Ai.Chat`, `Ai.Stream`, and `Ai.Embed` had to replace `IAiPipeline` wholesale or wrap `IChatClient`, risking displacement of Koan's built-in `AiCache`, `AiTraceScope`, and routing pipeline.
2. **Reasoning effort and thinking budgets required vendor-specific `VendorOptions`.** `ChatOptions` and `AiPromptOptions` carried only a boolean `Think` flag, forcing callers targeting reasoning-capable models to hand-craft provider-specific bags instead of expressing provider-neutral effort or token budgets.
3. **Startup capability election was invisible in runtime facts and boot logs.** `AiModule` published adapter rosters and source health, but operators and coding agents inspecting `/.well-known/Koan/facts` or startup logs could not directly read which source and provider won election for `Chat`, `Embed`, and `Judge`.
4. **`InMemoryAi` silently returned plain text for unstubbed structured requests.** When a caller forgot to configure `Stub<T>(...)` for a request carrying `ResponseSchema` / `ResponseSchemaName`, `InMemoryAiAdapter` returned `"inmemory: ..."` plain text, masking missing test setup behind downstream JSON parse errors.

**The business sentence:** compose `IAiMiddleware` cross-cutting behavior cleanly around the pipeline, specify `Effort` and `ThinkingBudgetTokens` once on `ChatOptions`, observe startup capability election winners in runtime facts and boot logs, and catch unstubbed structured `InMemoryAi` requests immediately.

```csharp
services.AddAiMiddleware<AuditMiddleware>();

var reply = await Ai.Chat("Solve carefully", new ChatOptions
{
    Effort = AiReasoningEffort.High,
    ThinkingBudgetTokens = 4096
});
```

## Decision

1. **Add `IAiMiddleware` (`Koan.AI`) and `services.AddAiMiddleware<TMiddleware>()`.**
   - `IAiMiddleware` defines default pass-through interception methods for `Prompt(AiChatRequest, next, ct)`, `Stream(AiChatRequest, next, ct)`, and `Embed(AiEmbeddingsRequest, next, ct)`.
   - `AddAiMiddleware<TMiddleware>()` registers implementations in deterministic registration order (first registered is outermost) via `TryAddEnumerable`. `ServiceCollectionExtensions.AddAi()` wraps `KoanAiPipeline` with an internal `MiddlewareAiPipeline` only when middlewares are registered, preserving `AiCache`, `AiTraceScope`, and `AdapterBackedChatClient`/`AdapterBackedEmbeddingGenerator` untouched and avoiding runtime reflection or value-type generic instantiation.
2. **Add `AiReasoningEffort` and `ThinkingBudgetTokens` to `AiPromptOptions` and `ChatOptions`.**
   - `Koan.AI.Contracts.Options.AiReasoningEffort` defines `Minimal`, `Low`, `Medium`, `High`, and `Max`.
   - `ChatOptions` and `AiPromptOptions` expose `Effort` (`AiReasoningEffort?`) and `ThinkingBudgetTokens` (`int?`). `Ai.BuildChatRequest` forwards both onto `AiPromptOptions`, and `ChatOptionsMapper` round-trips them through `AdditionalProperties` so providers translate them consistently without `VendorOptions` boilerplate.
3. **Record `ai.elected.chat`, `ai.elected.embed`, and `ai.elected.judge` runtime facts and emit one startup `KoanLog.BootInfo` line.**
   - During `AiModule.Start`, `AiProvenancePublisher` evaluates enabled sources and `IAiEndpointCatalog` selections using the same capability and priority rules as `AiCategoryRouter` and `Ai.Judge` (`Evaluate` -> `Rerank` -> `Chat` fallback).
   - When sources exist, it records `KoanFactKind.Election` facts (`ai.elected.chat`, `ai.elected.embed`, `ai.elected.judge`) through `IKoanRuntimeFactRecorder` and emits a single `KoanLog.BootInfo` (`ai.election`) line naming the winning source, provider, and priority.
4. **Add `StrictSchemaStubs` on `InMemoryAiBuilder` / `InMemoryAiAdapter`.**
   - Setting `StrictSchemaStubs = true` causes `InMemoryAiAdapter` to throw an `InvalidOperationException` naming the missing schema/request whenever a structured `ResponseSchema` or `ResponseSchemaName` request has no matching stub, instead of falling back to `"inmemory: ..."` text.

## Consequences

- **Positive:** Cross-cutting AI policies compose via standard DI without reimplementing `IAiPipeline` or breaking caching and tracing.
- **Positive:** Callers express reasoning depth and token budgets portably across providers.
- **Positive:** Startup facts (`/.well-known/Koan/facts` and `koan://facts`) and boot logs expose the elected `Chat`, `Embed`, and `Judge` sources immediately at startup.
- **Positive:** Strict schema mode surfaces missing test stubs at the adapter boundary instead of failing downstream JSON deserialization.
- **Negative / Neutral:** `StrictSchemaStubs` defaults to `false` to preserve compatibility for existing tests that rely on generic text fallbacks.

## Coalescence

- **Owners:** `Koan.AI` (`IAiMiddleware`, `MiddlewareAiPipeline`, `ServiceCollectionExtensions`, `AiReasoningEffort`, `AiPromptOptions`, `ChatOptions`, `ChatOptionsMapper`, `AiProvenancePublisher`, `InMemoryAiBuilder`, `InMemoryAiAdapter`).
