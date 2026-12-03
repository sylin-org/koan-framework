---
type: GUIDE
domain: ai
title: "Adapter convergence: phase 4 cards (AI)"
audience: [ai-agents, maintainers]
status: draft
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: draft
  scope: task cards for the AI layer, cut from specs/ai.md as accepted on 2026-12-02; paths and counts are as of
    authoring on 2f3a1b451 and must be verified; waiting for the consultant's rulings on the open design questions
---

# Phase 4: AI layer

Read [BOOTSTRAP.md](../BOOTSTRAP.md), [specs/core.md](../specs/core.md), then [specs/ai.md](../specs/ai.md) (**Ai§**).
Lane: worktree `koan-wt/ai`, branch `adapter/ai` from `2f3a1b451`; record in [LEDGER-ai.md](../LEDGER-ai.md). Each
card is one slice and one commit, ending "(adapter convergence phase 4, ai N)". Aim: 25 files or fewer per slice;
a card that names a larger count says why.

Every card's proof also includes: build of the projects touched, `Koan.Tests.AI.Unit`, the connector suites of
the adapters touched, `AdapterConformance` derived in the test project of each rebuilt adapter,
`pwsh scripts/forge-verify.ps1 -DockerFree`, `pwsh scripts/docs-lint.ps1`. No AI suite needs Docker.

Core parts used, never restated: `BoundedMemo`, `FailureMap`/`AdapterFailureKind`/`AdapterFailureException`,
`Secret`/`CredentialResolver`, `AdapterHttp`/`HttpProfile`/`RetrySchedule`/`Redactor`, `IAdapterProbe`,
`LocalRoute`/`RouteHolder`, `Koan.Core.Nodes`, `CapabilityBinding`, `AdapterConformance`.

## AI1 · Failure and finish vocabulary

**Spec.** Ai§3 Failure, No silent failover (layer side), Finish reason, Typed output, Empty answer.
**Start here.** `src/Koan.AI/Resilience/AiProviderFailure.cs`, `AiProviderException.cs`, `AiProviderErrorDetail.cs`;
`src/Koan.AI/Contracts/Models/AiChatChunk.cs`; the Anthropic typed-output throw (`AnthropicAdapter.cs:1143`);
Gemini's blocked prompt (`GeminiAdapter.cs:1283`).
**Deliver.** The AI failure kinds over core's (`Refused`, `Blocked`, `Truncated`), expressed as data's kinds are
over core; `AiFinishReason`; `FinishMap`; the layer's one typed-answer check (a typed call that finishes `Refused`,
`Blocked` or `Length` fails with that kind; one that does not parse is core's `InvalidResponse`; amended by
consultant ruling, 2026-12-03); `AiChatChunk` gains `ToolCalls`, `FinishReason`, `Usage`; the response carries the native
finish string.
**Move.** The users of `AiProviderFailure` (OpenAI, GLM, Gemini, Anthropic, the OpenAI-compatible base) onto
`AdapterFailureException` through a `FailureMap`.
**Delete.** `AiProviderFailure`, `AiProviderException`, `AiProviderErrorDetail` (question Q5).
**Proof.** `FinishReasonMap` and the layer part of `AiFailureClassification` (status, refused, blocked, empty
answer) in the AI unit suite; Anthropic, Gemini, OpenAI connector suites; LlamaCpp.
**Not here.** Stream error events and process exits (AI2, AI7); per-adapter maps for adapters not yet rebuilt.

## AI2 · Stream reader and assembler

**Spec.** Ai§5 T1, T2; Ai§3 Stream parity, Cancellation, Usage (stream side).
**Start here.** The OpenAI-compatible base's line reader (`OpenAiCompatibleAdapterBase.cs`, ≈45 lines);
Gemini's cumulative-usage code (≈85) as the assembler's pattern.
**Deliver.** `AiStreamReader` (SSE, NDJSON, JSON lines over a body or a line source; `[DONE]`; malformed line
fails); `AiStreamAssembler` (cumulative to increment, tool-call deltas to complete calls, final chunk with finish
and usage, single-chunk fallback); `UsageShape`, `AiStreamFraming`.
**Move.** The OpenAI-compatible base onto both, requesting `stream_options.include_usage`: the first user, so
neither tool ships without a caller.
**Delete.** The base's own reader loop.
**Proof.** `StreamParity` (tool calls, finish and usage on the final chunk, cancellation throws, an error event
fails the stream there, chunks already yielded stand) against `AiWireHost` recordings; LlamaCpp; AI unit.

