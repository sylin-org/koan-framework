---
type: ASSESSMENT
domain: ai
title: "Adapter inventory: AI family"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: read-only inventory of the twelve AI adapters and the two AI sub-layers (OpenAI-compatible wire, subscription
    CLI), per the method in README.md; facts and candidates only, no decisions
---

# Adapter inventory: AI family

Method: [README](README.md). Decision this feeds: [ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md).
Raw reports: `raw/ai-<adapter>.md`, one per adapter plus `raw/ai-openaiwire.md` and `raw/ai-cli.md` for the sub-layers.

Columns, in chain order:

| Col | Adapter | Chain | Own `.cs` lines |
|---|---|---|---|
| **OAI** | OpenAI HTTP (`OpenAiAdapter`) | AI → (own wire) | 2,200 (adapter 1,490) |
| **GLM** | GLM / Zhipu (`GlmAdapter`) | AI → OAI wire, by composition | 308 |
| **Gem** | Gemini HTTP (`GeminiAdapter`) | AI | 1,960 (adapter 1,571) |
| **Ant** | Anthropic HTTP (`AnthropicAdapter`) | AI | 1,749 (adapter 1,338) |
| **Oll** | Ollama | AI | 1,394 |
| **Cfy** | ComfyUI | AI | 1,278 |
| **Onx** | ONNX (in-process) | AI | 904 |
| **OW** | `Koan.AI/Adapters/OpenAiWire` (sub-layer) | AI → OW | 1,303 |
| **LMS** | LM Studio | AI → OW | 175 |
| **Lcp** | llama.cpp | AI → OW | 177 |
| **CLI** | `Koan.AI/Cli` (sub-layer) | AI → CLI | 1,561 |
| **Cdx** | `codex` (`OpenAiCliAdapter`) | AI → CLI | 965 |
| **Cla** | `claude` (`AnthropicCliAdapter`) | AI → CLI | 842 |
| **Gcl** | `gemini` / `agy` (`GeminiCliAdapter`) | AI → CLI | 1,144 |

Location facts the brief did not assume: the three CLI adapters and GLM do **not** live in `src/Koan.AI`; each lives in
its vendor's connector directory and shares that directory's `Constants`, `*Options` and `*Module` with the HTTP
adapter (`src/Connectors/AI/OpenAI/Options/OpenAiOptions.cs:50-68`, `Gemini/Options/GeminiOptions.cs:43-73`,
`Anthropic/Options/AnthropicOptions.cs:39-57` carry the CLI options). Only the two sub-layers live in `src/Koan.AI`.
OAI does **not** derive from `OpenAiCompatibleAdapterBase`: the repository has two OpenAI wire implementations
(`OpenAiAdapter`, 1,490 lines, dialect-driven, used by OAI and GLM; `OpenAiCompatibleAdapterBase`, 950 lines, used by
LMS and Lcp).

Paths below are relative to `src/Connectors/AI/` unless they start with `src/` or `Koan.AI/` (= `src/Koan.AI/`).

## Layer today

`Koan.AI`, adapter-facing parts only, by signature (agents, playbooks, evaluation and caching not surveyed).

