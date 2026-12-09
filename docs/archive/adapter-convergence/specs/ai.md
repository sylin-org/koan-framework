---
type: GUIDE
domain: ai
title: "Layer spec: AI (with the OpenAI wire and CLI sub-layers)"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: proposal for the AI layer of ARCH-0151 under the core adapter layer, written from the AI inventory and the
    core-needs-ai brief of 2026-12-02; nothing is implemented; statements about today's code cite the inventory,
    which cites source
---

# Layer spec: AI (with the OpenAI wire and CLI sub-layers)

Method: [README](README.md). Parent: [core](core.md) (**C**). Evidence: [AI inventory](../inventory/ai.md) (**Ai**;
"Ai I4" is a matrix row, "Ai C12" candidate 12, "Ai ≠ Streaming" a bullet of *Same question, different meaning*),
the [core-needs brief](../inventory/core-needs-ai.md) and `raw/ai-*.md`. Decision:
[ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md).

## 1. Scope and chain

```
core                       profile, probe, failure map, memo, node graph, AdapterHttp, credentials   -> core.md
  AI layer (Koan.AI)       verbs, model catalog, election, stream assembly, usage, media, gate
    Gemini, Anthropic, Ollama, ComfyUI, ONNX                 directly beneath (Ollama on its native API)
    OpenAI wire (new merged sub-layer)                       OpenAI, GLM, LM Studio, llama.cpp
    CLI sub-layer (Koan.AI/Cli)                              codex, claude, gemini, agy
```

From core, and not restated here: identity, `AdapterProfile`, `IAdapterProbe`, `FailureMap` and
`AdapterFailureKind`, `Secret` and `CredentialResolver`, `AdapterHttp` (retry scope, `Retry-After`, timeout,
capture, redaction), `BoundedMemo`, `AdapterNode` and its states, the init pipeline, `CapabilityBinding`, the
core conformance class. The three transport classes stay: **local** (Ollama, LM Studio, llama.cpp, ComfyUI, ONNX),
**subscription CLI** (codex, claude, gemini, agy), **cloud HTTP** (OpenAI, GLM, Gemini, Anthropic).

**The OpenAI wire earns its place**: four adapters, one wire, written twice today (`OpenAiAdapter` 1,490 lines for
OpenAI and GLM; `OpenAiCompatibleAdapterBase` 950 for LM Studio and llama.cpp; Ai "Offered and not used"). The two
merge into one sub-layer; the difference between them is dialect data (paths, auth header, schema mode, account
headers), which GLM already expresses as `OpenAiWireDialect` (`OpenAI/Infrastructure/OpenAiWireDialect.cs:96-131`).

**The CLI sub-layer earns its place**: three adapters share process hosting, sandbox, executable resolution,
auth probe, prompt rendering and envelope parsing; each also keeps its own copy of the last two
(Ai C16, raw/ai-cli.md G2). It keeps hosting; rendering and envelopes rise to the AI layer (section 5), because
Ollama's `/api/generate` path renders the same flat transcript (`Ollama/OllamaAdapter.cs:604-636`).

**Ollama stays on its native API, directly beneath the layer** (decided), not under the OpenAI wire: pull,
delete, `think` and its `options` names are native, and no inventory row shows `/v1` parity for tools, schema and
stream usage.

## 2. What an adapter is, after

```csharp
sealed class AnthropicAdapter : IAiProvider,             // (new) the one mandatory AI contract
    IChat, IChatStream, IToolCalls, INativeSchema,       // capabilities (section 4), each with its limits
    IAiModelCatalog                                      // + core's IAdapterProbe; profile and failure map from core
{
    public AiProfile Ai { get; }                         // (new) AI part of the profile, below
    public FinishMap Finish { get; }                     // (new) native finish string -> AiFinishReason
}

public sealed record AiProfile                           // (new) declared data, no behaviour
{
    public required AiTransport Transport { get; init; } // Local | Subscription | Cloud
    public required IReadOnlyDictionary<AiVerb, string> DefaultModels { get; init; }
    public int MaxConcurrent { get; init; }              // 0 = no gate; Ollama 3, CLI 2 today (Ai I11)
    public AiStreamFraming? Framing { get; init; }       // Sse | NdJson | JsonLines; null = no native stream
    public UsageShape Usage { get; init; }               // Increments | Cumulative | FinalOnly | None
    public AiModelLimits DefaultLimits { get; init; }    // limits of a model the catalog does not list (section 4)
}
```

