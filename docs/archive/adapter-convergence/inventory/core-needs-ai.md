---
type: ASSESSMENT
domain: ai
title: "What the AI family needs from the core adapter layer"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: classification of the core adapter-layer parts assumed by specs/data.md section 13, from the AI inventory
    (ai.md and raw/ai-*.md); no new source reading beyond four confirmations cited inline; no recommendations
---

# What the AI family needs from the core adapter layer

Source of facts: [ai.md](ai.md) (row names such as "E5" refer to its matrix). Columns there: OAI, GLM, Gem, Ant, Oll,
Cfy, Onx, OW (OpenAI-compatible sub-layer, carries LMS and Lcp), CLI (sub-layer, carries Cdx, Cla, Gcl).

## Parts in data.md section 13

| Core part | AI needs it | Copies today | What AI needs that data's wording does not cover |
|---|---|---|---|
| Bounded single-flight async memo | yes | 1 single-flight: OW `_initializationTask` under lock (`Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:372-391`); model lists and CLI executable resolution are not memoized at all (ai.md E5; `Koan.AI/Cli/CliExecutableResolver.cs:23`) | Memo of a remote model catalog and of a resolved executable path, with expiry, not only of computed plans |
| Dependency graph, node states, init pipeline | differently | 11 activation flows, one per contributor, ~1,000 lines (ai.md Candidates 12); OW readiness via `Koan.Core/Adapters/ReadinessStateManager.cs:3` | The node is a provider source or endpoint, not an entity. States AI already uses: Functional, Degraded (default model missing, OW `:408`), Unavailable, Unauthenticated, NotInstalled (`Koan.AI/Cli/CliReadinessProbe.cs:9-10`). A request may wait for readiness (Lcp) |
| Capability binding by interface | yes | Verb interfaces exist (ai.md Layer today); string sets stated twice per adapter, three times in Cfy (ai.md A4) | Capability that varies **per model** (vision, tools, embedding dimension, sampling limits; ai.md I10) and **per path** (stream vs chat: tool calls dropped on every stream, ai.md I4). Partial limit as member: embedding dimension |
| Connection resolution, discovery, `auto`, bounded client cache | yes, `auto` differently | 6 unbounded per-endpoint `HttpClient` caches (ai.md E5); discovery via `ServiceDiscoveryAdapterBase` in Oll, Cfy, OW | The route changes **per request** (`InternalConnectionString` picks the client). In AI, `auto` today means two things: transport `auto` = cloud and CLI both register and rank by priority (ai.md "Transport `auto`"), and local discovery gated by `AiOptions.AutoDiscoveryEnabled`. Neither is "discover, and fail if nothing is found". An existing registered source short-circuits resolution (OW contributor `:68-72`) |
| One probe contract | yes | Inspect on 13 of 14 (ai.md A3 note); discovery probes in Oll, Cfy, OW; `CliReadinessProbe`; Ollama and ComfyUI probe the same endpoint twice (raw/ai-comfyui.md G2) | Probes for non-HTTP endpoints: an in-process model (Onx) and a local executable with auth files (CLI). Outcome must distinguish unauthenticated, not installed and model missing from unreachable |
| HTTP client: retry scope, timeout, bounded capture, redaction | differently | 1 shared (`AiHttpClientFactory`, used by 4); raw `HttpClient` in Oll, Cfy, OW (ai.md "Offered and not used") | Nearly every AI call is a POST (chat, embed, image). "Reads only" would leave all of them unretried; today the handler retries any verb whose content is replayable (`Koan.AI/Resilience/AiTransientRetryHandler.cs:78,196`). Statuses include 429 and 529 with `Retry-After`. Streaming responses (`ResponseHeadersRead`): retry is possible only before headers. Timeouts of 120 s, 180 s, or none (Oll) per operation. Capture bound 8 KiB (`AiResilienceConstants.cs:30`); redaction must cover `x-api-key`, `x-goog-api-key`, `?key=` |
| Credential resolution | yes | OAI twice, Ant twice, Gem, GLM (ai.md I9) | Ordered list of environment variables per provider (`GLM_API_KEY` then `ZHIPU_API_KEY`); credential presence by file (`~/.codex/auth.json`, CLI probe); handing the credential to a child process environment; credential *source* reported without the value (GLM provenance) |
| Name composition | no | 0 | AI places no names in a store namespace. ComfyUI output prefixes and CLI sandbox directories are local, not issued names |
| Failure classification from native codes | yes, wider | 1 shared (`AiProviderFailure`, 4 users); own in Oll, Cfy, OW, Onx and the three CLI adapters (ai.md I7) | Classification of an error event inside a 200 stream; of a process exit code and a JSON error line; kinds RateLimited, Overloaded, Unauthenticated, Forbidden, InvalidRequest, plus a content-blocked or refused outcome (Gem `GeminiAdapter.cs:1283`, Ant `AnthropicAdapter.cs:1143`) |

## Parts AI needs that are not in that list

| Part | AI copies | Another family plausibly needs it? | Placement by that test |
|---|---|---|---|
| Retry-After / rate-limit backoff | 1 shared (`Koan.AI/Resilience/AiRetryAfter.cs:9`) | Yes: vector ES retries 429 (vector.md:326), without reading `Retry-After` | Core, inside the HTTP client part |
| Media normalisation: bytes, MIME, data URI, magic-byte sniffing | 7 (OAI 280, Ant 180, Gem 130, OW 105, Oll 49, Cfy 43, CLI base 61 lines; ai.md "Offered and not used") | Plausibly storage (content type, S3) | Open: core if storage confirms, else AI |
| Streaming response reader (SSE, NDJSON, JSONL process output) | 5 HTTP (OAI, Gem, Ant, OW, Oll) + 3 CLI | No other inventory reads a streamed response (vector writes NDJSON only) | AI layer |
| Model catalog and per-model capability discovery | 9 (ai.md I1 model listing, I10) | No | AI layer |
| Subprocess hosting: executable resolution, runner, sandbox, auth probe | 1 sub-layer + 3 adapters | No | AI layer (CLI sub-layer) |
| Token and usage accounting into `AiReceipt` | every chat adapter fills response fields (ai.md I3, I12) | No | AI layer |
| Concurrency gate around a provider | 2 (Oll `SemaphoreSlim` 3, CLI `RunGated` 2) | None recorded in other inventories | AI layer on the evidence |
| Vendor-options overlay (null removes a key) | 5 (ai.md Candidates 8) | No | AI layer |
| Model provisioning (pull, delete) | 1 (Oll `IAiModelManager`) | No | AI layer |
| Long-running job polling with deadline | 1 (Cfy `/history` loop, `ComfyUi/ComfyUiAdapter.cs:486`) | No | AI layer |

Core parts from data.md section 13 that AI shares: 8 of 9 (name composition is the exception). Of the ten further
parts, one belongs in core (Retry-After), one is open pending storage (media normalisation), eight are AI-only.