| Type | Path | What it is |
|---|---|---|
| `IAiAdapter` | `Koan.AI/Contracts/Adapters/IAiAdapter.cs:15` | Identity (`Id`, `Name`, `Type`), default `ModelManager => null`, default `Capabilities => empty set`, `HasCapability(string)`, `ListModels` |
| `IChatAdapter` | `Contracts/Adapters/IChatAdapter.cs:8` | `CanServe(request)`, `Chat`, `Stream` |
| `IEmbedAdapter`, `IImagineAdapter`, `IEditAdapter`, `IOcrAdapter`, `IRerankAdapter`, `IEvaluatorAdapter`, `ISpeakAdapter`, `ITranscribeAdapter`, `IRenderAdapter` | `Contracts/Adapters/` | One verb each, 12–21 lines each. Structural capability per ARCH-0151 §3 already, beside the string set |
| `IAiSourceInspector` | `Contracts/Adapters/IAiSourceInspector.cs:8` | Optional: inspect an unregistered endpoint |
| `IAiModelManager` | `Contracts/Adapters/IAiModelManager.cs:6` | Optional: `EnsureInstalled`, `Refresh`, `Flush`, `ListManagedModels` |
| `AiCapability`, `AiCapabilityAliases` | `Contracts/AiCapability.cs:8`, `AiCapabilityAliases.cs:7` | String constants (Chat, Embed, Vision, Tools, Streaming, JsonMode, JsonSchema, BatchEmbed, …) and verb normalisation |
| `AiChatRequest` / `AiChatResponse` / `AiChatChunk` | `Contracts/Models/` | Response carries `FinishReason` (free string), `TokensIn`, `TokensOut`. **Chunk has no `FinishReason`, no `TokensIn`, no tool calls**: only `DeltaText`, `Index`, `Model`, `AdapterId`, `TokensOutInc` (`AiChatChunk.cs:3-9`) |
| `AiMessagePart`, `AiToolDefinition`, `AiToolCall` | `Contracts/Models/AiMessagePart.cs:7`, `AiTool.cs:10-26` | Part `Type` is a string; tool schema is a string |
| `AiAttachment`, `AiAttachmentNormalizer` | `Koan.AI/AiAttachment.cs:13,83` | Builders and `FromChatRequest`: attachments out of a chat request |
| `AiProviderFailure` (336) | `Resilience/AiProviderFailure.cs:25` | `EnsureSuccess`, `Create` (two overloads), `TryCreateFromStreamEvent`, `Classify`. Reads ≤8 KiB, parses OpenAI/Anthropic/Gemini error shapes, redacts, never attaches the body |
| `AiProviderException`, `AiProviderFailureKind` | `Resilience/AiProviderException.cs:17` | `HttpRequestException` subtype with `Kind`, `Provider`, `ProviderErrorCode`, `IsTransient` |
| `AiHttpClientFactory` | `Resilience/AiHttpClientFactory.cs:21` | `Create(sp, timeout[, baseAddress])`, `CreateHandler`, `ResolveRetryOptions`, `ResolveTimeProvider` |
| `AiTransientRetryHandler` (218), `AiRetryOptions`, `AiRetryAfter` | `Resilience/` | Delegating handler: retries transient statuses for any verb whose content is replayable (`:78`, `:196`); honours `Retry-After` |
| `AiSecretRedactor` | `Resilience/AiSecretRedactor.cs:12` | **internal**: `Redact(text, secrets, max)`, `CollectSecrets(request)` |
| `IAiProviderActivator`, `AiProviderActivation` | `Providers/IAiProviderActivator.cs:12,19` | What every contributor implements: returns adapter plus `AiSourceDefinition`s |
| `AiProviderSources.Create` | `Providers/AiProviderSources.cs:10` | Builds a source definition |
| `AiProviderContributionTarget` | `Providers/AiProviderContributionTarget.cs:7` | `Add<TActivator>(id)`; the module's `IContributeTo<>` target |
| `AiSourceRegistry` (323), `AiSourceSelector` (353), `AiEndpointCatalog` | `Sources/` | Source registry, selection by capability, endpoint descriptors adapters register into |
| `AiModule.ApplyConfiguredProviderSelections` | `Initialization/AiModule.cs:85` | **Routing against `Koan:Providers`**: `Koan:Providers:Ai` (or legacy `Koan:Ai:Provider`) selects the default source; `Koan:Ai:Providers:<Verb>` → `Koan:Providers:Ai:<Verb>` → `Koan:Providers:Ai.<Verb>` per verb. Adapters do not read it |
| `AiCategoryRouter`, `ProtocolAdapterResolver` | `Pipeline/AiCategoryRouter.cs:22`, `Resolution/ProtocolAdapterResolver.cs:12` | Route resolution to a source and adapter |
| `AiSourceHealthMonitor`, `AiSourcesHealthContributor` | `Health/` | Background source health; one non-critical health contributor |
| `AiReceipt`, `AiStepReceipt`, `AiTraceScope` | `Tracing/AiReceipt.cs:3-13`, `AiTraceScope.cs:8` | Receipts are built by `AiTraceScope.BuildReceipt` (`:156`) from steps recorded **above the adapter** (`Ai.cs:271-347,729-777`, `Work/AiAgent.cs:157`, `Work/AiPlaybook.cs:217`). No adapter references `AiReceipt` |
| `InMemoryAiAdapter` | `Koan.AI/Testing/` | Test adapter |

Sub-layers (detail in their raw reports):

| Type | Path | Offers derived adapters |
|---|---|---|
| `OpenAiCompatibleAdapterBase` (950) | `Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28` | Whole adapter: chat, stream, embed, list, inspect, readiness. **No abstract or virtual members**; derived passes an `OpenAiCompatibleAdapterProfile` (capabilities, labels, readiness flags) |
| `OpenAiCompatibleProviderContributor` (205) | `OpenAiWire/OpenAiCompatibleProviderContributor.cs:44` | Whole activation flow; derived is a one-line shell |
| `OpenAiCompatibleDiscoveryAdapterBase` (108) | `OpenAiWire/OpenAiCompatibleDiscoveryAdapterBase.cs:42` | Discovery probe; derived gives `ServiceName`, `Aliases`, `GetFactoryType` |
| `CliAdapterBase` (653) | `Koan.AI/Cli/CliAdapterBase.cs:15` | `Chat` = gate + sandbox + abstract `ExecuteCli`; virtual `Stream` (one chunk), `GetCuratedModels`; prompt, schema-instruction and host-tool-envelope helpers |
| `CliExecutableResolver` (413), `SystemCliProcessRunner` (109), `CliReadinessProbe` (171), `CliAttachmentSandbox` (108) | `Koan.AI/Cli/` | PATH and per-OS install lookup; spawn with timeout and tree kill; auth-presence probe; per-call temp directory used as the child's working directory |

## Matrix