**Identity.** An adapter's identity is its provider name (`anthropic`, `anthropic-cli`, `glm`), the name the
`Koan:Providers` switchboard elects by; the module's identity stays the assembly's (C §2). One connector assembly
may hold several adapters: OpenAI holds OpenAI, GLM and codex; Anthropic holds Anthropic and claude; Gemini holds
Gemini, gemini and agy.

An adapter no longer has: `Capabilities`, `HasCapability`, `CanServe`, a contributor, an `HttpClient`, a client
cache, serializer options, a key lookup, a retry loop, a stream line reader, an attachment resolver, an options
overlay, or a model-resolution fallback. What it keeps (Ai "Irreducible", merged G1):

| Adapter | Keeps | Lines today → kept |
|---|---|---|
| OpenAI | dialect data; image, edit, transcription, speech routes and DTOs; `o1/o3/o4` sampling limits; `gpt-image`/`dall-e` output fields; embedding dimensions as catalog limits | 2,200 → ≈450 |
| GLM | dialect data (base URL, key variables, vision model switch, instructed schema), defaults, provenance items | 308 → ≈60 |
| Gemini | `generateContent` routes, `x-goog-api-key`, role and part shapes, function shapes, `generationConfig`, `thinkingConfig` with the `gemini-3` switch, block reasons, image modalities, finish map | 1,960 → ≈650 |
| Anthropic | `v1/messages`, headers, block types, `cache_control`, `thinking`, `output_config`, closed-schema rule, SSE event vocabulary, sampling-restricted prefixes, finish map | 1,749 → ≈550 |
| Ollama | native routes, `options` names and alias map, `think`, `format`, NDJSON event map, pull and delete (`IAiModelManager`) | 1,394 → ≈350 |
| ComfyUI | workflow templates and placeholders, `/prompt`, `/history`, `/view`, `/upload/image`, checkpoint listing, its job poll | 1,278 → ≈550 |
| ONNX | tensor names, pooling, cross-encoder packing, logit handling, tokenizer load, rerank and evaluate | 904 → ≈450 |
| LM Studio | profile: labels, connection name, port, alias, default models | 175 → ≈30 |
| llama.cpp | profile, as LM Studio, with `/health` as its probe path | 177 → ≈30 |
| codex | argv, JSONL event names, `--output-schema` file, image-generation flag and cache path, auth file | 965 → ≈250 |
| claude | argv, result and `stream_event` vocabulary with cache token fields, auth paths | 842 → ≈200 |
| gemini, agy | two adapters (decided): two executables, two argv grammars, two output vocabularies (raw/ai-gemini-cli.md G1); auth paths, `poster.png` | 1,144 → ≈350 together |
| OpenAI wire sub-layer | chat, stream, embed, list wire; dialect type; DTOs | 2,440 (both wires) → ≈900 |
| CLI sub-layer | resolver (generic part), runner that streams lines, sandbox, probe over declared auth indicators | 1,561 → ≈700 |

## 3. Mandates

Required members: `IAiProvider` (at least one verb interface, enforced by the binder), `AiProfile`, `FinishMap`,
and core's three. Behaviours:

| Mandate | Decision | Adapters that change | Proved by |
|---|---|---|---|
| Failure | Every non-success, every error event inside a 200 stream, every non-zero process exit becomes core's `AdapterFailureException` through the adapter's `FailureMap`. AI adds three kinds, each refining core's `InvalidRequest` and never retry-safe: `Refused` (the model declined), `Blocked` (the provider's filter stopped the prompt or answer) and `Truncated` (the answer stopped at the output limit; the message names the fix: raise the output limit or shorten the prompt). Amended by consultant ruling, 2026-12-03. An error event arriving mid-stream fails the stream there; chunks already yielded stand. | OW (so LM Studio, llama.cpp), Ollama, ComfyUI, ONNX, codex, claude, gemini (Ai ≠ Non-success, ≠ Error event) | `AiFailureClassification` |
| No silent failover | A failed call fails. The layer never retries a request in a different shape. | Ollama drops tools and retries as a flat prompt (Ai ≠ Ollama chat with tools) | `AiFailureClassification` |
| Finish reason | `AiFinishReason` (new): `Stop`, `Length`, `ToolCalls`, `Refused`, `Blocked`. The response also carries the native string. A transport that reports none (CLI) maps its result shape to `Stop` or `ToolCalls`, as today. | all chat adapters (Ai ≠ Finish reason) | `FinishReasonMap` |
| Stream parity | A stream carries what a chat response carries: text deltas, tool calls, the finish reason and usage on its final chunk. `AiChatChunk` gains `ToolCalls`, `FinishReason`, `Usage`. A chunk carries **complete** tool calls, never deltas (decided): T2 assembles them, because every consumer needs complete calls (`Work/AiAgent.cs:112-142`). | every adapter: tool calls are dropped on every stream path today (Ai I4); OpenAI and OW report no stream usage and must request it (`stream_options.include_usage`) | `StreamParity` |
| Cancellation | A cancelled stream throws `OperationCanceledException`. The layer's reader owns the loop, so no adapter writes one. | Anthropic, Ollama end silently (Ai ≠ Cancellation) | `StreamParity` |
| Usage | Every call reports usage if the provider reports it: tokens in and out on chat and on the final stream chunk, inputs on embed. A provider that reports none declares `Usage = None` and the receipt says so; it does not report zero. | Ollama reports nothing (Ai I3); every stream lacks `TokensIn` | `UsageReported` |
| Model | A request names a model the source serves, or none. The layer resolves "none" to the profile default and refuses an unknown model before the call when the catalog is authoritative (section 4). | ONNX runs its session whatever model is named (Ai ≠ `Model` on a request) | `ModelResolution` |
| Typed output | A typed call (`AiShape`) whose answer finishes `Refused`, `Blocked` or `Length` fails with core's `AdapterFailureException` refined by `Refused`, `Blocked` or `Truncated`, carrying the native finish string; an answer that finished normally but does not read as the requested type is core's `InvalidResponse`. There is no AI exception type. An untyped chat returns the finish reason. The layer decides it once; no adapter throws for it. Amended by consultant ruling, 2026-12-03. | Anthropic stops throwing `InvalidOperationException` itself; Gemini's blocked prompt becomes `Blocked` (Ai ≠ Truncated or refused) | `NativeSchemaSpec` |
| Empty answer | An empty embedding list, a missing image in an image response, or an empty body is an `InvalidResponse` failure, on every adapter. | LM Studio tolerates empty embeddings, llama.cpp throws (Ai ≠ Readiness gating); OpenAI and Gemini throw `InvalidOperationException` (Ai I7) | `AiFailureClassification` |
| Credentials at use | A source whose credential is expected and found in no source is a node in `unavailable (not configured)` (core 5.2); `Unauthenticated` is kept for a credential that was presented and refused. No request is sent without it; an existing registered source does not skip the check. | Gemini throws at request time; OpenAI and Anthropic send without a key; Anthropic's existing source skips the check (Ai ≠ Missing API key) | `CredentialPresence` (new), core `SecretRedaction` |

## 4. Capabilities

Verb interfaces exist today (`IChatAdapter`, `IEmbedAdapter`, `IImagineAdapter`, `IEditAdapter`,
`ITranscribeAdapter`, `ISpeakAdapter`, `IRerankAdapter`, `IEvaluatorAdapter`, `IOcrAdapter`; Ai "Layer today")
and keep their members, renamed without the `Adapter` suffix where shown. An adapter interface carries verbs only.
A per-model limit is data: an `AiModelLimits` record on the model's catalog entry (`AiModelDescriptor.Limits`),
and the profile's `DefaultLimits` for a model the catalog does not list. The layer answers every limit question in
one place, `AiLimits.Of(provider, model)`: synchronously, with no I/O, from the catalog snapshot the Validate step
loaded (T3, section 7), never through a default interface member. A model absent from that snapshot causes one
single-flight refresh of the catalog before the request fails. Amended by consultant ruling, 2026-12-03.