## AI3 · Contracts: provider, verbs, limits, catalog

**Spec.** Ai§2, Ai§4, Ai§5 T3, Ai§8 slot.
**Start here.** `src/Koan.AI/Contracts/Adapters/` (11 files); readers of the verb interfaces (≈50 files across
`Koan.AI`, `Koan.AI.Web`, `Koan.Data.AI`, `src/Connectors/AI`, tests).
**Deliver.** `IAiProvider` (replaces `IAiAdapter`), `AiProfile`, the verb interfaces renamed without `Adapter`,
`IChatStream` (`Stream` leaves `IChat`), `IToolCalls`, `INativeSchema`, `IAiModelCatalog` (`ListModels` leaves the
provider), limits as data (`AiModelLimits` on the profile and the catalog entry, answered by `AiLimits`),
`AiModelCatalog` (T3) on `BoundedMemo` with the synchronous snapshot and one single-flight refresh.
`AiSourceSlot` moved to AI4 (consultant ruling, 2026-12-03).
**Delete.** `Capabilities`, `HasCapability`, `CanServe`; `AiCapability` as a declaration.
**Size.** The rename alone is ≈50 files (question Q2). Split (rulings AI3b-d, AI3c): **AI3a** mechanical rename and
`IAiProvider`; **AI3b** the interfaces, limits as data, the derived names; **AI3c** T3 as a layer service keyed by
source, internally, so AI4 deletes the lookup with no app-visible change.
**Proof.** `ModelResolution`, `CatalogSpec` (limit members do no I/O; an absent model refreshes once); AI unit,
AI web, Data AI, every connector suite.

## AI4 · Activation and election

**Spec.** Ai§5 T10, Ai§6 Election input and Environment gate, Ai§7; register R19, R21 (OpenAI-compatible rows),
R22, R28, R32, R33, R34, R35.
**Start here.** `src/Koan.AI/Initialization/AiModule.cs:85`, `Sources/` (registry, selector, endpoint catalog),
`Providers/`, `Health/` (`AiSourceHealthMonitor`, `AiSourcesHealthContributor`), the eleven
`*AdapterContributor` files and `OpenAiCompatibleProviderContributor`, `OpenAiCompatibleDiscoveryAdapterBase`.
**Deliver.** One compose step in the layer: the source node declared from `AiProfile` and the binding, with
`AiSourceSlot` (moved from AI3; Ai§8) holding the source's `AiModelCatalog` handle unchanged and the catalog read
at Validate; the
environment gate per subscription transport read from the profile; election in three steps (configuration,
local probes with no model call, CLI first then priority), naming the winner and why in facts; elected nodes
required (R33). Discovery and reach become one probe (R19, R32). The node hands its owner a bound
`AdapterHttp` (R35; needs a core change, question Q1). Default timeouts from options only (R34). Health from the
graph (R22, R28).
**Delete.** AI3c's internal catalog lookup (`AiModelCatalog.For`); every contributor, the OpenAI-compatible
discovery base, `AiSourceHealthMonitor`,
`AiSourcesHealthContributor`, the vendor `Transport` option and `auto` as an election value,
`OpenAiCompatibleAdapterProfile` readiness flags; LlamaCpp and LM Studio rows in `Koan.Core.Probe.Tests` (R21;
question Q1d).
**Size.** ≈35 files: all contributors leave together, because a second registration path for the adapters not
yet moved is the shim rule 4 forbids (question Q3).
**Proof.** Election spec (configured wins; nothing configured: a signed-in CLI beats a present key; reasons in
facts); `UniversalProvidersSwitchboardSpec`; ProviderActivation suite; AI web; LlamaCpp conformance with discovery
as reach.

## AI5 · Usage and gate

**Spec.** Ai§5 T4, T5; Ai§3 Usage.
**Start here.** `Ai.cs:729-1351` (receipts per verb), `Work/AiAgent.cs:144-157`, `Tracing/`, Ollama's semaphore,
CLI `RunGated`.
**Deliver.** One `AiStepReceipt` around every adapter call, plain chat and stream included (question Q4);
`AiProviderGate` per source from `MaxConcurrent`, held across a stream.
**Delete.** Per-verb receipt code in `Ai.cs`; the agent's own step recording.
**Proof.** `UsageReported` (a `Usage = None` source says so, not zero); a gate spec (stream holds the permit);
AI unit, AI web.