Codes: `SH` SHARED (named in the note or the raw report), `OWN n`, `MIX`, `ABS` ABSENT, `N/A`, `UNS` UNSURE. In GLM,
LMS and Lcp, `SH` means the parent wire (OAI's `OpenAiAdapter`, or OW). In Cdx, Cla and Gcl, `MIX` usually means "CLI
base entry, own spelling".

### A. Shape

| Q | OAI | GLM | Gem | Ant | Oll | Cfy | Onx | OW | LMS | Lcp | CLI | Cdx | Cla | Gcl |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| A1 main type | OWN 1490 | OWN 93 | OWN 1571 | OWN 1338 | OWN 849 | OWN 834 | OWN 503 | OWN 950 | N/A (45) | N/A (47) | OWN 653 | OWN 777 | OWN 670 | OWN 956 |
| A1 contributor | OWN 167 | OWN 141 | OWN 153 | OWN 143 | OWN 234 | OWN 233 | OWN 275 | OWN 205 | SH (7) | SH (7) | N/A | OWN 158 | OWN 172 | OWN 188 |
| A2 base class | none | none, wraps `OpenAiAdapter` | none | none | none | none | none | root | SH(OW) | SH(OW) | root | SH(CLI) | SH(CLI) | SH(CLI) |
| A3 verb interfaces | 6 | 2 | 4 | 1 | 2 + model mgr | 2 | 3 | 2 | SH | SH | 1 | 1 + Imagine | 1 | 1 + Imagine |
| A4 string capability set | OWN 30 | MIX | OWN 16 | OWN 11 | OWN 14 | OWN 5 | OWN 5 | SH profile | OWN 10 | OWN 10 | abstract | OWN 11 | OWN 8 | OWN 11 |
| A4 same set again in contributor | OWN 20 | OWN 23 | OWN 16 | OWN 10 | OWN 8 | OWN 6 | OWN 7 | OWN 6 | SH | SH | N/A | OWN 11 | OWN 8 | OWN 11 |

A3 detail: OAI Chat, Embed, Imagine, Edit, Transcribe, Speak; GLM Chat, Embed; Gem Chat, Embed, Imagine, Edit; Ant
Chat; Oll Chat, Embed, `IAiModelManager`; Cfy Imagine, Edit; Onx Embed, Evaluator, Rerank; OW Chat, Embed plus
`IAdapterReadiness`, `IAsyncAdapterInitializer`. Every adapter but the CLI base also implements `IAiSourceInspector`.

### E. Schema and lifecycle

| Q | OAI | GLM | Gem | Ant | Oll | Cfy | Onx | OW | LMS | Lcp | CLI | Cdx | Cla | Gcl |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| E1 provisioning | N/A | N/A | N/A | N/A | ABS (pull on request) | ABS | OWN 20 (load model) | N/A | N/A | N/A | N/A | N/A | N/A | N/A |
| E3 validate existing | N/A | N/A | N/A | N/A | ABS | ABS | OWN 20 (files) | OWN 19 (default model) | SH | SH | N/A | N/A | N/A | N/A |
| E4 health / readiness | OWN 50 | SH | MIX | MIX | MIX | MIX | ABS | MIX | SH | MIX | OWN 171 | SH | SH | SH |
| E5 per-endpoint client cache | OWN 25 | SH | OWN 35 | OWN 27 | OWN 33 | OWN 33 | ABS | OWN 25 | SH | SH | ABS | ABS | ABS | ABS |
| E6 client / process | SH factory | SH factory | SH factory | SH factory | OWN raw | OWN raw | OWN session | OWN injected | OWN raw | OWN raw | OWN runner | SH | SH | SH |

### F. Cross-cutting

| Q | OAI | GLM | Gem | Ant | Oll | Cfy | Onx | OW | LMS | Lcp | CLI | Cdx | Cla | Gcl |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| F1 ambient scoping | ABS | ABS | N/A | ABS | ABS | ABS | ABS | N/A | ABS | ABS | N/A | OWN 4 | N/A | ABS |
| F3 serializer options | OWN 5 | SH | OWN 5 | OWN 5 | OWN 8 | OWN 230 | N/A | OWN 10 | SH | SH | OWN 248 | OWN 163 | OWN 60 | OWN 30 |
| F4 failure mapping | SH | SH | MIX | SH | OWN 6 | OWN 45 | OWN 20 | MIX | SH | SH | OWN 8 | OWN 12 | OWN 30 | OWN 230 |
| F5 options / resolution | MIX | MIX | MIX | MIX | MIX | MIX | MIX | MIX | MIX | MIX | OWN 372 | MIX | MIX | MIX |
| F6 upstream body in logs | no | no | no | no | **yes** | **yes** | no | **yes** | SH yes | SH yes | no | **yes** | **yes** | **yes** |
| F7 direct environment reads | OWN 3 | SH | OWN 3 | OWN 4 | SH gate | SH gate | ABS | MIX | ABS | ABS | OWN 40 | MIX | SH gate | SH gate |

F1: no adapter reads `EntityContext`, tenant or partition; every HTTP adapter receives `request.InternalConnectionString`
and uses it only to pick an endpoint client. Cdx reads `UserProfile` to find the Codex image cache
(`OpenAI/OpenAiCliAdapter.cs:139`).

### I. AI

| Q | OAI | GLM | Gem | Ant | Oll | Cfy | Onx | OW | LMS | Lcp | CLI | Cdx | Cla | Gcl |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| I1 chat | OWN | SH | OWN 30 | OWN 58 | OWN 12 | N/A | ABS | OWN 45 | SH | SH | OWN 12 | MIX | MIX | MIX |
| I1 stream | OWN | SH | OWN 105 | OWN 155 | OWN 60 | N/A | ABS | OWN 40 | SH | SH | OWN 16 (1 chunk) | OWN 88 | OWN 112 | OWN 105 |
| I1 embeddings | OWN | SH | OWN 70 | ABS | OWN 35 | N/A | OWN 15 | OWN 49 | SH | SH | ABS | ABS | ABS | ABS |
| I1 structured output | OWN | SH | OWN 20 | OWN 60 | OWN 10 | N/A | N/A | OWN 25 | SH | SH | OWN 14 | OWN 7 | OWN 15 | MIX |
| I1 tool calls (chat) | MIX | SH | OWN 10 | OWN 60 | OWN 40 | N/A | N/A | OWN 60 | SH | SH | OWN 282 | MIX | MIX | MIX |
| I1 vision / attachments | OWN 110 | SH | OWN 30 | OWN 200 | OWN 15 | OWN 25 | N/A | OWN 50 | SH | SH | MIX | MIX | MIX | MIX |
| I1 image gen / edit | OWN | ABS | OWN 80 | ABS | ABS | OWN 101 | ABS | ABS | ABS | ABS | ABS | OWN 103 | ABS | OWN 94 |
| I1 other verbs | transcribe, speak | – | – | – | model mgr | – | rerank 66, evaluate 38 | – | – | – | – | – | – | – |
| I1 model listing | OWN | SH (no route) | OWN 80 | OWN 28 | OWN 7 | OWN 49 | OWN 12 | OWN 62 | SH | SH | OWN 4 | MIX | MIX | MIX |
| I2 request building | OWN 330 | SH | OWN 250 | OWN 200 | OWN 33 | OWN 30 | OWN 25 | OWN 225 | SH | SH | MIX | MIX | OWN 67 | MIX |
| I3 finish reason | raw | SH raw | raw | raw | raw | N/A | N/A | raw | SH raw | SH raw | ABS | synth | synth | synth |
| I3 tokens on chat | OWN 3 | SH | OWN 14 | OWN 2 | **ABS** | N/A | ABS | OWN | SH | SH | ABS | OWN | OWN 15 | OWN |
| I3 tokens on stream | ABS | ABS | OWN 45 | OWN 15 | ABS | N/A | N/A | ABS | ABS | ABS | ABS | fallback | fallback | fallback |
| I4 stream parser | OWN SSE 65 | SH | OWN SSE 60 | OWN SSE 60 | OWN NDJSON 26 | N/A | N/A | OWN SSE 45 | SH | SH | none | OWN 95 | OWN | OWN |
| I4 error event in 200 stream | SH throw | SH | SH throw | SH throw | skipped | N/A | N/A | **skipped** | SH skipped | SH skipped | N/A | OWN throw | OWN throw | OWN throw |
| I4 tool calls on stream | dropped | dropped | dropped | dropped | ignored | N/A | N/A | dropped | dropped | dropped | via Chat | dropped | dropped | dropped |
| I5 structured mode | native strict | prompt + json_object | native | native | `format` | N/A | N/A | native strict | SH | SH | prompt | native file | native flag | agy native / gemini prompt |
| I5 truncated or refused | ABS | ABS | MIX (blocked prompt) | OWN 25 throws | ABS | N/A | N/A | ABS | ABS | ABS | ABS | ABS | ABS | ABS |
| I6 tool mapping | OWN 40 | SH | OWN 80 | OWN 80 | OWN 33 | N/A | N/A | OWN 60 | SH | SH | OWN 282 | MIX | MIX | MIX |
| I7 non-success becomes | `AiProviderException` | same | same | same | `HttpRequestException` | `HttpRequestException` | native | `HttpRequestException` | same | same | Timeout/IOE | IOE | IOE | IOE |
| I8 retry | SH handler | SH | SH | SH | none | none | none | none | none | none | none | none | none | none |
| I8 timeout default | 120 s | 120 s | 120 s | 120 s | infinite | 180 s | none | 120 s | option | option | caller | 180 s | 180 s | 180 s |
| I9 credentials | OWN (2 copies) | SH dialect | OWN 10 | OWN 8 (2 copies) | ABS | N/A | N/A | OWN 8 | SH | SH | OWN 29 probe | OWN 12 | OWN 12 | OWN 10 |
| I10 per-model decisions | OWN 20 + dims | OWN dims | OWN 60 + dims | OWN 8 | ABS | ABS | OWN 3 | ABS | ABS | ABS | ABS | OWN 17 | ABS | OWN 17 |
| I11 concurrency gate | ABS | ABS | ABS | ABS | OWN 32 (3) | ABS | OWN 5 lock | ABS | ABS | ABS | OWN RunGated (2) | SH, Stream bypasses | SH, Stream bypasses | SH, Stream bypasses |
| I12 `AiReceipt` | ABS | ABS | ABS | ABS | ABS | ABS | ABS | ABS | ABS | ABS | ABS | ABS | ABS | ABS |

I6 loop owner, for every adapter: the adapter returns `ToolCalls` once and never loops; `Work/AiAgent.cs:112-142`
runs the loop. For the CLI chain the host runs it between turns via the envelope directive (`Koan.AI/Cli/CliAdapterBase.cs:40-44`).
I12, for every adapter: the adapter fills `AiChatResponse` fields; `AiTraceScope` builds the receipt above it, so a
field the adapter leaves null (Oll tokens, every stream's `TokensIn`) is null in the receipt.

## Same question, different meaning

- **Non-success response.** Hosted HTTP four throw `AiProviderException` with a `Kind` (`OpenAI/OpenAiAdapter.cs:1215`,
  `Gemini/GeminiAdapter.cs:1262`, `Anthropic/AnthropicAdapter.cs:118`). OW, Oll and Cfy log the body and call
  `EnsureSuccessStatusCode` (`Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:118-119`,
  `Ollama/OllamaAdapter.cs:149-155`, `ComfyUi/ComfyUiAdapter.cs:419-422`). CLI adapters throw
  `InvalidOperationException` (`OpenAI/OpenAiCliAdapter.cs:528`, `Gemini/GeminiCliAdapter.cs:540`). A caller cannot
  catch one type to learn "rate limited".
- **Ollama chat with tools fails over silently.** On any HTTP failure it drops the tools and retries as a flat prompt
  (`Ollama/OllamaAdapter.cs:104-116,205-212`); every other adapter throws.
- **Error event inside a 200 stream.** OAI, Gem, Ant throw through `AiProviderFailure.TryCreateFromStreamEvent`
  (`OpenAI/OpenAiAdapter.cs:1357`, `Gemini/GeminiAdapter.cs:165`, `Anthropic/AnthropicAdapter.cs:235`); OW skips an
  event without choices (`OpenAiCompatibleAdapterBase.cs:165-168`); Oll skips unparseable lines (`Ollama/OllamaAdapter.cs:781`).
- **Finish reason.** Six HTTP adapters return the vendor string (`end_turn`, `STOP`, `length`, `done_reason`…)
  (`OpenAI/OpenAiAdapter.cs:143`, `Gemini/GeminiAdapter.cs:1093`, `Anthropic/AnthropicAdapter.cs:149`,
  `Ollama/OllamaAdapter.cs:163`); the CLI adapters synthesize `stop` or `tool_calls` (`Anthropic/AnthropicCliAdapter.cs:435,447`).
- **Truncated or refused structured output.** Ant throws `InvalidOperationException` on `refusal`, `max_tokens`,
  `model_context_window_exceeded` (`Anthropic/AnthropicAdapter.cs:1143-1166`); Gem throws `AiProviderException`
  only for a blocked prompt (`Gemini/GeminiAdapter.cs:1283`); all others return the text.
- **Structured output strictness.** OAI and OW send `strict: true` for any schema (`OpenAiCompatibleAdapterBase.cs:611`);
  Ant rejects before sending any schema whose objects are open (`Anthropic/AnthropicAdapter.cs:1043-1096`); GLM and the
  CLI base put the schema in prompt text (`OpenAI/OpenAiAdapter.cs:1180`, `Koan.AI/Cli/CliAdapterBase.cs:283`).
- **Streaming.** HTTP adapters yield as bytes arrive; Cdx, Cla, Gcl buffer the whole process output and yield after
  exit (`Anthropic/AnthropicCliAdapter.cs:122`); agy and the CLI base yield one chunk from `Chat`
  (`Gemini/GeminiCliAdapter.cs:224-232`, `CliAdapterBase.cs:166-180`). All declare `Streaming`.
- **Stream tokens.** Gem and Ant convert cumulative counts to `TokensOutInc` (`Gemini/GeminiAdapter.cs:155-237`,
  `Anthropic/AnthropicAdapter.cs:269-285`); OAI and OW report none and do not request `stream_options`
  (`OpenAI/OpenAiAdapter.cs:189`).
- **Cancellation of a stream.** Ant and Oll end the loop silently (`Anthropic/AnthropicAdapter.cs:196`,
  `Ollama/OllamaAdapter.cs:767`); the other reports record no such loop condition.
- **Missing API key at request time.** Gem throws `InvalidOperationException` (`Gemini/GeminiAdapter.cs:1328-1334`);
  OAI and Ant send without the header (`Anthropic/AnthropicAdapter.cs:1257`); an existing `anthropic` source skips the
  activation key check (`Anthropic/Initialization/AnthropicAdapterContributor.cs:39-50`).
- **Transport `auto`.** HTTP contributors compare only `cli` (`Anthropic/Initialization/AnthropicAdapterContributor.cs:28`,
  `Gemini/Initialization/GeminiAdapterContributor.cs:27`); CLI contributors compare `cloud` and `cli`
  (`Gemini/Initialization/GeminiCliAdapterContributor.cs:29,40`). `auto` therefore means "both register", ranked by
  priority. GLM pins `cloud` (`OpenAI/GlmAdapter.cs:91`).
- **Auth probe.** Cdx turns an `Unauthenticated` probe into `Functional` when an API key is set
  (`OpenAI/Initialization/OpenAiCliAdapterContributor.cs:69-72`); Cla and Gcl do not. The CLI probe reports an
  unknown tool as authenticated (`Koan.AI/Cli/CliReadinessProbe.cs:139,147-149`). Gcl's probe counts `GOOGLE_API_KEY`
  but the adapter injects only `GEMINI_API_KEY` (`Gemini/GeminiCliAdapter.cs:355`).
- **Readiness gating.** Lcp gates chat and embed on readiness and probes `/health`; LMS does neither and does not
  throw on empty embeddings (`LMStudio/LMStudioAdapter.cs:20-22`, `LlamaCpp/LlamaCppAdapter.cs:20-22`). Onx reports `Healthy`
  unconditionally (`Onnx/Initialization/OnnxAdapterContributor.cs:260`).
- **Two tool-envelope parsers in the CLI base** read `arguments_json` and `arguments` with different id fallbacks
  (`Koan.AI/Cli/CliAdapterBase.cs:458,596`).
- **`Model` on a request.** Onx echoes `request.Model` but always runs the configured session
  (`Onnx/OnnxEmbeddingAdapter.cs:153`); every other adapter routes on it.

## Offered and not used

| Shared type | Used by | Implemented again or skipped by |
|---|---|---|
| `AiHttpClientFactory` + `AiTransientRetryHandler` | OAI, GLM, Gem, Ant | Oll (`new HttpClient`, infinite timeout, `Ollama/Initialization/OllamaAiModule.cs:22`), Cfy (`ComfyUi/Initialization/ComfyUiAiModule.cs:33`), LMS and Lcp (`LlamaCpp/Initialization/LlamaCppAiModule.cs:23`): no retry on any of them |
| `AiProviderFailure` | OAI, GLM, Gem, Ant | OW (so LMS, Lcp), Oll, Cfy, all CLI adapters |
| `AiSecretRedactor` (internal) | via `AiProviderFailure` | CLI adapters log stderr or stdout unredacted (`OpenAI/OpenAiCliAdapter.cs:527`); OW, Oll, Cfy log bodies |
| `AiAttachmentNormalizer.FromChatRequest` | CLI base, Cdx, Cla, Gcl, `Ai.cs` | Every HTTP adapter resolves `byte[]` / memory / string / data URI itself: OAI 280, Ant 180, Gem 130, OW 105, Oll 49 lines |
| `OpenAiCompatibleAdapterBase` | LMS, Lcp | OAI and GLM: a second OpenAI wire of 1,490 lines |
| `CliAdapterBase.BuildPromptText` | — | Cla (`BuildPrompts`, private copy), Cdx (`BuildPrompt`, 72), Gcl (`BuildPrompt`, 85) |
| `CliAdapterBase.RunGated` | `Chat`, Cdx and Gcl `Imagine` | Every CLI `Stream` override calls the runner directly (`Anthropic/AnthropicCliAdapter.cs:122`, `Gemini/GeminiCliAdapter.cs:253`, `OpenAI/OpenAiCliAdapter.cs:233`) |
| `CliAdapterBase.Stream` default | — | All three CLI adapters override it |
| `AiCapability` constants | most `Capabilities` sets | Contributors key the embedding capability `"Embedding"` as a literal (OAI `:135`, Onx `:239`, GLM `:123`, Gem, OW) |
| `ServiceDiscoveryAdapterBase` | Oll, Cfy, OW | Cfy's discovery probe news an `HttpClient` per call (`ComfyUi/Discovery/ComfyUiDiscoveryAdapter.cs:30`) |
| Shared test kit `AiAdapterConformanceSpecsBase` | `InMemoryAiConformanceSpec` only | No connector derives from it |

## Irreducible per adapter

What a thin adapter would still hold (merged G1; full lists in the raw reports).

- **OAI**: `v1/chat/completions`, `images/generations|edits`, `audio/transcriptions|speech` routes and snake_case DTOs;
  `OpenAI-Organization` / `OpenAI-Project` headers; reasoning prefixes `o1/o3/o4` and effort map; `gpt-image` vs
  `dall-e` output fields; `whisper` → `verbose_json`; embedding-dimension table (`OpenAI/OpenAiAdapter.cs:245-477,1380-1489`, `Infrastructure/Constants.cs:172`).
- **GLM**: base URL, defaults `glm-5.1`, `glm-5.3-flash`, `embedding-3`; `GLM_API_KEY`, `ZHIPU_API_KEY`; vision model
  switch; schema-as-instruction dialect; embedding dimensions; five provenance items (`OpenAI/Infrastructure/OpenAiWireDialect.cs:96-131`, `GlmProvenanceItems.cs:8-36`).
- **Gem**: `v1beta/models/{m}:generateContent|streamGenerateContent?alt=sse|batchEmbedContents`; `x-goog-api-key`;
  roles user/model and `systemInstruction`; `functionDeclarations/functionCall/functionResponse`; `generationConfig`
  names; `thinkingConfig` with the `gemini-3` switch; `promptFeedback.blockReason`; `responseModalities` for images.
- **Ant**: `v1/messages`, `x-api-key`, `anthropic-version`; block types and `cache_control`; `thinking` and
  `output_config.effort|format`; closed-schema rule; stop reasons; SSE event vocabulary with cumulative
  `output_tokens`; sampling-restricted model prefixes.
- **Oll**: `/api/generate|chat|embeddings|pull|delete|tags|ps|version`; `images`, `think`, `format`, `options` and
  `num_predict` names; NDJSON stream; port 11434; container image.
- **Cfy**: workflow templates (node ids, class types), `{{PLACEHOLDER}}` substitution, `/prompt`, `/history`, `/view`,
  `/upload/image`, `/object_info/CheckpointLoaderSimple`; output parsing; port 8188.
- **Onx**: tensor input names, pooling and output indexing, cross-encoder pair packing, logit handling, `vocab.txt`
  and BERT tokenizer load.
- **LMS**: profile (labels, connection name `LMStudio`, capabilities, three readiness flags), port 1234, alias
  `lm-studio`, service descriptor. 175 lines, of which the module (43) is a copy of Lcp's with the name changed.
- **Lcp**: same shape: profile with `/health` and readiness gating on, port 8080, aliases `llama-cpp`, `llama-server`,
  container image `ghcr.io/ggml-org/llama.cpp:server`. Ten constants in `LlamaCpp/Infrastructure/Constants.cs:9-22`
  are unreferenced.
- **Cdx**: `codex exec` argv (`--sandbox`, `--ephemeral`, `--json`, `-c approval_policy`), image-generation feature
  flag, JSONL event names, `--output-schema` file, `~/.codex/auth.json`, `~/.codex/generated_images`.
- **Cla**: `claude -p` argv (`--safe-mode`, `--strict-mcp-config`, `--tools`, `--output-format`, `--system-prompt`,
  `--json-schema`), result and `stream_event` JSON vocabulary with cache token fields, `~/.claude*` auth paths.
- **Gcl**: two dialects, `gemini` (`-p`, `--output-format`, `--yolo`, stats token totals) and `agy` (`--sandbox`,
  `--print=`, `--json-schema`, `--dangerously-skip-permissions`, `status: ERROR`), auth paths, `poster.png` image file.
- **CLI sub-layer**: per-OS install directories and the Codex bundle lookups (`Koan.AI/Cli/CliExecutableResolver.cs:186-373`),
  npm `.cmd` shim parsing, per-CLI auth paths and env names in the probe (`CliReadinessProbe.cs:134-140`): store
  knowledge of three vendors held in the shared layer.

## Candidates

Observations for the consultant, tagged per ARCH-0151; not decisions.

1. `mandate` — Every non-success response, stream error event and CLI failure becomes one exception type with a
   classified `Kind`, built by the shared failure tool; the body is never logged. Affected: OW (LMS, Lcp), Oll, Cfy,
   Onx, Cdx, Cla, Gcl.
2. `mandate` — Finish-reason vocabulary: the layer owns the terms (stop, length, tool_calls, refusal, content_filter);
   each adapter maps its spelling. Affected: all chat adapters.
3. `mandate` — A stream carries what the chat response carries: tool calls, finish reason, token usage, or the adapter
   does not claim streaming for that request. Requires fields on `AiChatChunk`. Affected: every adapter (see I4 rows).
4. `mandate` — Truncation and refusal on structured output have one result (today Ant throws, Gem throws for a blocked
   prompt only, the rest return text). Affected: all structured-output adapters.
5. `tool` — HTTP client: `AiHttpClientFactory` with retry and timeout, plus the per-endpoint client cache keyed by
   `InternalConnectionString` (six own copies, ~170 lines). Affected: OAI, Gem, Ant, Oll, Cfy, OW.
6. `tool` — SSE reader (`event:`/`data:`/`[DONE]`/comments, malformed-skip policy) and NDJSON reader. Four SSE copies
   (OAI 65, Gem 60, Ant 60, OW 45) and Oll 26.
7. `tool` — Attachment resolution to bytes and MIME (`AiAttachmentNormalizer` exists); adapters keep only the vendor
   block shape. Affected: OAI, Gem, Ant, OW, Oll, Cfy.
8. `tool` — Vendor-options overlay with null-removes semantics. Five copies (OAI, Gem twice, Ant, Oll, OW).
9. `tool` — Credential resolution: configured key, then an ordered list of environment variables, trimmed, whitespace
   empty; written twice in OAI and Ant (adapter and contributor). Affected: OAI, GLM, Gem, Ant; CLI child-env injection.
10. `tool` — Model resolution: request model, else configured default, else corrective error; every adapter has one.
11. `tool` — Cumulative-to-incremental token conversion for streams (Gem, Ant, Gcl).
12. `init step` — Provider activation: existing source → transport switch and environment gate → credential check →
    endpoint (connection string, options, discovery) → descriptor and source registration with capability map. Own in
    every contributor (~1,000 lines across 11); OW already owns it once for LMS and Lcp.
13. `capability` — Capabilities declared as interfaces only. Today each adapter states its string set twice (adapter
    and contributor), Cfy three times; LMS and Lcp inherit tool and vision mapping they do not declare; Oll declares
    `Tools` and `Streaming` while its stream ignores tools; Gem declares three capabilities its source map omits.
    Candidate interfaces: streaming, tool calls, structured output (native vs instructed), vision, batch embed,
    model listing, model management.
14. `capability` member — Embedding dimension per model (three hard-coded tables: OAI, Gem, GLM) and per-model sampling
    restrictions (OAI `o*`, Ant 4-6 prefixes, Gem `gemini-3`).
15. `tool` — Concurrency gate (Oll `SemaphoreSlim` 3, CLI `RunGated` 2) applied by the layer around every operation,
    streams included. Affected: Oll, Cdx, Cla, Gcl.
16. `tool` (CLI sub-layer) — Prompt assembly, result-envelope parsing, failure-detail choice (stderr then stdout),
    JSONL line loop and stream fallback; each CLI adapter keeps its own (~250–400 lines each) beside the base's.
17. `contribution point` — Vendor knowledge in the CLI sub-layer (install paths, auth paths per tool) moves to the
    adapter that owns the vendor, supplied as data to the resolver and probe.
18. `tool` — Wire selection: GLM's dialect branches live in `OpenAiAdapter` (`OpenAI/OpenAiAdapter.cs:490,600,1161,1181`);
    OAI and OW are two OpenAI wires. One wire sub-layer with dialect data would serve OAI, GLM, LMS, Lcp.
19. `mandate` — Health means a probe: Onx hard-codes `Healthy`; Cla writes `Healthy` into the member regardless
    of the probe (the other CLI reports do not say) (`Anthropic/Initialization/AnthropicCliAdapterContributor.cs:164-165`).
20. `contribution point` — Telemetry: the adapter reports usage per call and per chunk on the response; receipts stay
    above the adapter. Oll reports no tokens; no stream reports `TokensIn`.

## Spec adoption

Test projects under `tests/Suites/AI` and the shared bases they derive from (one search):

| Shared kit | Path | Adapters whose tests derive from it |
|---|---|---|
| `OpenAiCompatibleWireSpecs` + `WireProfile` | `tests/Suites/AI/Connectors/Koan.AI.Connector.OpenAI.Tests/OpenAiCompatibleWireSpecs.cs:22`, `Support/WireProfile.cs:12` | OAI (`OpenAiWireConformanceSpec`), GLM (`GlmWireConformanceSpec`). Not LMS, Lcp, OW, despite the name |
| `AiWireHost`, `AiWireRecordingProxy`, `AiWireSanitizer` (not a base class) | `tests/Suites/AI/Connectors/Shared/` | OAI, Ant, Gem wire and live specs |
| `AiAdapterConformanceSpecsBase` | `tests/Suites/AI/Unit/Koan.Tests.AI.Unit/Conformance/AiAdapterConformanceSpecsBase.cs:22` | none (only `InMemoryAiConformanceSpec`) |
| none | `tests/Suites/AI/Connector.LlamaCpp/…/LlamaCppAdapterWireSpecs.cs:16` | Lcp, own fixture `LlamaServerWireFixture` |
| none | `tests/Suites/AI/Unit/Koan.Tests.AI.Unit/Specs/Adapters/` | LMS, Oll, Onx unit specs; CLI adapters in `CliConnectorsAndAttachmentsSpec.cs`; Cfy in `Specs/Connectors/FrontierAndMediaConnectorsSpec.cs` |
| — | `tests/Suites/AI/Connector.Onnx/Koan.AI.Connector.Onnx.Tests/` | contains only `bin/` and `obj/`, no source |

No adapter's tests derive from a spec published by its sub-layer: OW and CLI publish none.

## Confidence

- **Rows spot-checked against source: 42**, three per report in different sections. Onx E4, I11, F5; OAI E5, I3, F7;
  Gem E5, I9, I3; GLM I8, I5, I9; Ant I2, I4, I9; Cla I11, I3, F7; Cfy F6, I4, F5; Oll I3, I11, I1; Lcp E6, A2, A4;
  Gcl I4, I9, I8; Cdx G3, I9, F1; OW F4, F6, I12; LMS A4 twice, E6; CLI I6, G3, I3. All facts held.
- **Citation corrections, no redo**: Ant cited `Options/AnthropicOptions.cs` at lines 381–410 in a 58-line file; Cfy
  cited `ComfyUiAiModule.cs` at 322–341 in a 44-line file. The facts were right; the manager corrected the lines in
  the raw reports (marked `manager-corrected`). Under the README rule a wrong row means a redo on Sonnet; Ant already
  ran on Sonnet, and Cfy's checked rows held, so neither was redone. The consultant may want Cfy redone if line
  precision matters.
- **Adapters redone: none.**
- **Manager resolutions of worker `UNSURE` rows** (all from shared code the workers were told not to read):
  tool-loop owner (OAI, Gem, Ant, LMS, Lcp) → `Work/AiAgent.cs:112-142`; `AiReceipt` filler (Gem, Ant, Cla, Gcl, LMS,
  Lcp) → `AiTraceScope.BuildReceipt` above the adapter; retry scope (Gem, Ant, GLM) → any verb, replayable content
  only (`AiTransientRetryHandler.cs:78,196`); Lcp's 13 and LMS's 8 base-behaviour rows → answered by `raw/ai-openaiwire.md`
  (no `UNSURE` there); CLI base attachment visibility → adapters pass `sandbox.SandboxDirectory` as the child's
  working directory (`Anthropic/AnthropicCliAdapter.cs:92-97`); `auto` (Ant, Lcp) → see "Transport `auto`" above.
- **Remaining `UNSURE`: none** after the resolutions above. The raw files still show the workers' original `UNSURE`
  codes; this file is the merged answer.
- **Method notes**: OAI, Gem and Ant contain the CLI adapters' options and constants, so their line counts are
  scoped to HTTP files. GLM's worker read `OpenAiAdapter` bodies beyond signatures, and said so.