| Interface | Kind | Limits (`AiModelLimits`) | Fallback when absent | Has it after |
|---|---|---|---|---|
| `IChat` (from `IChatAdapter`) | verb | `Sees`, `Hears`, `Reads` (PDF), `MaxOutput`, `Sampling` (`AiSampling` flags; a setting the model does not take is dropped and recorded on the `AiStepReceipt`, not logged) | election skips the source for chat; a request with an image goes only to a source whose model `Sees`, else corrective error | OpenAI, GLM, Gemini, Anthropic, Ollama, LM Studio, llama.cpp, codex, claude, gemini, agy |
| `IChatStream` (new; `Stream` leaves `IChatAdapter`) | mechanism | — | the layer runs `Chat` and yields one chunk carrying text, tool calls, finish and usage | every HTTP chat adapter; CLI sub-layer once its runner streams lines; **not** agy, which cannot (`Gemini/GeminiCliAdapter.cs:224-232`) |
| `IToolCalls` (new) | guarantee | `CallsTools` | the layer's instructed tool envelope (T9) supplies tool calls through the prompt, warns once per route, and the result says "instructed" | OpenAI, GLM, Gemini, Anthropic, Ollama, LM Studio, llama.cpp. CLIs use the envelope as their spelling, so they do not implement it |
| `INativeSchema` (new) | guarantee | `Constrains` | instructed schema (T9): JSON mode if offered, the schema as an instruction, then the layer validates the answer | OpenAI, Gemini, Anthropic, Ollama, LM Studio, llama.cpp, codex, claude, agy; not GLM (instructed today, `OpenAI/OpenAiAdapter.cs:1180`), not gemini |
| `IEmbed` (from `IEmbedAdapter`) | verb | `Dimension`, `MaxBatch` | election skips; batch above `MaxBatch` is split by the layer; `MaxBatch = 1` replaces Ollama's own loop (`Ollama/OllamaAdapter.cs:362-371`) | OpenAI, GLM, Gemini, Ollama, ONNX, LM Studio, llama.cpp |
| `IImagine`, `IEdit` | verb | `Sizes` | election skips | OpenAI, Gemini, ComfyUI (both); codex, gemini, agy (`IImagine` only) |
| `ITranscribe`, `ISpeak`, `IRerank`, `IEvaluate`, `IOcr` | verb | as today | election skips | OpenAI; ONNX (rerank, evaluate) |
| `IAiModelCatalog` (new; `ListModels` leaves `IAiAdapter`) | mechanism | none: a snapshot read from it is `Authoritative` (the list is complete), held by shape | the catalog is the profile's default models, non-authoritative | OpenAI, Gemini, Anthropic, Ollama, ComfyUI, LM Studio and llama.cpp list their server models. ONNX enumerates its complete loaded in-process model set. GLM and subscription CLIs expose configured defaults. |

AI13 ruling: a complete model list may come from loaded local sessions. ONNX assigns one configured
model name to its fixed source, including its configured evaluator and rerank scorers. The layer
checks named model choices on authoritative sources, refreshes once on a miss, and rejects a
confirmed miss before inference. An implicit source default remains usable as the source's own alias.
| `IAiModelManager` (exists) | mechanism | — | none: a missing model is `degraded` at validate (section 7) | Ollama |

`AiCapability` string constants stop declaring anything; verb names remain only as configuration keys of the
`Koan:Providers` switchboard (`Ai.Imagine`) and as `AiVerb` values. The names a provider has are a projection the
layer derives from its interfaces and limits (`AiCapabilities.Of`), for facts, explanation and the source map;
routing and election read interfaces and limits, never the names. `JsonMode` and `Serve.*` are no longer declared.
Amended by consultant ruling, 2026-12-03.

## 5. Tools