## AI6 · Anthropic, the reference cloud adapter

**Spec.** Ai§11 step 5; Ai§5 T6, T7; Ai§3 Credentials at use; R15.
**Deliver.** Anthropic rebuilt to Ai§2 (keeps only its row): `VendorOptionsOverlay` (T6) and `AiMedia` (T7)
land here with Anthropic as their first user; source-generated wire context through `AdapterHttp.Send<T>`.
`AiAdapterConformanceSpecsBase` becomes the capability spec base.
**Delete.** Anthropic's contributor remnants, `WireJsonOptions`, its media, overlay, reader and model resolution.
**Proof.** `AnthropicConformance : AdapterConformance` plus the capability specs (`ChatSpec`, `StreamParity`,
`ToolCallSpec`, `NativeSchemaSpec`, `CatalogSpec`, `CredentialPresence`); Anthropic connector suite.
Lines 1,749 → ≈550.

## AI7 · CLI sub-layer and claude, the reference CLI adapter

**Spec.** Ai§5 CLI sub-layer, T8, T9; Ai§3 Failure (process exit); phase-1 gap "Redactor for child processes".
**Deliver.** Runner reads stdout line by line into T1; captured output through core's `Redactor`, bounded as
`AdapterHttp` capture; vendor paths and auth indicators into each CLI profile; `AiTranscript` (T8) and the
instructed fallbacks (T9, one envelope parser) with the CLI base as first user; gate held on CLI streams;
claude rebuilt; CLI options leave `AnthropicOptions` for the claude adapter's own options.
**Delete.** `CliAdapterBase.Stream`, `BuildPromptText`, its two envelope parsers, unbounded stderr, raw output
logs, vendor tables in `CliExecutableResolver` and `CliReadinessProbe`.
**Proof.** `ClaudeCliConformance : AdapterConformance`; `StreamParity` on a recorded JSONL transcript; a redaction
spec over a child's stderr; election spec: `anthropic` and `anthropic-cli` on one switchboard entry.
**Merge point 1** after AI7: the layer is proved on one cloud and one CLI adapter.

## AI8 · The OpenAI wire merged

**Spec.** Ai§1, Ai§2 sub-layer row; R7, R15.
**Size.** Split: **AI8a** one wire in `Koan.AI/Adapters/OpenAiWire` from both, with `OpenAiWireDialect` as the
dialect type; LM Studio and llama.cpp onto it. **AI8b** OpenAI and GLM onto it; R7 (one credential path);
OpenAI's CLI options leave `OpenAiOptions`.
**Delete.** The second wire in `OpenAiAdapter` (≈1,040 of 1,490 lines leave).
**Proof.** `OpenAiCompatibleWireSpecs` run for all four adapters; conformance for OpenAI, GLM, LM Studio (new test
project, question Q6), llama.cpp.

## AI9 to AI13 · The remaining adapters

One card each, run by workers in their own worktrees after merge point 1 (question Q8), each deleting its own
classifier, reader, media, overlay and model resolution and deriving conformance:

| Card | Adapter(s) | Notes |
|---|---|---|
| AI9 | Gemini | R16: the wait stated in the body (core change, Q1b); block reasons to `Blocked` |
| AI10 | codex, gemini, agy | two adapters for gemini and agy; agy implements no `IChatStream` |
| AI11 | Ollama | native API; no silent failover; `MaxBatch = 1`; `IAiModelManager` at provision; new test project; R21 row |
| AI12 | ComfyUI | job poll on core's `RetrySchedule`; new test project; R21 row |
| AI13 | ONNX | probe loads the session; refuses an unknown model; the test project gains source |

## AI14 · Embedding declarations (R47)

`[Embedding]`, `[Embed]`, `[EmbeddingIgnore]` (Koan.Data.AI) gain the `IEntityDeclaration` marker and fold into
the descriptor. Touches the data lane's descriptor: question Q7 decides who writes which half.

## Open design questions

Sent to the consultant on 2026-12-03; rulings are recorded in [LEDGER-ai.md](../LEDGER-ai.md).