| Tool | What it replaces (Ai rows) | Adapter still supplies |
|---|---|---|
| **T1** `AiStreamReader` (new): SSE, NDJSON and JSON-lines framing over an HTTP body or a process's stdout; comments, `[DONE]`, malformed-line policy (fail, not skip) | own readers in OpenAI 65, Gemini 60, Anthropic 60, OW 45, Ollama 26, codex 95, claude and gemini (Ai I4, Ai C6); ≈450 lines | `Framing`, and a map from one event to chunk parts or a failure |
| **T2** `AiStreamAssembler` (new): cumulative-to-increment usage, tool-call delta assembly into complete calls, final chunk with finish and usage, single-chunk fallback | Gemini 85, Anthropic 15, gemini CLI 30 (Ai C11); the CLI base's one-chunk `Stream` and agy's (Ai ≠ Streaming) | `UsageShape` |
| **T3** `AiModelCatalog` (new): list once per source at Validate, on core's `BoundedMemo` with expiry; the per-model snapshot that limit members read without I/O; one single-flight refresh when a request names a model absent from it; model resolution (request, default, corrective error) | `ListModels` in nine adapters, `Inspect` wrappers in OpenAI 50, Gemini 32, Anthropic 33, ComfyUI 100; three embedding-dimension tables; a model-resolution function in every adapter (Ai I10, Ai C10, Ai C14) | the native list call and the limit spelling per model |
| **T4** Usage accounting: the layer records one `AiStepReceipt` (provider, model, tokens, latency) around **every** adapter call | today steps are recorded by the facade per verb (`Ai.cs:729-1351`) and agents (`Work/AiAgent.cs:144-157`); `Ai.cs` records none for plain chat or stream (grep) | usage on the response (mandate) |
| **T5** `AiProviderGate` (new): a per-source semaphore of `MaxConcurrent`, held across a whole stream | Ollama 32, CLI `RunGated`; every CLI `Stream` override bypasses it today (Ai I11, Ai C15) | `MaxConcurrent` |
| **T6** `VendorOptionsOverlay` (new): merges caller vendor options into a payload; null removes; protected keys (`model`, `stream`) refuse | OpenAI 35, Gemini 35 (two variants), Anthropic 28, Ollama 74, OW 13 (Ai C8) | protected keys |
| **T7** `AiMedia` (from `AiAttachmentNormalizer`, extended; C §12 decision 2): bytes, MIME, data URI, URL passthrough, magic-byte sniffing | OpenAI 280, Anthropic 180, Gemini 180, OW 105, Ollama 49, ComfyUI 43, CLI 61 (Ai "Offered and not used", Ai C7) | the vendor block shape for each media kind |
| **T8** `AiTranscript` (new): renders a conversation as role-labelled prompt text for prompt-only transports | CLI base 79, claude 65, codex 72, gemini 85, Ollama 33 | role labels, if not the default |
| **T9** Instructed fallbacks (new; from the CLI base and GLM's dialect): tool envelope (one parser, not two), schema instruction, JSON extraction and validation against the schema | CLI base 282 (two parsers, `Koan.AI/Cli/CliAdapterBase.cs:458,596`), GLM 25 in the OpenAI wire, gemini prompt path | nothing |
| **T10** Activation: core's compose tier plus section 7; the source definition and its capability map are derived from the profile and the binding | eleven contributors, ≈1,000 lines (Ai C12); OW's contributor (205) | nothing; a module registers the adapter type |

**CLI sub-layer** (stays in `Koan.AI/Cli`): `CliExecutableResolver` without vendor knowledge, `CliProcessRunner`
reading stdout line by line into T1, `CliAttachmentSandbox`, `CliReadinessProbe` over the auth indicators the
adapter declares. Captured process output (stderr, and stdout on failure) goes through core's `Redactor` (C 5.6)
with the same bounded capture `AdapterHttp` uses; the runner no longer returns stderr unbounded, and no CLI adapter
logs raw stdout or stderr (`OpenAI/OpenAiCliAdapter.cs:527`, `Gemini/GeminiCliAdapter.cs:539`; Ai F6). Per-vendor install paths and auth files move into each adapter's profile
(`Koan.AI/Cli/CliExecutableResolver.cs:186-373`, `CliReadinessProbe.cs:134-140`; Ai C17).

**Not layer parts**, by the measure (one copy each): ComfyUI's job polling (`ComfyUi/ComfyUiAdapter.cs:486-541`)
stays in ComfyUI and uses core's `RetrySchedule` and timeout; model provisioning stays behind `IAiModelManager` in
Ollama, with no tool. ONNX's pooling and softmax stay in ONNX.

## 6. Contribution points

| Point | Receives | Answered by |
|---|---|---|
| `IAiMiddleware` (exists) | request, response, chunk stream | AI modules (caching, review) |
| Receipt listener (`AiTraceScope` listener, exists) | each `AiStepReceipt` | tracing, web projections |
| Election input | per verb: the `Koan:Providers` value, registered sources, their transport and priority | configuration only (section 7) |
| Environment gate | a `KoanMagic` per transport that runs locally with a developer's credentials | each CLI adapter's profile, read by the layer's compose step (today each contributor calls `KoanEnv.Gate`) |

## 7. Initialization steps

| Tier | AI step |
|---|---|
| Compose | Bind capabilities (core). Derive the source definition from `AiProfile` and the binding. Apply the environment gate to subscription transports. **Elect** (below). |
| Reach | `Probe` (core). For a CLI: executable resolves, auth indicator present, version answers. For ONNX: model file and vocabulary exist and the session loads. |
| Validate | Catalog read (T3): loads the snapshot every limit member answers from. A default model missing from an authoritative catalog makes the node `degraded`, as OW does today (`Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:408`). |
| Provision | `IAiModelManager.EnsureInstalled` for a missing default model, only when allowed through core's provisioning gate. |
| Verify | none. |

**Election** is the word for what transport `auto` did (C §12 decision 1). It is decided once, at compose, in the
AI layer (`AiModule.ApplyConfiguredProviderSelections`, `Initialization/AiModule.cs:85`, and `AiSourceSelector`
today), in the order data sources already resolve:

1. **Configuration.** The source named by `Koan:Providers:Ai.<Verb>`, else `Koan:Providers:Ai`.
2. **Local probes**, when nothing is configured. Each registered source answers a quick local check that makes
   no model call: a CLI is usable when it is installed and signed in (`CredentialResolver.FromFile`); a cloud
   source when its key resolves; a local endpoint when discovery finds it.
3. **Order among usable sources:** a subscription CLI first, then the rest by priority. A CLI that is present
   wins over an API key that is also present.

**One record per verb** (consultant ruling at merge point 1, 2026-12-03). Election writes one record per verb: the
source that serves it and why, or, when configuration names a source that is unknown or lacks the verb, no source,
with that as the verb's verdict and its correction (compose does not throw). That record is the only answer to "who
serves this verb now". A runtime selection (`Ai.Sources.Select`, `POST /ai/sources/select`) is an operator's routing
choice: it replaces the verb's record only, and refuses a source whose node does not serve, with that node's reason.
A node's `Required` is what configuration elected at compose ("this host is not ready without it") and a runtime
selection never changes it; readiness stays the node's. Every adapter call goes through its node: a source that does
not serve refuses with its node's reason, and the adapter is not called.

Facts and the startup report name the elected source for each verb and why it won, so an unused API key is
never a surprise. Every source registers, and one package may hold several adapters for one vendor
(`anthropic`, `anthropic-cli`): they are separate adapters with separate nodes. The vendor option `Transport`
and its value `auto` are removed (decision 1). `auto` keeps core's meaning only: discover a local endpoint.

Readiness gating on first use is core's (C 5.3) for every source; the profile flags `GateChatAndEmbedOnReadiness`
and `HealthProbePath` go (Ai ≠ Readiness gating).

## 8. Catalog slot

On each source node, a typed slot `AiSourceSlot` (new, with the nodes in AI4; consultant ruling, 2026-12-03): the
`AiProfile`, the capability binding, the source's `AiModelCatalog` (its memo and last snapshot), the gate, and the verbs this source was elected for. A per-request route
(`AiChatRequest.InternalConnectionString`, used by every HTTP adapter; Ai F1) is a child node of its source (C 5.2):
created on first use, bounded and evictable, with its own reach on first use. The child node holds the client for
that route; it shares the source's profile, binding and catalog.

## 9. Specs

- **Every adapter:** core's `ProbeContract` and `SecretRedaction`; `AiFailureClassification` (status codes, a
  stream error event, a process exit, refused, blocked and truncated, empty answer); `FinishReasonMap`; `UsageReported`;
  `ModelResolution`; `CredentialPresence` where a credential is expected.
- **Bound to capabilities:** `ChatSpec`; `StreamParity` (tool calls, finish and usage on the final chunk,
  cancellation throws, an error event fails the stream); `ToolCallSpec`; `NativeSchemaSpec` (a valid answer, and
  `Refused` or `Truncated` on a refused or truncated one, `InvalidResponse` on one that does not parse); `EmbedSpec` (dimension equals `Dimension(model)`, batch
  split at `MaxBatch`); `ImageSpec`; `CatalogSpec`.
- **Fallbacks:** single-chunk stream; instructed tool envelope; instructed schema; embed split.
- **Kits:** `AiAdapterConformanceSpecsBase` (exists, no connector users today; Ai "Spec adoption") becomes the
  capability spec base. `OpenAiCompatibleWireSpecs` with `WireProfile` (exists; OpenAI and GLM only) becomes the
  OpenAI wire sub-layer's spec, run for all four of its adapters. Wire specs replay `AiWireHost` recordings
  (exists). The ONNX test project gains source (it has none; Ai "Spec adoption").

## 10. Removed

`IAiAdapter.Capabilities`, `HasCapability`, `IChatAdapter.CanServe`; `AiCapability` as a declaration;
`AiProviderFailure`, `AiProviderException`, `AiHttpClientFactory`, `AiTransientRetryHandler`, `AiSecretRedactor`
as AI types (moved to core); no AI exception type replaces them, and `AiOutputException` is not added (amended by
consultant ruling, 2026-12-03); `OpenAiAdapter` and `OpenAiCompatibleAdapterBase` as two wires (merged);
`OpenAiCompatibleAdapterProfile` readiness flags; `OpenAiCompatibleProviderContributor` and every per-adapter
`*AdapterContributor`; `CliAdapterBase.Stream`, `BuildPromptText`, and its two envelope parsers (to T8, T9);
vendor paths in `CliExecutableResolver` and `CliReadinessProbe`; unbounded stderr capture in `CliProcessRunner` and every
CLI adapter's raw output log; the `Transport` vendor option and `auto` as an
election value; CLI options inside the HTTP adapters' options types (`OpenAiOptions.cs:50-68`,
`GeminiOptions.cs:43-73`, `AnthropicOptions.cs:39-57`) move to the CLI adapters' own options.

## 11. Order of work

Core steps 1 to 4 come first (C §11; `AdapterHttp` is lifted from AI's own factory, and AI inference calls are
declared `Safe`). Then:

1. `AiFinishReason`, AI failure kinds over core's, `AiChatChunk` fields; the four HTTP adapters that already use
   `AiProviderFailure` adopt the failure map.
2. T1 and T2, with `StreamParity`.
3. `AiProfile`, the capability interfaces and limit members, T3 on core's memo, T10 (core step 6).
4. Election at compose; contributors removed.
5. **Prove the layer on two adapters**: **Anthropic** (cloud: native schema, refusal, tool calls, cumulative stream
   usage, prompt caching) and **claude** (subscription CLI: process hosting, envelope fallback, gate on streams).
   Same vendor, so election between cloud and CLI is proved on one switchboard entry. The local transport is
   already proved by core on the OpenAI-compatible sub-layer.
6. Merge the OpenAI wire; move OpenAI, GLM, LM Studio, llama.cpp onto it.
7. Gemini; codex, gemini, agy; Ollama; ComfyUI; ONNX.

## 12. Decisions

Decided by the owner on 2026-12-02.

| # | Question | Decision |
|---|---|---|
| 1 | How a user restricts a vendor to cloud or CLI once `Transport` goes | The switchboard names the source (`Koan:Providers:Ai = anthropic-cli`). Cloud and CLI are separate adapters, and a package may hold both. With nothing configured, election probes locally and prefers a usable CLI (section 7, Election). |
