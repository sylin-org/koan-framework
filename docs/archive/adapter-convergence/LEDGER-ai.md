---
type: GUIDE
domain: ai
title: "Adapter convergence: AI lane ledger"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-06
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: draft
  scope: the AI lane's record (branch adapter/ai); folded into LEDGER.md by the consultant at each merge point
---

# AI lane ledger

Cards: [tasks/phase-4-ai.md](tasks/phase-4-ai.md). Base: `2f3a1b451`.

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| AI0 | Cards and design questions | Done | `00cc4e18b`, `565350c39` | docs-lint |
| AI1 | Failure and finish vocabulary | Done | core `23daab7f8`, `68244f91d`; `126d4d839` | see entry |
| AI2 | Stream reader and assembler | Done | `cb0be7db3` | see entry |
| AI3 | Contracts, limits, catalog (AI3a, AI3b, AI3c) | Done | AI3a `54825968c`; AI3b `f989b7350`; AI3c `406cae868` | see entry |
| AI4 | Activation and election | Done | `9543701b9`; ledger `9160dfca0` | see entry |
| AI5 | Usage and gate | Done | `7416c7449` | see entry |
| AI6 | Anthropic | Done | `e880bb9cb` | see entry |
| AI7 | CLI sub-layer and claude | Done | `c6301d323` | see entry |
| AI7b | One home for a source (RA7, RA11, RA20): a (the node, one record per verb, calls through the node, no compose throw); b (members as child nodes, one probe, signed-in, configuration keys, inspector) | Done | on `38073c6a1`: a `30cd8cf46`; b1 `f6c13c3e5`; b2 `0b9aa1e82`; c `889a44983` | see entry |
| AI8 | OpenAI wire merged (AI8a, AI8b) | Done | a `889ecc364`, b `e0325a5b0` | see entries |
| AI9 | Gemini | Done | `ea2954d07` | see entry |
| AI10 | codex, gemini, agy | Done | `7fba94307` | see entry |
| AI11 | Ollama | Done | `1f8b26514` | see entry |
| AI12 | ComfyUI | Done | `d6db73528` | see entry |
| AI13 | ONNX reach and model resolution | Done | `853e3512b` | see entry |
| RA3 | Per-wire HTTP and stream failures | Done | `e893d1399` | see entry |
| AI14 | Embedding declarations (R47) | Done | `d3e5d7cde`; core `2b6d22cb7` | build 0e; Core 597/597; EntityDescriptor 29/29; Data.AI 117/117; AI.Unit 456/456; aot-lint 0 |

## Rulings

Consultant, 2026-12-03. Slice plan AI1 to AI14 accepted.

| # | Ruling |
|---|---|
| Q1a | R35 is a core commit at the front of this branch (before AI1): `AdapterProfile.Http`; compose binds `AdapterNode.Http` to the resolved route and credential on the graph's clock; a child gets `parent.Http.At(childRoute)`; no client and no placeholder before the route resolves. |
| Q1b | R16 in the same commit: `HttpProfile.RetryWait`, read only without `Retry-After`, capped by `Retry.MaxDelay`. |
| Q1c | The AI layer sets `Required` on the nodes it elects at compose; R33 stays open. |
| Q1d | Remove the AI rows and references from `Koan.Core.Probe.Tests` as each adapter's discovery and reach become one probe. |
| Q2 | AI3a is one mechanical slice of about 50 files. `Koan.AI.Web` is in the lane; `Koan.Data.AI` gets rename-only edits. |
| Q3 | AI4 at about 35 files: one path, no half-moved contributors. |
| Q4 | Every call gets an `AiStepReceipt`; a failed call's receipt carries the failure kind (app-visible). |
| Q5 | `AiProviderException` goes; AI1 sweeps samples and current docs that catch it; ADRs stay. |
| Q6 | New test projects and `Koan.sln` edits on this branch; the consultant resolves `.sln` conflicts at merge. |
| Q7 | R47 is this lane's, as AI14: rebase first, then send the exact `Koan.Data.Core` change before making it. |
| Q8 | After merge point 1, AI9 to AI13 may run as workers in their own worktrees, at most three at once; the lead reads every diff. **Amended at merge point 1, 2026-12-03:** from AI8 onward one worker per adapter, the lead reviewing each slice; the layer and AI7b stay with the lead. |
| MP1 | Merge point 1 rulings, 2026-12-03: RA18 core, `HttpProfile.Headers` (fixed headers on every request), sent as a core-only commit; RA22 the spec text changes (Ai§3: absent credential is `NotConfigured`, `Unauthenticated` is a presented credential refused); RA23 a CLI form of the fixture in the AI family's `AiConformance`, extracted at AI10's first derivation with claude moving onto it; RA7, RA11, RA20 one lead card, AI7b "one home for a source", before any adapter worker (it replaced the routing card first ruled after AI8); RA15 not a core bug, folded into the Koan.Testing fake-clock row; RA12, RA19, RA21 as owned. |
| AI1a | The failure type is core's: `AdapterFailureException` carries the whole `FailureMeaning` and a `NodeId` (named so to keep `Exception.Source`); no AI exception type. `Refused` and `Blocked` refine `InvalidRequest`; only the AI layer sets `NodeId`. The Problem body: `provider` becomes `node`, `statusCode` becomes `providerCode`, `attempts` leaves (it stays in the message). |
| AI1b | Core gains `AdapterFailureKind.InvalidResponse`: a success whose answer breaks its contract; not transient. **Amended by consultant ruling, 2026-12-03:** specs/core.md 5.8. |
| AI1c | No `AiOutputException`. `AiFailureKind` gains `Truncated` (refines `InvalidRequest`, never retry-safe, the message names the fix). A typed answer that finished normally but does not parse is `InvalidResponse`. **Amended by consultant ruling, 2026-12-03:** Ai§3 Failure and Typed output, Ai§9, Ai§10; to be surfaced to the owner at the merge point. |
| AI3b-a | Limits are data: an `AiModelLimits` record on the catalog entry (`AiModelDescriptor.Limits`, AI3c) and the profile's `DefaultLimits` for a model the catalog does not list. An adapter interface carries verbs only. The layer answers limit questions in one place over the snapshot, with no I/O, never as default interface members. **Amended by consultant ruling, 2026-12-03:** Ai§2, Ai§4. |
| AI3b-b | Sampling is an `AiSampling` flags value on the limits. A setting a model does not take is dropped and recorded on the `AiStepReceipt`, not logged. **Amended by consultant ruling, 2026-12-03:** Ai§4. |
| AI3b-c | Capability names are a projection only (facts, explanation, the source map). Routing and election read interfaces and limits, never names, from AI4. `JsonMode` and `Serve.GGUF` stop being declared; a facts payload that loses them is app-visible. **Amended by consultant ruling, 2026-12-03:** Ai§4. |
| AI3c | T3 is a layer service keyed by source in AI3c; `AiSourceSlot` moves to AI4 with the nodes. The catalog's public shape is the one the slot will hold, and the by-source lookup is internal, so AI4 deletes it with no app-visible change. **Recorded in the cards, 2026-12-03.** |
| AI3b-d | AI3 splits in three: AI3a the renames; AI3b the interfaces, `Capabilities`, `HasCapability` and `CanServe` deleted, the derivation; AI3c `AiModelCatalog` on `BoundedMemo`, limits answered from it, `AiSourceSlot`. |

Test outputs: `tests/Directory.Build.props` keys the test output folder by a hash of the checkout path
(`b1742a308`), so lanes no longer share test `bin` and `obj`; no `TEMP` override is needed.

## Consolidation register (lane)

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| RA1 | AI1 | Data keeps its own failure exception beside core's `AdapterFailureException`, which now carries the family kind and node itself | Core `AdapterFailureException` with `FailureMeaning` | D7: data's failure type converges on core's |
| RA2 | AI1 | Data's malformed store replies are reported as generic failures | Core `AdapterFailureKind.InvalidResponse` | D7: data maps them to `InvalidResponse` |
| RA3 | AI1 | `AiProviderErrorDetail` read vendor fields centrally alongside per-wire HTTP maps | Each adapter's `FailureMap` and `HttpProfile.ReadCodes` | Closed in RA3: HTTP and stream use each wire's map and reader; the shared parser now reads only diagnostic messages. |
| RA5 | AI2 | Anthropic, Gemini, Ollama and the three CLIs each keep their own stream read loop and usage arithmetic; the OpenAI adapter's second wire keeps its own | `AiStreamReader`, `AiStreamAssembler` | Each moves onto both with its rebuild: AI6, AI7, AI8b, AI9, AI10, AI11 |
| RA6 | AI3b | Each contributor still hand-lists its source's capability map (`AiSourceDefinition.Capabilities`), apart from the derived names | T10: the source definition is derived from `AiProfile` and the binding | Closed in AI4 |
| RA7 | AI3b | `Ai.FindAdapter`, `AiSourceSelector`, `ProtocolAdapterResolver`, `AiProvenancePublisher` and `AiController` still match on the derived names | Interfaces and limits (AI3b-c) | AI7b (MP1): routing, `Ai.FindAdapter`, source pins and `Inspect` read nodes and interfaces; no name matching |
| RA8 | AI3b | The CLI base implements `IToolCalls` because its host tool envelope is its own today; the OpenAI-compatible base (LM Studio, llama.cpp) does not, though Ai§4 lists both | T9 instructed tool envelope; the OW wire's tool calls | AI7 (the CLI base drops it when T9 supplies the envelope), AI8a (the merged wire claims it) |
| RA9 | AI3c | The catalog is found through an internal lookup keyed by provider (`AiModelCatalog.For`), and read on first use, not at Validate | `AiSourceSlot` on the source node; the catalog read at Validate | Closed in AI4 |
| RA10 | AI3c | Adapters with a model route still state no default models and no per-model limits on their entries | `AiProfile.DefaultModels`, `AiModelDescriptor.Limits` | Default models: closed in AI4. Entry limits: each adapter's rebuild (AI6, AI8, AI9, AI11, AI12) |
| RA4 | AI1 | Empty answers still throw `InvalidOperationException` in Ollama; `OpenAiCompatibleAdapterProfile.ThrowOnEmptyEmbeddings` lets LM Studio return none | `AiFailure.Empty` (`InvalidResponse`) | AI11 (Ollama), AI8a (the flag leaves) |
| RA11 | AI4 | `AiSourceDefinition` member health (`MemberHealthState`, `TrySetMemberHealth`) has no writer since the timer monitor left | The node's status | AI7b (MP1): `MemberHealthState` and `TrySetMemberHealth` go |
| RA12 | AI4 | Ollama and ComfyUI take an `HttpClient` handed in already bound to an address as their route, for their unit specs | `node.Http` (R35) | AI11 (Ollama), AI12 (ComfyUI) |
| RA13 | AI4 | The OpenAI-compatible base, Ollama and ComfyUI each wait for their node on first use | The layer seam with the gate | Kept in AI5: an adapter's own catalog listing runs inside its node's validate step, so the layer cannot be the only waiter yet. Moves with each rebuild (AI8a, AI11, AI12) |
| RA14 | AI4 | A missing default model is reported as degraded; nothing provisions it (Ollama `EnsureInstalled` is manual) | Provision on the node | AI11 |
| RA15 | AI4 | On a recording test clock that completes waits at once, a node's retry wait runs as a hot loop (seen in the OpenAI and Gemini host specs) | The test clock, not core | Closed: one `WaitRecordingClock : FakeTimeProvider` (`tests/Suites/AI/Connectors/Shared`, linked into the AI unit project) records the waits it advanced through and never fires a timer early; every retrying spec drives its call with core's `TestClock.AdvanceUntil` (100 ms steps, 20 s cap). The three `RecordingTimeProvider` copies, their 10 s threshold and unit's `TimerRecordingTimeProvider` are gone |
| RA16 | AI5 | `Ai.StreamTranscribe` calls its adapter with no receipt and no gate: it yields transcript chunks, not chat chunks | A stream form of T4 over any chunk type | Closed at AI integration. Chat, native transcription and native speech share the same stream gate and step receipt. A source that lacks a native audio stream still returns null from the facade. |
| RA17 | AI5 | Embed receipts carry no input tokens: no adapter fills `AiEmbeddingsResponse.TokensIn` yet | Each adapter's embed answer | AI6, AI8, AI9, AI11, AI13 with each rebuild |
| RA18 | AI6 | `AdapterHttp.Send<T>` takes no request headers, so Anthropic sends `anthropic-version` through `Send(HttpRequestMessage)` with a source-generated `JsonContent` | Core: `HttpProfile.Headers` | Closed: core `448ca2eb8` (cherry-pick of `6234dd62e`); Anthropic declares `anthropic-version` on its profile and posts through `Send<T>`; its own request path is gone. The stream request no longer sends `Accept: text/event-stream` (the payload's `stream` decides; the vendor needs no Accept), and the wire spec asserts the version header instead |
| RA19 | AI6 | The layer does not drop a sampling setting a model refuses and note it on the receipt (Ai§4 `Sampling`); Anthropic and the OpenAI wire drop temperature and top_p and state the limit on their catalog entries | The layer, from `AiLimits.Of(...).Sampling` | Closed: typed `temperature`, `top_p`, `seed` and `stop` are filtered in chat preparation from the elected model's limits, and the completed step's `Note` names dropped fields for chat and stream/fallback. Vendor options keep explicit override precedence; thinking/reasoning-dependent omissions remain wire behavior. Configured default limits reuse the provider's model declaration. OpenAI and Anthropic public-wire specs pass. |
| RA20 | AI6 | `Inspect` (`IAiSourceInspector`) stays on each adapter: listing at a candidate endpoint is not a catalog operation | The probe and the node | AI7b (MP1): `IAiSourceInspector` goes; Anthropic and claude lose it in AI7b, the others in their own slices |
| RA21 | AI6 | The layer resolves a missing model to the default but does not refuse one an authoritative catalog lacks (Ai§3 Model) | `AiModelCatalog` with its single-flight refresh | AI13 checks named choices after readiness and before inference, including the fixed ONNX model. |
| RA22 | AI6 | A required credential found in no source is `NotConfigured` in core; Ai§3 says "unauthenticated" | The spec text | MP1: Ai§3 fixed; closed |
| RA23 | AI7 | Core's conformance fixture gives a loopback port; a CLI's route is an executable, so `ClaudeCliConformance` maps the port onto the executable through its runner | A CLI form of the fixture in `AiConformance` | Closed in AI10: all four CLI adapters derive the fixture |
| RA24 | AI10 | Gemini and Agy both prefer the requested poster file and fall back to the most recent sandbox image | CLI image-file selection in `CliAdapterBase` | Review with the CLI image contracts |

## Entries

### AI1 · Failure and finish vocabulary — Done

**Commits:** core `23daab7f8` (a failure carries its whole meaning and its node) and `68244f91d` (`InvalidResponse`),
both accepted and cherry-picked onto `arch/greenfield-v2`; then this slice. **Lead:** Opus session, 2026-12-03, worktree
`koan-wt/ai`. Rulings AI1a to AI1c above.

**Explore summary.** Before AI1:
- `AiProviderException` was the AI family's own failure type, built by `AiProviderFailure` for Anthropic, Gemini,
  OpenAI and the OpenAI-compatible base. `Koan.AI.Web` projected it as a Problem with `provider`, `statusCode` and
  `attempts`.
- Responses carried the vendor's finish string as `FinishReason`; nothing mapped it to a shared meaning.
- Anthropic threw `InvalidOperationException` itself for a structured answer that stopped on `refusal`, `max_tokens`
  or `model_context_window_exceeded`, in both chat and stream. The layer threw `InvalidOperationException` for a typed
  answer that did not parse. Gemini threw its own exception for a blocked prompt.
- Empty answers threw `InvalidOperationException` in each adapter with its own message.

Intent and expression:
- A provider failure is core's `AdapterFailureException`; the AI family refines its meaning with `AiFailureKind`
  (`Refused`, `Blocked`, `Truncated`) and names the node (`ai:<provider>`).
- An adapter declares a `FinishMap` from its native finish strings to `AiFinishReason`; a response carries both.
- The layer, not an adapter, decides a typed call's answer once (`AiFailure.EnsureTypedAnswer`, `AiFailure.Unreadable`).

Guarantee:
- A typed call that finishes `Refused`, `Blocked` or `Length` fails with that kind (`Length` is `Truncated`), is not
  repaired, is never retry-safe, and its message never carries the model's text.
- A typed answer that finished normally but does not read after the one repair is `InvalidResponse`.
- An empty body, embedding or image is `InvalidResponse` (`AiFailure.Empty`) in Anthropic, Gemini, OpenAI and the
  OpenAI-compatible base.

Failure boundary:
- An untyped chat returns its finish reason and never throws for it.
- A structured stream that stops short ends without throwing; its finish reaches the final chunk in AI2.

Proof:
- `FinishReasonMapSpec` (new): a map ignores case and space, knows nothing of an unknown string, refuses a string
  mapped twice; the OpenAI wire's strings; the Microsoft.Extensions.AI bridge keeps the finish both ways.
- `TypedAnswerSpec` (new): refused, blocked and truncated typed answers fail with their kind after one call;
  truncation names `ChatOptions.MaxTokens`; a non-parsing answer is `InvalidResponse` after one repair; a good one
  returns.
- `AiFailureSpec` and `AiFailureProjectionSpec` (renamed): status and vendor codes, stream error events, the Problem
  body's `node` and `providerCode`.
- `AnthropicStructuredOutputWireSpec`: a refused or cut-short structured answer is returned with its finish;
  `AnthropicHostWireSpec`: `Ai.Chat<T>` on a refusal fails as `Refused` from `ai:anthropic`.
- The Microsoft.Extensions.AI bridge carries `Finish` and `NativeFinish` beside `ChatFinishReason`, so a refusal or
  a vendor string survives a pipeline round trip (`FinishReasonMapSpec`).
- Suites: AI unit 424/424; AI web 29/29; Anthropic 58 (3 live skipped); OpenAI 68 (4 live skipped); Gemini 54 (2 live
  skipped); LlamaCpp 16/16; MCP conformance 180/180; samples GardenCoop C04 1, PulseDesk 1, SnapVault 32; `Koan.sln`
  builds with 0 errors; `forge-verify -DockerFree` GREEN 5/5; docs-lint 0 errors.

**Public surface.**
- Removed: `AiProviderException`, `AiProviderFailure` (now `AiFailure`), `AiProviderExceptionFilter` and
  `AiProviderProblem` (now `AiFailureFilter`, `AiFailureProblem`), `AiChatResponse.FinishReason`,
  `ChatResult.FinishReason`.
- Added: `AiFailureKind`, `AiFinishReason`, `FinishMap`; `AiChatResponse.Finish` and `NativeFinish` (also on
  `ChatResult`); `AiChatChunk.ToolCalls`, `Finish`, `NativeFinish`, `TokensIn`, `TokensOut` (filled from AI2).
- App-visible: code that caught `AiProviderException` catches `AdapterFailureException`; a typed call that was refused
  or truncated throws `AdapterFailureException` rather than `InvalidOperationException`, and so does one whose answer
  does not parse; the Development Problem body has `node` and `providerCode` and no `attempts`; the `POST /ai/chat`
  body has `finish` (`"Stop"`, `"Length"`, `"ToolCalls"`, `"Refused"`, `"Blocked"`) and `nativeFinish` in place of
  `finishReason`.
- Known: a producer that builds `AdapterFailureException` by hand with an unredacted code would show it in the
  Development `providerCode`; codes are redacted where they are captured (`AdapterHttp`, `AiFailure`), not at the
  projection.

**Deferred, named.** `AiProviderErrorDetail` was the shared code reader until RA3 moved native code reads to each adapter;
Ollama's empty answers and LM Studio's empty-embedding flag (RA4); stream finish and usage (AI2).

### AI2 · Stream reader and assembler — Done

**Lead:** Opus session, 2026-12-03, worktree `koan-wt/ai`.

**Explore summary.** Before AI2:
- The OpenAI-compatible base read its stream in its own loop: `data:` lines only, a malformed line logged at debug and
  skipped, an `error` payload inside the 200 ignored, a cancelled read ending quietly.
- Its stream yielded text deltas only. It dropped tool calls, the finish reason and usage, and never asked the wire for
  stream usage.
- The Extensions.AI bridge kept only a chunk's text: `TokensOutInc` from Anthropic was lost between the adapter and
  `Ai.Stream`.

Intent and expression:
- `AiStreamReader` frames events (`AiStreamFraming`: server-sent events or JSON lines) over a body or a line source and
  owns the loop; `AiStreamEvent.Read<T>` reads one event's JSON.
- `AiStreamAssembler` (with `UsageShape`) builds the chunks and the final one.

Guarantee:
- A stream ends with one chunk carrying complete tool calls, the finish reason and the call's usage; increments add up
  to the output usage; no chunk carries a call's deltas.
- A cancelled stream throws. A malformed event fails the stream there as `InvalidResponse`; an `error` payload inside
  the 200 fails it with its classified kind. Chunks already yielded stand.
- The final chunk crosses the Extensions.AI bridge intact.

Failure boundary:
- `stream_options.include_usage` is sent on every stream from the base; a server that rejects it answers 400 as today
  for any field it refuses.
- Only the base uses the tools in this slice (RA5).

Proof:
- `StreamParitySpec` (new, AI unit): framing (joined data lines, event names, comments, `[DONE]`, the last event
  without a blank line, JSON lines), cancellation throws, a malformed event is `InvalidResponse`, usage increments,
  call assembly in index order, the bridge round trip of the final chunk.
- `LlamaCppAdapterWireSpecs` against the loopback llama-server: final chunk with finish and usage
  (`include_usage` requested), tool-call deltas assembled, a malformed line and an in-stream error fail the stream
  after the first chunk.
- Suites: AI unit 434/434; LlamaCpp 19/19; AI web 29/29; Anthropic 58 (3 live skipped); OpenAI 68 (4 live skipped);
  Gemini 54 (2 live skipped); Data AI 117/117; MCP conformance 180/180; samples GardenCoop C04 1, PulseDesk 1,
  SnapVault 32; `Koan.sln` builds with 0 errors; `forge-verify -DockerFree` GREEN 5/5; docs-lint 0 errors.

**Public surface.**
- Added: `Koan.AI.Streaming`: `AiStreamReader`, `AiStreamEvent`, `AiStreamFraming`, `AiStreamAssembler`,
  `UsageShape`.
- App-visible: `Ai.Stream` and adapter streams from LM Studio and llama.cpp end with a final chunk that has no text
  and carries `ToolCalls`, `Finish`, `NativeFinish`, `TokensIn`, `TokensOut`; a malformed line now fails the stream
  instead of being skipped. `Ai.Stream(string)` and `POST /ai/chat/stream` still yield text only.
- Also corrected: `Koan.AI` TECHNICAL listed two AI kinds; it lists `Truncated` too (missed in AI1).

### AI3a · The verb interfaces lose the Adapter suffix; IAiProvider — Done

**Lead:** Opus session, 2026-12-03, worktree `koan-wt/ai`. Ruling Q2: one mechanical slice; `Koan.Data.AI` rename-only.

Renamed, members unchanged (Ai§2, Ai§4): `IAiAdapter` to `IAiProvider`; `IChatAdapter` to `IChat`; `IEmbedAdapter` to
`IEmbed`; `IImagineAdapter` to `IImagine`; `IEditAdapter` to `IEdit`; `ITranscribeAdapter` to `ITranscribe`;
`ISpeakAdapter` to `ISpeak`; `IRerankAdapter` to `IRerank`; `IEvaluatorAdapter` to `IEvaluate`; `IOcrAdapter` to
`IOcr`. Also `IRenderAdapter` to `IRender`: the experimental video verb no adapter implements, which Ai§4's list
omits; the same rule applies to it.

Word-boundary rename across `src`, `tests`, `samples`, `.agents/skills`, `docs/MEMORY.md`, `docs/guides` and the
connector READMEs and TECHNICALs. ADRs, archives, assessments, plans and initiative records keep the old names as
dated evidence. Namespaces, folders, class names (`*Adapter` implementations) and variable names are unchanged: AI3b
splits the interfaces, AI6 onward rebuild the adapters.

Proof: `Koan.sln` builds with 0 errors; AI unit 434/434; AI web 29/29; Anthropic 58 (3 live skipped); OpenAI 68 (4
live skipped); Gemini 54 (2 live skipped); LlamaCpp 19/19; ProviderActivation 2/2; Data AI 117/117; MCP conformance
180/180; `forge-verify -DockerFree` GREEN 5/5; docs-lint 0 errors.

App-visible: code that names a verb interface (`IChatAdapter`, `IEmbedAdapter`, ...) or `IAiAdapter` uses the new
name. 68 files, as Q2 sized it.

### AI3b · Verbs only on the interfaces; limits as data; names derived — Done

**Lead:** Opus session, 2026-12-03, worktree `koan-wt/ai`. Rulings AI3b-a to AI3b-d.

**Explore summary.** Before AI3b:
- Every adapter declared a set of capability names (`IAiAdapter.Capabilities`, read through `HasCapability`) beside
  the interfaces it implemented. The two could disagree: a spec proved that an `IRerank` declaring only `Chat` was
  skipped, and an empty set meant "anything".
- `IChat` carried `Chat`, `Stream` and `CanServe`. `CanServe` answered `true` in every adapter that had it.
- GLM implemented `IEmbed` on every endpoint and threw `NotSupportedException` on `api.z.ai`, which has no
  embeddings route; its set left `Embed` out there.

Intent and expression:
- `IChat` keeps `Chat`; `IChatStream : IChat` holds `Stream`; `IToolCalls` and `INativeSchema` are member-less
  guarantees. `CanServe`, `Capabilities` and `HasCapability` are gone.
- `IAiProvider.Ai` (`AiProfile`) is required; its `DefaultLimits` (`AiModelLimits`: `Sees`, `Hears`, `Reads`,
  `MaxOutput`, `Sampling` as `AiSampling`, `CallsTools`, `Constrains`, `Dimension`, `MaxBatch`, `Sizes`) is the one
  statement of what a model can take and give.
- `AiLimits.Of(provider, model)` is the one answer point (today the profile default; AI3c puts the catalog snapshot
  in front of it). `AiCapabilities.Of(provider, model)` derives the names: verb interfaces, `IChatStream` to
  `Streaming`, `IToolCalls` with `CallsTools` to `Tools`, `INativeSchema` with `Constrains` to `JsonSchema`,
  `Sees`/`Hears`/`Reads` to `Vision`/`AudioIn`/`PdfIn`, `MaxBatch` above 1 to `BatchEmbed`, a model manager to
  `Pull` and `ModelRemove`. `AiCapabilities.Of<TProvider>(profile)` answers for a CLI source that never started.
- GLM is two registered adapters: `GlmAdapter` (chat) and `GlmEmbeddingAdapter : GlmAdapter, IEmbed`. Activation
  elects the second only where the endpoint documents `/embeddings`.

Each adapter's former set, as profile and interfaces:

| Adapter | Interfaces added | `DefaultLimits` |
|---|---|---|
| OpenAI | `IToolCalls`, `INativeSchema` | `Sees`, `Hears`, `Reads`, `CallsTools`, `Constrains`, `MaxBatch` 2048 |
| GLM | `IToolCalls` | `Sees`, `CallsTools`, `MaxBatch` 64 on the mainland endpoint |
| Gemini | `IToolCalls`, `INativeSchema` | `Sees`, `Hears`, `Reads`, `CallsTools`, `Constrains`, `MaxBatch` 100 |
| Anthropic | `IToolCalls`, `INativeSchema` | `Sees`, `Reads`, `CallsTools`, `Constrains` |
| Ollama | `IToolCalls`, `INativeSchema` | `Sees`, `CallsTools`, `Constrains`, `MaxBatch` 1 |
| LM Studio, llama.cpp | `INativeSchema` (on the OW base) | `Constrains` |
| codex, claude, gemini/agy | `INativeSchema`; `IToolCalls` on the CLI base (RA8) | `Sees`, `Reads`, `CallsTools`, `Constrains` |
| ComfyUI, ONNX | none | text defaults |
| In-memory | `IToolCalls`, `INativeSchema` | `Sees`, `Hears`, `Reads`, `CallsTools`, `Constrains`, `Dimension` 384, `MaxBatch` 2048 |

Guarantee: a provider has exactly the names its interfaces and stated limits give; no adapter can claim a verb it
does not implement or implement one it does not claim. The derivation answers with no I/O.

Failure boundary:
- The layer's readers (RA7) and the contributors' source maps (RA6) still use names until AI4.
- `ModelList` is not derived until the catalog exists (AI3c).
- Batch limits are the providers' documented input caps; nothing splits by them until the layer does (Ai§4).

Proof:
- `AiCapabilityProjectionSpec` (new, AI unit, 7): limits from the profile for any model; names from verbs and input
  limits; a guarantee needs interface and limit; `BatchEmbed` needs `MaxBatch` above 1; a manager projects pull and
  remove; the type form equals the instance form; the in-memory provider's names.
- `GlmProviderActivationSpec`: the source and descriptor carry no `JsonMode`; on `api.z.ai` the registered adapter is
  not an `IEmbed`. The conformance base gates its schema and tool cases on `INativeSchema` with `Constrains` and
  `IToolCalls` with `CallsTools`.
- Removed: the ONNX spec that an `IRerank` declaring `Chat` is skipped; the disagreement it tested cannot be written.
- Suites: AI unit 441/441; AI web 29/29; Anthropic 58 (3 live skipped); OpenAI 68 (4 live skipped); Gemini 54 (2 live
  skipped); LlamaCpp 19/19; ProviderActivation 2/2; Data AI 117/117; MCP conformance 180/180; MCP verbs 196/196;
  `Koan.sln` builds with 0 errors; `forge-verify -DockerFree` GREEN 5/5; docs-lint 0 errors.

**Public surface.**
- Removed: `IAiProvider.Capabilities`, `IAiProvider.HasCapability`, `IChat.CanServe`, `IChat.Stream` (now on
  `IChatStream`), `AiCapability.JsonMode`, `AiCapability.ServeGGUF`, `ServeSafeTensors`, `ServeONNX`.
- Added: `IChatStream`, `IToolCalls`, `INativeSchema`, `AiProfile`, `AiModelLimits`, `AiSampling`,
  `Koan.AI.Limits.AiLimits`, `Koan.AI.Limits.AiCapabilities`; `IAiProvider.Ai` is required.
- App-visible:
  - `GET /ai/adapters`, `GET /ai/capabilities`, the endpoint descriptors in `GET /ai/sources` and the facts lose
    `JsonMode` (OpenAI, Gemini, Ollama, LM Studio, llama.cpp, in-memory) and `Serve.GGUF` (Ollama, LM Studio,
    llama.cpp); they lose `ModelList` (OpenAI, Gemini, Anthropic, Ollama, LM Studio, llama.cpp) until AI3c.
  - GLM's source map loses `JsonMode`; its mainland descriptor gains `BatchEmbed`. On `api.z.ai` the `glm` adapter
    is not an `IEmbed`, where `Embed` threw `NotSupportedException` before.
  - A custom adapter declares `AiProfile Ai` and implements `IChatStream` to stream; one that declared no set no
    longer matches every capability.

### AI3c · The model catalog (T3) — Done

**Lead:** Opus session, 2026-12-03, worktree `koan-wt/ai`. Ruling AI3c.

**Explore summary.** Before AI3c every provider had `ListModels` on `IAiProvider`. `GET /ai/models` called it on every
request; nothing kept a list; GLM, ONNX, the CLIs and the in-memory provider returned configured or curated names as
if they were a listing; ONNX carried its dimension as `EmbeddingDim`, a second home for a limit; `ContextWindow` was
never set.

Intent and expression:
- `IAiModelCatalog : IAiProvider` takes `ListModels`. OpenAI, Gemini, Anthropic, Ollama, ComfyUI and the
  OpenAI-compatible base (LM Studio, llama.cpp) implement it. GLM, ONNX, the CLIs and the in-memory provider do not:
  they state `AiProfile.DefaultModels` (`AiVerb` to name), and the layer catalogs those.
- `AiModelCatalog` (T3): one per source on `BoundedMemo` (capacity 1, 15-minute expiry); `Read` lists once however
  many callers ask; `Refresh(seen)` lists once for every caller that saw the same snapshot, and a caller that saw an
  older one reads the newer without listing; `Last` is the snapshot with no I/O. `AiModelSnapshot` carries the models
  and `Authoritative`, which is true exactly when the list came from `IAiModelCatalog`.
- `AiModelDescriptor.Limits` (`AiModelLimits`, null when not stated) replaces `EmbeddingDim`; `ContextWindow` goes.
- `AiLimits.Of(provider, model)` answers from the last snapshot's entry, else the profile's default limits; the
  derived names follow.
- The by-source lookup (`AiModelCatalog.For`) is internal; `Koan.AI.Web` sees it, and AI4 deletes it for the slot.

Guarantee: one list call per source per expiry however many readers; limits never cause I/O; an unlisted provider
is never reported as complete.

Failure boundary:
- The catalog is read on first use (`GET /ai/models`, a refresh), not at Validate, until AI4 (RA9); until then limit
  questions answer from the profile.
- A failed list is not kept: the next reader lists again.
- Nothing refuses an unknown model before a call yet (the Model mandate lands with election in AI4).

Proof:
- `AiModelCatalogSpec` (new, AI unit, 5): concurrent reads share one call and the snapshot is authoritative; a
  snapshot is served until it expires; refreshes about the same snapshot list once and an older one lists none; an
  unlisted provider is catalogued from its defaults, not authoritatively; limits answer from the entry, else the
  profile, and the derived names follow.
- The conformance base reads every adapter's catalog and checks `Authoritative` against `IAiModelCatalog`;
  `GlmProviderActivationSpec` checks GLM's default models and that it is not a catalog.
- Suites: AI unit 446/446; AI web 29/29; Anthropic 58 (3 live skipped); OpenAI 68 (4 live skipped); Gemini 54 (2 live
  skipped); LlamaCpp 19/19; ProviderActivation 2/2; Data AI 117/117; MCP conformance 180/180; MCP verbs 196/196;
  `Koan.sln` builds with 0 errors; `forge-verify -DockerFree` GREEN 5/5; docs-lint 0 errors.

**Public surface.**
- Added: `IAiModelCatalog`, `AiVerb`, `AiProfile.DefaultModels`, `AiModelDescriptor.Limits`, `Koan.AI.Catalog`:
  `AiModelCatalog` (`Read`, `Refresh`, `Last`, `Expiry`), `AiModelSnapshot`.
- Removed: `IAiProvider.ListModels` (now on `IAiModelCatalog`), `AiModelDescriptor.EmbeddingDim` and `ContextWindow`,
  `CliAdapterBase.GetCuratedModels`.
- App-visible:
  - `GET /ai/models` entries lose `embeddingDim` and `contextWindow` and gain `limits`; a provider's list is kept for
    15 minutes instead of being fetched on every request.
  - GLM's entries are its default chat and (mainland) embedding models; the vision model is no longer listed. ONNX
    and CLI entries lose `family`.
  - A custom provider that lists models implements `IAiModelCatalog`; one that does not states `DefaultModels`.

### AI4 · Activation and election — Done

**Lead:** Opus session, 2026-12-03, worktree `koan-wt/ai`. Two workers (sonnet): the cloud and CLI connectors
(OpenAI, GLM, codex, Anthropic, claude, Gemini, gemini CLI) and the local connectors (Ollama, ComfyUI, ONNX, LM Studio,
llama.cpp). The lead wrote the layer and read both diffs.

**Explore summary.** Before AI4, each of eleven contributors activated its adapter in its own way: it read its
options, applied its own gate (`AllowCliInProduction || Transport == "cli"`), probed or did not, hand-listed its
source's capability map, and published a source definition and an endpoint descriptor. Core compiled the
contributions into an `AiProviderPlan`, and `AiProviderPlanInitializer` ran them. Election lived in
`AiProvenancePublisher`, after the fact. `AiSourceHealthMonitor` probed members on a timer, and
`AiSourcesHealthContributor` reported them. Discovery adapters carried a second probe beside the adapter's
readiness. The catalog was found through `AiModelCatalog.For` and read on first use.

Intent and expression:
- An adapter's `AiProfile` (Ai§2) is declared data: `Transport` (`Local`, `Subscription`, `Cloud`), `Priority`,
  `Gate` (a `KoanMagic`), `Route` (address, path or executable; `auto` to discover), `Node` (core's
  `AdapterProfile`: timeout, credential, HTTP), `DefaultLimits`, `DefaultModels`.
- A connector module registers each adapter once: `services.AddAiProvider(sp => new XAdapter(...))`.
- `AiSourceComposition` is the layer's one compose step (T10), at AI module start:
  - it gates each source by its profile, with consent forced when configuration names it;
  - it checks the credential, resolves the route (a Zen Garden intent through core discovery, `auto` through
    discovery), and asks a subscription CLI whether it is installed and signed in, with no model call;
  - it elects per verb (Ai§7): configuration (`Koan:Providers:Ai.<Verb>`, else `Koan:Providers:Ai`), else a
    usable subscription CLI, else `Priority`;
  - it declares node `ai:<id>` with the adapter as owner, `Required` when elected (R33, Q1c);
  - it attaches `AiSourceSlot` (adapter, catalog, gate verdict, elected verbs);
  - it derives the source definition and endpoint descriptor from the profile (RA6);
  - it records `ai.elected.<verb>` and `ai.elected.judge` facts, each with its reason (`configured`,
    `test-double`, `signed-in-cli`, `priority`, `chat-fallback`).
- The node's validate step reads the catalog (RA9). An authoritative catalog without the default model leaves the
  node degraded but serving.
- Discovery and reach are one probe (R19, R32): each discovery adapter calls the adapter's static probe
  (`OpenAiCompatibleAdapterBase.Ask`, `OllamaAdapter.Ask`, `ComfyUiAdapter.Ask`). ONNX's probe checks its files, and
  the CLI base's probe runs `CliReadinessProbe`.
- The OpenAI-compatible base takes its client from its node (`node.Http`, R35) and waits for the node on first use.
  Ollama and ComfyUI read the node's route. The cloud adapters keep their module-built clients until AI6, AI8 and AI9.
- Health comes from the graph (R22, R28): the timer monitor and its contributor are gone.

Lead decisions (for the consultant at merge point 1):
- `Priority` sits on `AiProfile` as an election input: a spec amendment to Ai§2.
- Configuration naming a source is gate consent; `Transport=cli` no longer exists.
- A configured source that is unusable stays elected; its node is required and reports unhealthy. An unknown
  configured source, or one without the verb, still fails startup with a corrective naming the sources that do.
- The in-memory test double, when registered, is elected as configuration is (reason `test-double`), so a test on a
  machine with a signed-in CLI stays on it.
- A source election did not choose gets a node with no owner and a step that says why, so it shows as inactive and
  is not retried.
- `Koan:Ai:<Vendor>:Endpoints` with more than one entry throws: one source has one route; more servers are more
  sources under `Koan:Ai:Sources`.
- First-use waiting on the node lives in the OpenAI-compatible base and in Ollama and ComfyUI for now; it moves to
  the layer seam with the gate in AI5.
- The LM Studio unit spec (recording handler) is deleted: the node's client takes no handler. The shared base is
  proven over sockets by the llama.cpp wire specs; LM Studio gets its own wire specs in AI8a.

Guarantee: one activation path for every source; one probe per source for reach and discovery; election in one
place, explained in facts; an elected source counts for readiness and an unelected one does not.

Failure boundary:
- Routing still matches on capability names and source pins (RA7, deferred below).
- Member health types remain on `AiSourceDefinition` with no writer (RA11).
- Ollama and ComfyUI take an `HttpClient` handed in already bound to an address as their route (RA12).
- A missing model is reported as degraded and not provisioned (RA14).

Proof:
- `AiElectionSpec` (new, 5): nothing configured, a signed-in CLI beats a higher-priority cloud source and its node
  is required; a CLI that is not signed in loses on priority; configuration wins; an unknown source and a source
  without the verb fail startup with correctives.
- `AiSourceCompositionSpec` (new, 5): an explicit endpoint becomes one source with one member and a node; a Zen Garden
  intent is resolved by core discovery unchanged; an unresolved intent fails startup with no source; an existing
  source is reused; a catalog without the default model leaves the node degraded but serving.
- `AiModelCatalogSpec` and `AiCapabilityProjectionSpec` read limits through `AiSourceSlot` on a real node.
- LlamaCpp: conformance with the node, plus two discovery-is-reach specs (a live server and a dead port agree through
  the node and through discovery; the dead port's node throws `NodeNotReadyException`).
- `Koan.Core.Probe.Tests` loses the ComfyUI, llama.cpp, LM Studio and Ollama rows (Q1d).
- Suites: AI unit 431/431; AI web 29/29; Anthropic 58 (3 live skipped); OpenAI 68 (4 live
  skipped); Gemini 54 (2 live skipped); LlamaCpp 20/20; ProviderActivation 2/2; Data AI 117/117; MCP conformance
  180/180; MCP verbs 196/196; `Koan.Core.Probe.Tests` 16/16; `Koan.sln` builds with 0 errors; `forge-verify
  -DockerFree` GREEN 5/5; docs-lint 0 errors.

**Size.** 129 files (2,548 lines added, 5,225 removed) against the card's estimate of about 35. The estimate counted
the contributors and the layer; it left out what moved with them:
- Source, 75 files: the layer (30 in `Koan.AI`, one in `Koan.AI.Web`) and 44 across the eleven connectors. Each
  connector lost its contributor and changed its module, its adapter (the profile), its options and constants (the
  `Transport` option), and its discovery adapter (the shared probe). Ollama's model manager also changed, and ONNX
  gained `OnnxEmbeddingAdapter.Models.cs` for lazy loading.
- Tests, 43 files: every test stub that builds an `AiProfile` must state the now-required `Transport`, and the
  connector host specs had to drop the `Transport` keys.
- Docs, 11 files: the connector READMEs and TECHNICAL pages, the `Koan.AI` README and TECHNICAL page, the AI
  reference, and this ledger.
The slice could not be cut smaller: ruling Q3 keeps every contributor leaving in one change, with no second
registration path.

**Deleted files (25).**
- Contributors (12): `AnthropicAdapterContributor`, `AnthropicCliAdapterContributor`, `ComfyUiAdapterContributor`,
  `GeminiAdapterContributor`, `GeminiCliAdapterContributor`, `LMStudioAdapterContributor`,
  `LlamaCppAdapterContributor`, `OllamaAdapterContributor`, `OnnxAdapterContributor`, `GlmAdapterContributor`,
  `OpenAiAdapterContributor`, `OpenAiCliAdapterContributor`.
- Layer (9): `OpenAiCompatibleProviderContributor`, `OpenAiCompatibleDiscoveryAdapterBase`, `AiSourceHealthMonitor`,
  `AiSourcesHealthContributor`, `AiProviderPlanInitializer`, and `Koan.AI.Providers` (`AiProviderContributionTarget`,
  `AiProviderPlan`, `AiProviderSources`, `IAiProviderActivator`).
- Specs (5): `LMStudioAdapter.Spec` (see the decisions above), `OllamaAdapterContributor.Spec` (replaced by
  `AiSourceCompositionSpec`), `AiSourceHealthMonitor.Spec`, `AiSourcesHealthContributor.Spec`,
  `AiModuleLifecycle.Spec` (replaced by `AiElectionSpec`).

**Public surface.**
- Added: `AiTransport`, `AiProfile.Transport`/`Priority`/`Gate`/`Route`/`Node`, `AiSourceSlot`,
  `services.AddAiProvider<TProvider>(factory)`, `AiLimits.Of(AiSourceSlot, model)`,
  `AiCapabilities.Of(AiSourceSlot, model)`, `OpenAiCompatibleOptions.Priority`, `OllamaOptions.Priority`.
- Removed: `Koan.AI.Providers` (`IAiProviderActivator`, `AiProviderActivation`, `AiProviderContributionTarget`,
  `AiProviderPlan`, `AiProviderSources`), every `*AdapterContributor`, `OpenAiCompatibleProviderContributor`,
  `OpenAiCompatibleDiscoveryAdapterBase`, `AiSourceHealthMonitor`, `AiSourcesHealthContributor`,
  `AiOptions.HealthProbeIntervalSeconds`, `AiSourceDefinition.CircuitBreaker`, `AiModelCatalog.For`,
  `AiCapabilities.Of<TProvider>(profile)`, `AiLimits.Of(provider)`, the vendor `Transport` options,
  `OpenAiCompatibleAdapterProfile.GateChatAndEmbedOnReadiness`, `SetDefaultEndpoint` on every adapter.
- App-visible:
  - `Koan:Ai:<Vendor>:Transport` is gone; `Koan:Providers:Ai` names the source.
  - With nothing configured, a signed-in CLI is elected before a cloud key.
  - Facts: `ai.elected.<verb>` for every verb that has a source, each with a reason code.
  - An unkeyed cloud source shows as `Unauthenticated` (was `Unavailable`), with the credential's sources as its hint.
  - A configured but unreachable source no longer fails startup; it is elected and its node reports unhealthy.
  - The `Koan.AI` health contributor is gone; sources report through their nodes.
  - ONNX loads its sessions on first use; its probe reports a missing file at startup instead of throwing.

### AI5 · Usage and gate — Done

**Lead:** Opus session, 2026-12-03, worktree `koan-wt/ai`. One worker (sonnet) moved the facade's 24 receipt pairs
onto the layer's call; the lead wrote the layer and the connector changes and read the diff.

**Explore summary.** Before AI5 the facade built a started and a completed `AiStepReceipt` by hand around each
non-chat call in `Ai.cs` (24 pairs), and `ExecutePrompt`/`ExecuteEmbed` around the pipeline. Plain `Ai.Chat` and
`Ai.Stream` recorded nothing, a failed call recorded nothing, and a provider that reports no usage was counted as
zero. Concurrency lived in two places: the CLI base's `RunGated` semaphore (2, bypassed by every CLI `Stream`) and
Ollama's `_concurrencyLimiter` (`MaxConcurrentRequests`, 3).

Intent and expression:
- `AiProfile` gains `MaxConcurrent` (0 = no limit) and `Usage` (`UsageShape`, which gains `None`).
- `AiProviderGate` (T5): one per source on `AiSourceSlot.Concurrency`, from `MaxConcurrent`; `AiProviderGate.Of`
  finds a provider's gate through the host's graph, else `Open`.
- T4 lives on `AiTraceScope`: `Call` and `CallStream` enter the source's gate, record step.started, time the call,
  and record one receipt. A stream holds its place until it ends or its reader stops, and its receipt carries the last
  chunk's model and usage. `Named(...)` lets the facade say what a call was for.
- Terminals: `AdapterBackedChatClient` (`Chat`, `Stream`), `AdapterBackedEmbeddingGenerator` (`Embed`), and every
  direct adapter call in `Ai.cs`.
- `AiStepReceipt` gains `Failure` (the most specific kind: the AI refinement, else core's; `Cancelled`) and
  `UsageReported` (false for a `Usage = None` source, whose counts stay empty).
- `AiEmbeddingsResponse` gains `TokensIn`; adapters fill it with their rebuilds.
- Connectors: the CLI base loses `RunGated`, its semaphore and the `maxConcurrency` parameter, and the three CLI
  profiles state `MaxConcurrent = 2`. Ollama loses its limiter and states `MaxConcurrent = MaxConcurrentRequests` and
  `Usage = None` (its answers carry no counts the layer reads, Ai I3).

Lead decisions (for the consultant at merge point 1):
- `Kind` is the verb and `Name` is what the call was for: an `Understand<T>` call's receipt is now Name
  `Understand<T>`, Kind `Chat` (was Kind `Understand<T>`). A stream's Kind is `Stream`.
- Steps that are not adapter calls stay as they are: cache hits, the judge escalation composite, playbook steps,
  agent tool steps. The card's "delete the agent's own step recording" is read as the adapter-call receipts; the
  agent records tool steps only, which are not adapter calls.
- Middleware that answers without reaching an adapter records no receipt.

Guarantee: every adapter call the layer makes has exactly one receipt, failed or not; a source never runs more than
`MaxConcurrent` calls, streams included; no adapter keeps a semaphore.

Failure boundary:
- `StreamTranscribe` has no receipt (it yields transcript chunks, not chat chunks) (RA16).
- Embed receipts carry no input tokens until the adapters fill `TokensIn` (RA17).
- The catalog's list call at validate does not pass the gate (it is not an application call).

Proof:
- `AiUsageAndGateSpec` (new, 4): `UsageReported` (a `Usage = None` source says so and its counts are empty; a
  reporting source counts on chat and on the stream); a failed call's receipt carries `Truncated` and the trace ends
  in error; the gate admits `MaxConcurrent = 1` call and a stream holds its place until it ends.
- Receipt assertions in `UniversalProvidersSwitchboardSpec`, `AiTraceAndAssertAiSpec`, `StepPipelineSpec` and
  `AiWorkAndPlaybookSpec` read Name and Kind as above.
- Suites: AI unit 435/435; AI web 29/29; Anthropic 58 (3 live skipped); OpenAI 68 (4 live
  skipped); Gemini 54 (2 live skipped); LlamaCpp 20/20; ProviderActivation 2/2; Data AI 117/117; MCP conformance
  180/180; MCP verbs 196/196; `Koan.sln` builds with 0 errors; `forge-verify -DockerFree` GREEN 5/5; docs-lint 0
  errors.

**Public surface.**
- Added: `AiProfile.MaxConcurrent`, `AiProfile.Usage`, `UsageShape.None`, `Koan.AI.Usage.AiProviderGate`,
  `AiSourceSlot.Concurrency`, `AiStepReceipt.Failure`, `AiStepReceipt.UsageReported`, `AiEmbeddingsResponse.TokensIn`.
- Removed: `CliAdapterBase.RunGated` and its `maxConcurrency` constructor parameter.
- App-visible:
  - `Ai.Chat` and `Ai.Stream` now appear in `Ai.Traced` receipts and SSE traces; failed calls appear with `Failure`.
  - An `Understand<T>` receipt's Kind is `Chat`; its Name stays `Understand<T>`. Judge's Evaluate and Rerank
    receipts keep Name `Judge`.
  - Ollama receipts say `UsageReported = false`.
  - A CLI stream now holds one of the CLI's two places.

### AI6 · Anthropic, the reference cloud adapter — Done

**Lead:** Opus session, 2026-12-03, worktree `koan-wt/ai`. The lead wrote the layer tools, the adapter, the module and
the docs; two workers (sonnet) moved the Anthropic wire specs onto hosts and wrote the AI family's conformance class,
and the lead read both diffs.

**Explore summary.** Before AI6 `AnthropicAdapter` (1,260 lines) built its own `AdapterHttp` (`CreateHttp`), held and
disposed it, serialized a `Dictionary<string, object?>` payload by reflection (`WireJsonOptions`), resolved its own
model, laid vendor options over the payload itself, read media in four helpers (bytes, memory, data URI, URL), read
SSE in its own loop (a malformed event was logged and skipped, a cancelled stream ended quietly, tool calls were
dropped on the stream), threw `InvalidOperationException` for the closed-schema rule, and logged its failures.

Intent and expression:
- T6 `VendorOptionsOverlay` (`Koan.AI.Adapters`): a value replaces, an object merges member by member, null
  removes; `model` and `stream` (and any key an adapter adds) are refused with core's `InvalidRequest` before
  anything is sent.
- T7 `AiMedia` (was `AiAttachmentNormalizer`, renamed and extended): `AiMedia.Of(part)` reads bytes, memory, a
  `data:` URI, base64 on an image or PDF part, or an http(s) link passed through, and sniffs PNG, JPEG, GIF, WebP
  and PDF when the type is missing or generic; `AiMediaItem` carries kind, MIME type, bytes or URL, and label.
- Ai§3 Model: `AiModelCatalog.Resolve(provider, verb, requested)`, called by `AdapterBackedChatClient` and
  `AdapterBackedEmbeddingGenerator`: the request's model, else the profile's default for the verb, else none (a
  signed-in CLI answers with its own).
- `AiStreamEvent.Read<T>(provider, JsonTypeInfo<T>)`: the source-generated form of the stream event read.
- Anthropic keeps its row (Ai§2): `v1/messages`, the version header, block types, `cache_control`, `thinking`,
  `output_config`, the closed-schema rule (now core's `InvalidRequest`), the SSE event vocabulary mapped onto
  `AiStreamReader` and `AiStreamAssembler` (tool calls from `input_json_delta`, finish and cumulative usage on the
  final chunk), the sampling-restricted models (also stated as `AiModelLimits.Sampling` on their catalog entries),
  and the finish map. The payload is a `JsonObject`; answers and events are read through the source-generated
  `AnthropicJson` context.
- The node holds the client: the profile declares `Node.Http` (the AI failure profile with `x-api-key`), and the
  adapter speaks through `node.Http`, waiting for the node on first use; `ListModels` runs inside the node's validate
  step, through its client, without waiting.
- `AiAdapterConformanceSpecsBase` became the family class `AiConformance : AdapterConformance`
  (`tests/Suites/AI/Connectors/Shared`); `AnthropicConformance` derives it. A derived class is data only: `Node`,
  `Configure(host, port, credential)`, and `Answer(server, AiCase)`, which maps each scenario (`Chat`, `StreamText`,
  `StreamToolCall`, `ToolCall`, `Typed`, `Refused`, `Truncated`, `Unparseable`, `Models`, `StreamError`) to the
  adapter's native recorded answer; `CredentialEnvironment` names the key variables a spec clears. The Shared folder
  is compiled into the Anthropic, OpenAI and Gemini test projects, which now reference `Koan.Testing`. The in-memory
  test adapter's checks, the base's only user, are kept as a plain unit spec (`InMemoryAiAdapterSpec`, 10).

Lead decisions (for the consultant at merge point 1):
- `anthropic-version` is a per-request header and `AdapterHttp.Send<T>` takes none, so the adapter sends through
  `Send(HttpRequestMessage)` with a source-generated `JsonContent`: still NativeAOT-clean, no core change (RA18).
- The layer resolves a missing model to the default but does not refuse one the catalog lacks: that half of the
  Model mandate waits for its first user (RA21).
- `AiProfile.Framing` is not added: the framing is an argument of the reader call, and nothing reads it from the
  profile.
- Core composes a required credential found in no source as `NotConfigured`; Ai§3 says "unauthenticated", which core
  keeps for a credential the provider refused. `CredentialPresence` asserts core's reason (RA22).
- The adapter drops temperature and top_p itself (thinking, restricted models): the layer's drop with a receipt
  note (Ai§4 `Sampling`) is not built yet (RA19).
- `Inspect` (`IAiSourceInspector`) stays on the adapter, shortened: listing at a candidate endpoint is not a catalog
  operation yet (RA20).

Guarantee: Anthropic holds no client, key, serializer options, model fallback, media reader, overlay or stream loop;
a stream carries what a chat answer carries; a malformed event or an error event fails the stream; a cancelled
stream throws.

Failure boundary:
- RA18 to RA22 below.
- The other adapters still resolve models, read media and overlay options themselves until their rebuilds.

Proof:
- `AnthropicConformance : AiConformance` (9): core's `ProbeContract`, `SecretRedaction`, `HostClock`; `ChatSpec`,
  `StreamParity`, `ToolCallSpec`, `NativeSchemaSpec`, `CatalogSpec`, `CredentialPresence`.
- The Anthropic wire specs run through real hosts (`Support/AnthropicHost.cs`); new cells: vendor `model` and
  `stream` refused with nothing sent; overlay replace and remove; a URL image as `source.type: url`; a streamed tool
  call complete on the final chunk with finish and usage; a malformed event fails with `InvalidResponse`; a cancelled
  stream throws; a direct call with no model is refused; `ListModels` marks the sampling-restricted model. The two
  Anthropic cells in the unit `FrontierAndMediaConnectorsSpec` moved into the connector suite. Dropped: one assertion
  on the adapter's own failure log line (the adapter no longer logs; the kind, native code and no-resend stand).
- The recording clock's deadline threshold in the Anthropic support went from 1 minute to 10 seconds: on a clock
  that completes waits at once, the node's 30 s step timeout fired at once (RA15 seen again).
- `AdapterToolsSpec` (new, unit, 8): overlay replace, merge, remove and refusal; media sniffing, data URI, URL
  passthrough, base64 and text; model resolution.
- Suites: AI unit 441/441; AI web 29/29; Anthropic 79 (3 live skipped); OpenAI 68 (4 live skipped);
  Gemini 54 (2 live skipped); LlamaCpp 20/20; ProviderActivation 2/2; Data AI 117/117; MCP conformance 180/180;
  MCP verbs 196/196; `Koan.sln` builds with 0 errors; `forge-verify -DockerFree` GREEN 5/5; docs-lint 0 errors.

**Public surface.**
- Added: `Koan.AI.Adapters.VendorOptionsOverlay`, `AiMedia.Of`, `AiMedia.Sniff`, `AiMediaItem`, `AiMediaKind`,
  `AiModelCatalog.Resolve`, `AiStreamEvent.Read<T>(string, JsonTypeInfo<T>)`.
- Renamed: `AiAttachmentNormalizer` → `AiMedia`.
- Removed: `AnthropicAdapter.CreateHttp` (internal), the adapter's logger and `IDisposable`.
- App-visible:
  - Anthropic streams now carry tool calls, finish and usage on their final chunk; a malformed event fails the
    stream with `InvalidResponse`; a cancelled stream throws.
  - A vendor option named `model` or `stream` is refused with `InvalidRequest`.
  - An open object in a structured-output schema fails with `AdapterFailureException` (`InvalidRequest`) instead
    of `InvalidOperationException`.
  - The Anthropic adapter writes no log lines of its own.

**Size.** 44 files: 22 source and doc files (the adapter, its wire context, module, constants and docs; five layer
files; the rename's seven users), 21 test files (the Anthropic suite moved onto hosts, the family class, the unit
specs) and this ledger. Above the card's 25 because the card bundles T6, T7, the layer's model resolution and the
conformance base with the adapter, and each suite that constructed the old adapter had to move with it.

### AI7 · CLI sub-layer and claude, the reference CLI adapter — Done

**Lead:** Opus session, 2026-12-03, worktree `koan-wt/ai`. The lead fixed the design (the eight decisions below) in a
brief; one implementer (opus) built the slice; the lead read the diff and ran the proof again.

**Explore summary.** Before AI7 the CLI base (674 lines) held a fake one-chunk `Stream`, a prompt builder, two tool
envelope parsers, JSON extraction and the host-tool bridge text; the runner (145) returned stdout and stderr whole,
unbounded and unredacted; the resolver (430) and readiness probe (196) held every vendor's install paths and auth
files; claude (664), codex and gemini/agy each logged raw process output; claude's options lived inside
`AnthropicOptions`.

Intent and expression (the lead's decisions, carried out):
1. T8 `AiTranscript` (`Koan.AI.Adapters`): a conversation as role-labelled prompt text (`[role]`, `[tool:name]`,
   `[called tool X with {...}]`, `[attachments]`), no tool or schema sections.
2. T9 `AiInstructed` (`Koan.AI.Adapters`): the tool envelope instruction and schema, the host-tool catalog, the
   schema instruction, JSON extraction, and ONE envelope parser (`TryReadToolCalls`) that reads both shapes
   (`arguments` object, or `arguments_json` string with `text`), fenced or after prose. Every CLI adapter uses it.
3. The runner streams: `ICliProcessRunner.Start` returns a `CliProcess` whose `Output` is read as lines and whose
   `Exit` gives the code, the captured stderr (and stdout on failure), each bounded at `Redactor.CaptureLimit` and
   redacted with the values passed to the child before any caller sees them; cancellation, timeout and dispose kill
   the process tree. `Koan.AI.Testing.ScriptedCliRunner` replays a transcript through the same `CliProcess`, so
   bounding and redaction hold in specs.
4. A non-zero exit is core's `AdapterFailureException` (`CliAdapterBase.Failed`): a timeout is `Timeout`, otherwise
   the kind the adapter's map gives the code, native code the exit code, message with the redacted bounded stderr;
   claude also maps its own error vocabulary. No CLI adapter logs.
5. Vendor knowledge left the sub-layer: each adapter's `CliProfile` (`Executable`, `SearchDirectories`, `AuthFiles`,
   `AuthVariables`) carries its install paths and auth indicators; the resolver and probe know no vendor.
6. `CliAdapterBase.Stream` is deleted and the base is `IChat` and `IAdapterProbe` only. claude implements
   `IChatStream` for real (`stream-json` lines through `AiStreamReader` and `AiStreamAssembler`; usage with its cache
   token fields; a structured answer read from `structured_output`, never streamed as raw JSON); its `Chat` reads the
   same run to its end. codex, gemini and agy stream through the layer's single-chunk fallback until AI10. The gate
   holds a claude stream through `AiTraceScope.CallStream` (AI5).
7. `IToolCalls` left the base (Ai§4: the envelope is the CLIs' spelling). Routing does not refuse a tool request to a
   CLI source: the router's tool path is a pin lookup and checks `Chat`.
8. claude's options left `AnthropicOptions`: `AnthropicCliOptions` bound from `Koan:Ai:AnthropicCli` (`Executable`,
   `Model`, `Priority` 32, `TimeoutSeconds` 180, `AllowInProduction`). `Koan:Ai:Anthropic:ApiKey` reaches the child as
   `ANTHROPIC_API_KEY` and is the CLI node's optional credential.

Lead decisions (for the consultant at merge point 1):
- Core's conformance class gives a port; a CLI's route is an executable. `ClaudeCliConformance` maps the port onto the
  executable (the runner connects to the port before it answers), so `ProbeContract` sees Unreachable where nothing
  listens. Honest, but a mapping: a CLI form of the core fixture may be wanted (RA23).
- `ScriptedCliRunner` ships in `Koan.AI.Testing`, beside `InMemoryAiAdapter`, so applications can script a CLI in
  their own specs.
- The new Anthropic CLI section name is `AnthropicCli`, the provider id's spelling; OpenAI's and Gemini's CLI options
  move the same way in AI8b and AI10.

Guarantee: no CLI adapter logs, holds vendor paths in the sub-layer, parses an envelope of its own or fakes a stream;
every process output a caller sees is bounded and redacted; every non-zero exit fails.

Failure boundary:
- codex, gemini and agy stream as one chunk until AI10 (their `IChatStream`).
- RA23 below.

Proof:
- `ClaudeCliConformance : AdapterConformance` (3): `ProbeContract`, `SecretRedaction`, `HostClock`.
- `ClaudeCliStreamSpec`: a recorded `stream-json` transcript through the scripted runner: deltas in order, the final
  chunk with finish, usage (cache tokens included) and model, chat parity; cancellation throws; after a delta an
  error event (`Overloaded`), an `is_error` result (`InvalidRequest`) or a non-zero exit fails the stream and the
  delta stands; a clean exit with no result is `InvalidResponse`; redaction: 20 KB of stderr holding the key comes
  back without it and within the capture limit.
- `ClaudeCliElectionSpec`: with nothing configured a signed-in CLI wins over a present key (`signed-in-cli`); either
  is electable by `Koan:Providers:Ai`; a CLI that fails `--version` loses to the key; a failing CLI run through
  `Ai.Chat` puts the key in no log line or exception.
- `AiTranscriptSpec` (7), `AiInstructedSpec` (10).
- Changed expectation: the multi-turn claude prompt reads `[called tool produce_collection with {}]` (was
  `[requested host action produce_collection({})]`); the specs that silenced the real `claude` use
  `Koan:Ai:AnthropicCli:Executable`.
- Suites: AI unit 465/465; AI web 29/29; Anthropic 95 (3 live skipped); OpenAI 68 (4 live skipped);
  Gemini 54 (2 live skipped); LlamaCpp 20/20; ProviderActivation 2/2; Data AI 117/117; MCP conformance 180/180;
  MCP verbs 196/196; `Koan.sln` builds with 0 errors; `forge-verify -DockerFree` GREEN 5/5; docs-lint 0 errors (the
  lead's own run, matching the implementer's).

**Public surface.**
- Added: `Koan.AI.Adapters.AiTranscript`, `Koan.AI.Adapters.AiInstructed`, `Koan.AI.Cli.CliProfile`,
  `Koan.AI.Cli.CliProcess`, `CliExit`, `ICliProcessRunner.Start`, `Koan.AI.Testing.ScriptedCliRunner`, `CliScript`,
  `AnthropicCliOptions`.
- Removed: `CliAdapterBase.Stream`, its prompt builder, both envelope parsers, its JSON extraction and host-tool
  constants; `ICliProcessRunner.Run`, `CliProcessResult`, `CliReadinessState`, `CliReadinessResult`;
  `CliExecutableResolver.ResolveBundledTool`; the CLI loggers; `AnthropicOptions.CliExecutable`, `CliModel`,
  `CliPriority`, `CliTimeoutSeconds`, `AllowCliInProduction`.
- App-visible:
  - `Koan:Ai:Anthropic:{CliExecutable, CliModel, CliPriority, CliTimeoutSeconds, AllowCliInProduction}` became
    `Koan:Ai:AnthropicCli:{Executable, Model, Priority, TimeoutSeconds, AllowInProduction}`; the old keys are ignored.
  - claude streams token by token; codex and gemini no longer show `Streaming` in their facts, and the three CLI
    sources no longer show `Tools` (tools still work through the envelope).
  - CLI failures are `AdapterFailureException` naming `ai:<id>`; every non-zero exit fails, codex and gemini cases
    that were tolerated included; stderr in a message is bounded and redacted.
  - CLI adapters log nothing; the probe answers Unreachable when `--version` fails and has no fixed 2.5 s wall clock.

**Size.** 39 files plus this ledger: the base, runner, resolver, probe, the three CLI adapters with their modules and
constants, two new layer tools, the claude options, four new spec files and their support, two unit spec files, and
the docs. Lines: base 674 → 192, resolver 430 → 404, probe 196 → 94, claude 664 → 278, codex 782 → 577, gemini 985 →
621; the runner 145 → 317 (it now owns streaming, bounding, redaction and the process-tree kill its callers did).

### AI7b-a · One home for a source: the node, one election record, calls through the node — Done

**Lead:** Opus session, 2026-12-03, worktree `koan-wt/ai`. The consultant's AI4 read gave eleven findings; the lead
split them into a and b, wrote the brief for a, and ruled three questions with the consultant (members survive as
child nodes, in b; required stays compose's; a selection refuses a source that does not serve). One implementer
(opus) built the slice; the lead read the diff and ran the proof again.

**Explore summary.** Before AI7b a source lived in four places: its node and `AiSourceSlot`, `InMemoryAdapterRegistry`
(`IAiAdapterRegistry`), `IAiSourceRegistry`'s `AiSourceDefinition`, and `IAiEndpointCatalog`'s descriptor with a state
frozen at compose. Which source served a verb was answered twice: the slot's `Elected` set, fixed at compose, and the
catalog's pins, rewritten by `POST /ai/sources/select`, which drifted apart. `TryFindAdapter` and `AiTraceScope.Call`
reached an adapter without asking its node, so an unauthenticated or gate-refused source was called. Compose threw
for a configured name it did not know, a source without the verb, an unmet Zen Garden intent and a duplicate id, each
stopping the host in `AiModule.Start`; the registry threw again for the duplicate.

Intent and expression:
1. The node is the source's truth: `AiSourceSlot.All(graph)` is the only list of sources. `InMemoryAdapterRegistry`,
   `IAiAdapterRegistry` and `IAiEndpointCatalog`/`AiEndpointCatalog` are deleted. `AiEndpointDescriptor` is a
   projection made when read, with the node's `NodeStatus`; it lost `State`, `SetupHint` and `Detail`. The slot lost
   `Allowed` and `Elected`.
2. One record per verb: `AiElection` (`Koan.AI.Routing`) holds one `AiElected` per verb (source, reason, why,
   correction). Compose writes it; `Ai.Sources.Select` replaces a verb's record (global: every verb the source
   implements); `Reset` returns to compose's. The resolver, the router, `Ai.Sources.Active`, the provenance roster,
   the web snapshot and `DataAiModule`'s embedding sources read it. Routing is keyed by `AiVerb` and the verb's
   interface; the `"Embedding"` literal and the capability column of `Verbs` are gone.
3. Calls go through the node: `AiTraceScope.Through` awaits `slot.Node.Ready` before any adapter call, the one place;
   a node that does not serve fails the call with its reason and correction, as a failed receipt, and the adapter is
   not called. The slot's concurrency gate is taken there too (`AiProviderGate.Of` is gone).
4. No compose throw: a configured name that is unknown, or a source without the verb, is that verb's verdict
   (`Source` null, reason `refused`, fact `ai.elected.<verb>` Rejected with the correction; a call to the verb fails
   with the same words); an unmet Zen Garden intent is the node's verdict (`MissingDependency`); two adapters with one
   name leave the first's node unavailable saying so, and the second has no node. The duplicate check exists once.
5. A runtime selection is an operator's routing choice (consultant ruling, Ai§7): it replaces the record only, never
   a node's `Required`, and refuses a source whose node does not serve, with that node's reason (409 `unready` on the
   web). The `ai.elected.judge` fact is gone; the spec names no judge election.

Why one commit and not two: the consultant asked for "node and record" then "through the node and no compose throw"
if it split cleanly. It does not: the record's verdict (item 4) is what a call through the node reports for a verb
with no source, and `AiSourceComposition` writes the record, the refusal steps and the verdicts in one pass, so the
two halves share every changed production file and `AiSourceRecordSpec` proves both.

Lead decisions:
- Chat-family configuration names that are not verbs (Understand, Tools, Vision) fold into the Chat record at lower
  precedence; other non-verb keys are ignored until AI7b-b refuses them (finding 7).
- Members still come from `IAiSourceRegistry` for `SelectMember` and composition's route until AI7b-b makes them child
  nodes; a custom-named `Koan:Ai:Sources:x` is honoured by the router but never elected or selected meanwhile.
- `Select` refuses a node still `Pending` (it does not serve yet); test hosts settle their nodes first.

Failure boundary:
- AI7b-b: members as child nodes with a list route, `IAiSourceRegistry`, `AiSourceDefinition`, `IAiSourceControl` and
  `Koan:Ai:Sources`; one probe; the signed-in rule; configuration keys; `IAiSourceInspector` on Anthropic and claude.
- RA15: the OpenAI host specs' `RecordingTimeProvider` threshold moved from 1 min to 10 s (as Anthropic's and
  Gemini's); it moves onto core's `TestClock.AdvanceUntil` after the rebase.
- `AddAiProvider(_ => x)` with `x` typed `IAiProvider` registers a factory that resolves itself and hangs the host;
  the specs register instances. Not changed here.

Proof:
- `AiSourceRecordSpec` (new, 6): a source configured for chat without its credential, and one the gate refuses, fail
  `Ai.Chat` with their node's reason and the adapter is never called; select changes the chat record and where chat
  goes, reset restores it; a global selection replaces every verb the source carries and no other; select B at
  runtime: calls go to B, `Required` and host readiness unchanged; selecting an unavailable source throws with its
  node's reason and leaves the record.
- `AiElectionSpec`: an unknown configured source, and one without the verb, refuse that verb and the host starts with
  the others elected; two adapters claiming one name start the host and the node says why.
- `AiSourceCompositionSpec`: an unresolved Zen Garden intent leaves the node unavailable. `AiRoutingEngineSpec`: chat
  with no composed source fails with the record's reason.
- Suites: build 0 errors; AI unit 458; AI web 29; ProviderActivation 2; Anthropic 95 (3 skipped); OpenAI 68 (4
  skipped); Gemini 54 (2 skipped); Data AI 117; MCP conformance 180; MCP verbs 196; forge-verify GREEN; docs-lint 0
  errors.

**Public surface.**
- Added: `Koan.AI.Routing.AiElection`, `AiElected`, `AiSourceSlot.All`.
- Removed: `IAiAdapterRegistry` (and the `Koan.AI.Contracts.Routing` namespace), `IAiEndpointCatalog`,
  `AiEndpointState`, `AiEndpointDescriptor.State`, `.SetupHint`, `.Detail`, `AiSourceSlot.Allowed`, `.Elected`,
  `AiProviderGate.Of`.
- App-visible:
  - A misconfigured AI choice no longer stops the host: the verb refuses with the correction, in facts and on call.
  - A call to a source whose node does not serve fails with the node's reason instead of reaching the vendor.
  - `Ai.Sources.Select` refuses a source that does not serve, and no longer changes priorities; `/ai/sources/select`
    answers 409 `unready` for it. The `/ai/sources` snapshot carries each source's node `state`, `reason`, `message`,
    `correction` and `activeFor`; `priority`, `setupHint`, `detail` and `version` are gone.
  - The `ai.elected.judge` fact is gone.

**Size.** 68 files plus this ledger: 19 production (four deleted, two new), 11 docs, 38 tests; 1,242 lines added, 2,537
removed.

### AI7b-b1 · The source registry, runtime control and inspector go; nothing configured disappears silently — Done

**Lead:** Opus session, 2026-12-03. One implementer (opus) from the lead's brief; the lead read the diff.

- Deleted: `IAiSourceRegistry`, `AiSourceRegistry`, `IAiSourceRuntimeRegistry`, `AiSourceDefinition`,
  `AiMemberDefinition`, `AiCapabilityConfig`, member health, `IAiSourceControl` with `AiSourceCandidate` and
  `AiSourceInspection`, and `IAiSourceInspector` from all twelve implementers (consultant: one sweep).
  `Koan:Ai:Sources` and `ConfigurationConstants.Sources` go, with no alias.
- Refuse, don't drop, until AI7b-b2:
  - A leftover `Koan:Ai:Sources` child that names a known provider makes that node Misconfigured, and the correction
    names the adapter's `AiProfile.RouteSetting`. One naming no provider is an `ai.sources.refused` fact.
  - An adapter's route problem, such as two placements or more endpoints than one, is `AiProfile.Misconfigured`, and
    compose makes it the node's verdict. Ollama, ComfyUI, LM Studio and llama.cpp no longer throw.
- The router resolves through the slot and the record. `AiRouteResolution` carries `Route` (`AiSourceSlot.Route`, the
  node's route, which b2 makes the first serving child's) where it carried a member.
- Specs:
  - Deleted: runtime lifecycle (4), and member pin, hint, health and disabled (5).
  - Rewritten: the `Inspect` specs, now on the catalog.
  - New: `AiRefusedConfigurationSpec` (leftover source for a known and an unknown provider; Ollama with two endpoints,
    and placed twice).
- App-visible: `Koan:Ai:Sources`, `IAiSourceControl` and `Inspect` are gone. A second server, or two placements,
  starts the host with that node Misconfigured instead of throwing. The provenance key `AiSourceMemberStatus` is now
  `AiSourceStatus`.
- Left: `ProtocolAdapterResolver` still parses `source::member` hints; that goes in b2.
- Proof (policy): build 0 errors. AI unit 453, Anthropic 95, Gemini 54, OpenAI 68, Data AI 117, AI web 29,
  ProviderActivation (lead).
- Size: 89 files, +601 / −2,077.

### AI7b-b2 · Several servers per source: a list route and failover — Done

**Lead:** Opus session, 2026-12-03. One implementer (opus); the lead read the diff.

- `AiProfile.Route` becomes `Routes`. Composition declares `Route` for one route or `Routes` for several, never both.
  A list containing `auto` makes the node Misconfigured.
- Each route of a list is a core route child (`RouteChild`). `AiSourceSlot.Serving()` returns the first child that
  serves, in declared order. If none serves it returns the first, so a call fails with that child's reason.
- `AiTraceScope.Through` awaits the node, then the serving child. The route goes on the request inside the call, after
  `Through` has awaited, so it is never pinned before the node has run.
- Lists: Ollama `Endpoints`, plus LM Studio and llama.cpp `Endpoints` through the OpenAI wire base. Other adapters
  keep one route. The `source::member` hint is gone (six member-reference specs deleted).
- `/ai/sources` lists each source's routes, with each child's state when there are several.
- Fixed in passing: Ollama's and the wire's catalog awaited their own node's `Ready` inside its own run (30 s).
- Gap (core): during the parent's own run a route child shows "cannot serve", because it stands on its pending
  parent. So the validate-tier catalog lists from the first route even when that server is down. The node shows the
  catalog's degradation instead of naming the dead server. Calls after the run fail over correctly. A core read of a
  child's own state is requested from the consultant.
  **Closed by core `38073c6a1`:** a route child's state is its own, so the catalog lists from the first serving server
  and the source names the dead one. The failover spec asserts it, with no AI change.
- Proof (policy): build 0 errors. AI unit 451, AI web 29, LlamaCpp 20, OpenAI 68, Anthropic 95, Gemini 54,
  ProviderActivation 2.
- Size: 46 files.

### AI7b-c · One probe, the signed-in rule, one set of configuration keys — Done

**Lead:** Opus session, 2026-12-03. One implementer (opus); the lead read the diff and made the auth-variable change.

- Finding 5, one probe: compose decides from static facts only. `CliReadinessProbe.Check(executable, profile)` is the
  one owner of "the executable resolves and a sign-in file exists". Compose starts no process; `--version` runs at
  reach through `CliAdapterBase.Check`.
- Finding 6, signed-in: only a CLI's own sign-in files sign it in. `CliProfile.AuthVariables` goes (lead), so
  `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`, `GEMINI_API_KEY` and `GOOGLE_API_KEY` in the process environment are
  credentials, never a sign-in. With a key and a signed-out CLI the keyed cloud source wins, and the fact says why.
- Finding 7, keys: only `Koan:Providers:Ai` and `Koan:Providers:Ai.<Verb>` (an `AiVerb`, case-insensitive). The
  chat-family fold goes. A non-verb name is refused as `ai.elected.<name>` Rejected. Removed keys
  (`Koan:Ai:Provider`, `Koan:Ai:Providers:*`, `Koan:Ai:{Chat,Embed,Ocr}:Source`, `Koan:Providers:Ai:<child>`) are
  refused with the replacing key as correction and elect nothing. `RefuseRemoved` in `AiSourceComposition` is the
  one reader.
- Finding 8: `AddInMemoryAi` writes `Koan:Providers:Ai = inmemory-ai` through chained configuration. Its reason is
  `configured`, with no type check.
- Specs: signed-in and key (Anthropic), no process at compose, verb key case, non-verb refused, chat-family name,
  removed keys (theory), `AddInMemoryAi` through configuration, and a configured source wins over the double.
- Proof (policy): build 0 errors. AI unit 460, Anthropic 97, Gemini 54, OpenAI 68, Data AI 117 (worker).
- Size: 30 files, +526 / −211.

### AI unit's wait · Every AI host waited 8 s on discovery at compose — Done (layer); core part sent

**Lead:** Opus session, 2026-12-03.

- Found: 36 AI unit specs each took 8.3 s, all in host start. Compose checked each source in turn. With `auto`, the
  ComfyUI and LM Studio checks each ran core discovery, which tries `host.docker.internal` and then `localhost`. A
  refused connection takes about 2 s on Windows, so each check took about 4 s. The test host runs as `Test`, which
  the discovery gate allows, so specs probed the real machine (one found a local Ollama).
- Fixed in the layer: compose runs every source's check at once and keeps the providers' order. AI unit went from
  5 m 11 s to 3 m 25 s, 460 passing.
- Sent to the consultant (core): discovery tries its candidates in turn; whether a test host discovers at all.

### AI8a, AI9, AI11 · The first adapter workers (one worktree each) — Done; quota freeze after

**Lead:** Opus session, 2026-12-03. Three opus workers, each in its own worktree (`ai/8a`, `ai/9`, `ai/11` from
`dc18bb953`); the lead read each report and the layer diffs, committed each on its branch and merged into `adapter/ai`.

- AI8a `889ecc364` (52 files: the wire specs moved to a shared folder for AI8b, a new LM Studio suite):
  `OpenAiWireAdapter` with `OpenAiWireDialect` as data; LM Studio and llama.cpp keep a dialect row, options and
  discovery. RA4, RA8, RA10, RA13, RA17 closed for both; RA3 HTTP part closed for the wire. The OpenAI adapter's second
  wire stays for AI8b. Open for AI8b: GLM has no models path but the wire is a catalog; the connector's internal
  `OpenAiWireDialect` clashes by name; OpenAI and GLM per-model dimensions.
- AI9 `ea2954d07` (21 files): Gemini on `Send<T>`, its own codes, R16 `RetryInfo` wait, shared reader and assembler,
  overlay, media; a blocked prompt finishes `Blocked` (app-visible: no longer a thrown InvalidRequest). RA3, RA5,
  RA10, RA17 closed for Gemini.
- AI11 `1f8b26514` (23 files, new Ollama suite): native `api/chat` and `api/embed` through the node; no flat-prompt
  fallback. Layer: a provision step pulls a missing default model through `IAiModelManager` behind core's
  `ProvisioningGate` (RA14), and `AdapterBackedEmbeddingGenerator` splits a batch at `MaxBatch`, the one place the
  layer calls `Embed`. RA4, RA12, RA14, RA17 closed for Ollama.
- Lead at merge: AI9 and AI11 added the same conformance switch twice; one stays (`AiConformance.Refuses`).
- Open questions: Ollama's `MaxBatch = 1` follows the card, but `api/embed` takes a list, so it could be lifted; a
  model pull outlasts the node's 30 s step bound (provision needs its own bound or a background pull with a recheck);
  the probe client is written three times (Ollama, the wire, core discovery); Anthropic still waits on its node itself.
- Core (ruled by the consultant): `19743bb15` discovery probes its candidates at once and decides in priority order;
  `823c42a09` test hosts set core's one discovery switch off (`KoanTestDiscovery.Enabled` opts in). Cherry-picked here.
  AI unit went from 5 m 11 s to 15 s. One unnamed AI unit failure in one run while the workers were building did not
  repeat.
- Quota freeze (consultant): AI8b, AI10, AI12 to AI14 wait for the handoff plan.

### AI13 · ONNX reach and authoritative model resolution — Done

- The explore summary and consultant ruling are in the [AI13 card](tasks/phase-4-ai.md#open-design-questions). Ai§4 now recognizes a complete in-process model listing. ONNX lists its one configured source model with metadata from the loaded embedding session, retaining the configured dimension as a fallback. The embedding receipt records the tokens submitted to ONNX, including special tokens (RA17).
- The node's reach opens the model and vocabulary it will execute. One loader owns the session lifetime, asset corrections and cancellation cleanup. The AI-0049 scorer order, evaluator sharing and WordPiece fallback remain in the connector.
- RA21: the AI call boundary checks the requested model after readiness. The catalog refreshes once on a miss. A confirmed miss is `InvalidRequest`, while listing failures and cancellation retain their meaning. Implicit source defaults still work when their provider uses an unlisted alias. Gemini registers model resource names, and Ollama registers untagged names for listed `:latest` entries. Exact model names beat aliases, and ambiguous aliases refuse.
- The independent ONNX connector suite exercises the real file probe and the facade, including embedding width, usage, and reranking. The TCP fixture stays with network adapters.
- Seen, not done: `DataAiModule.AdapterEmbeddingSpec` reads the profile default width rather than a loaded catalog entry. The loaded dimension is available through `AiLimits.Of`. Carry the consumption decision into AI14 alongside embedding declarations.
- Proof: `dotnet build Koan.sln -m:2 -p:NuGetAudit=false` passed with the existing `AiStreamReader` documentation warning. AI Unit 454/454, ONNX 6/6, Ollama 23/23, LM Studio 24/24, llama.cpp 41/41, Gemini 112 passed plus 2 opt-in skips, OpenAI 84 passed plus 4 opt-in skips, and Anthropic 97 passed plus 3 opt-in skips. This branch was cut before AI8b integration, so the converged OpenAI wire gets the common model-gate check again at integration.


### AI10 · Codex, Gemini CLI and Antigravity

**Explore summary.** The application references a connector, composes it with `AddKoan()` and calls the AI
facade. A subscription source needs its executable and vendor sign-in. Explicit source selection and production
consent use the existing switchboard and typed adapter settings. Claude is the reference adapter. The CLI layer
owns process execution, sandbox and readiness. The AI layer owns transcript, envelope and stream assembly.
The connectors keep their native argument and output formats.

**Implementation.** Codex and Gemini CLI now deliver native text deltas, finish and usage. Antigravity is its
own `agy` source and implements `IChat`, `INativeSchema` and `IImagine`. The layer's stream fallback emits one
text chunk and final metadata. Gemini's two CLI options bind independently at `Koan:Ai:GeminiCli` and
`Koan:Ai:Agy`; the old CLI flags in `GeminiOptions` are gone. AI8b owns the analogous Codex options change.
The shared test fixture covers all four CLIs, replacing `ClaudeExecutable` (RA23). No bridge users were added.

**Rulings and deviations.** A vendor reconnect notice (Codex) or warning severity (Gemini CLI) awaits terminal
status. Other errors fail at the event, and process failure takes precedence over generated files. Failure codes
and messages are redacted. The present `AiProfile` omits `Framing`; each native CLI stream calls the layer reader
with its actual framing. The app-facing changes are the option sections and the new `agy` selection id.
Codex adapter 557 → 343 lines, Gemini CLI 613 → 200 plus 192 for Agy, Claude CLI 261 → 231, CLI base 200 → 223.

**Proof.** AI unit 450 passed. Anthropic 97 passed, 3 live skipped. OpenAI 83 passed, 4 live skipped and one
cloud GLM activation failure. The targeted OpenAI rerun passed all 18 Codex and GLM environment scenarios,
including the failing case. Gemini 111 passed, 2 live skipped. The full solution build
(`dotnet build Koan.sln -m:2`) succeeded with 0 errors and one existing identity documentation warning.

**Consolidation seen.** `GeminiCliAdapter.cs:192` and `AgyCliAdapter.cs:184` repeat poster file preference
and fallback (RA24). `OpenAiCliAdapter.cs:299` checks a named path after scanning the same scoped roots.

**Seen, not done.** `CliReadinessProbe.cs:59` reads a successful version line before publishing its text as a
readiness message. RA16 stays with the transcribing adapter slice; this card changes chat and image CLIs.

### AI8b · OpenAI and GLM onto the shared wire — Done

- Intent and expression: Reference `Sylin.Koan.AI.Connector.OpenAI`, call `AddKoan()`, and then `Ai.Chat(...)` or `Ai.Chat<T>(...)`. Set the source with `Koan:Providers:Ai` when a specific provider is wanted. The default cloud endpoints require the provider key. A custom OpenAI-compatible endpoint may run without a key. Codex CLI setup uses `Koan:Ai:OpenAiCli` and its existing sign-in indicators.
- Guarantee and correction: The provider's type declares the capabilities the route actually serves. GLM has an instructed schema and configured model defaults. Its international route offers chat and tools. An unavailable credential or unsupported capability is explained by AI node readiness and election.
- Coalescence: Follow the LM Studio and llama.cpp pattern. Keep the shared framing, payload, response, failure and catalog read in `Koan.AI/Adapters/OpenAiWire`. The connector supplies provider-specific routes and limits, credentials declared through `CredentialResolver`, and OpenAI-only image and audio verbs. Delete the connector's duplicate wire, dialect and structured-output mode. Preserve the existing `Ai` calls and use one typed options section per transport.
- Exploration: `CLAUDE.md` and ARCH-0151 establish composition and capability shape. The AI spec, AI8 card and handoff place the wire and name its proofs. The workbooks, architecture principles, TOC and README identify the shared tooling and public guidance. `OpenAiWireAdapter` shows the local path, `OpenAiWireAdapterBase` the shared protocol and node client, `GlmAdapter` the catalog boundary, and `OpenAiModule` the connector's composition. The wire, node, retry, credential, options, media and instruction types already exist in the resumed branch. The remaining changes are in those existing sources and wire tests.
- R7 and R15: The source nodes own their credential and HTTP client. GLM startup provenance uses the same credential chain and publishes its source name. The shared wire and OpenAI media use source-generated JSON metadata. Gemini's equivalent vendor-option conversion now uses the AI layer's shared overlay.
- The four adapters use the same wire conformance. OpenAI and GLM inherit the AI family and capability specs. The GLM typed-output oracle moved to the canonical schema instruction approved for T9 and proves one schema block, JSON object mode and the typed result.
- OpenAI and GLM profiles keep their known default embedding dimension for `Koan.Data.AI`. OpenAI also exposes documented dimensions on listed models. GLM uses a configuration-only catalog snapshot and selects its embedding capability from the dialect's endpoint route.
- The shared chat correction names the exact provider `DefaultModel` key, as the existing llama.cpp wire spec requires. The GLM environment-key spec now awaits its node before asserting the serving status and the request's bearer header.
- Proof: `dotnet build Koan.sln -m:2 -p:NuGetAudit=false` passed with the existing `AiStreamReader` doc-comment warning. AI Unit 447/447, OpenAI and GLM 99 passed plus 4 opt-in live skips, LM Studio 24/24, llama.cpp 41/41, Gemini 78 passed plus 2 opt-in live skips, and Data.AI 117/117. The isolated llama.cpp rerun passed after an initial parallel fixture port collision and the missing-model correction above.

**AI8b and AI10 integration.** The integrated CLI uses the OpenAiCli settings section and AI10 stream semantics. The solution built with 12 warnings and zero errors. Seven suites passed 952 tests with nine opt-in live cases skipped. The complete OpenAI/GLM suite passed on the combined revision.

### AI12 · ComfyUI

**Explore summary.** An application references the ComfyUI connector, composes once with `AddKoan()` and calls
`Ai.Imagine` or `Ai.Edit`. The source needs its configured or discovered server and any checkpoint and nodes the
workflow uses. Native Ollama was the closest node-bound HTTP example. ComfyUI keeps workflow templates,
upload, history-state interpretation and image retrieval. Core owns the bound client, HTTP retry and time.
The AI layer owns selection, use-time readiness, media sniffing and the checkpoint catalog.

**Implementation.** Removed the adapter's injected client, endpoint-client cache, local ready wait, duplicate
probe-client pool, raw-body warnings, and byte-signature detector. Workflow prompts, uploads, polling and
downloads use the node's `AdapterHttp`. The fixed-interval `RetrySchedule` runs on the host clock. A job may have
one submitted prompt, many history reads and one successful image read. History reaching a terminal entry
with no image fails immediately. Caller cancellation propagates, and the existing post-submit deadline covers
history and image retrieval. An optional custom workflow may have no checkpoint.

**Rulings and deviations.** R21 is covered by the connector's inherited probe contract. RA21 remains with AI13.
The malformed checkpoint listing no longer claims an empty authoritative catalog. The AI failure translator
now preserves core's `RetrySafe` decision for HTTP calls. Stream classification and native code composition
are held for RA3. ComfyUI adapter 850 → 681 lines, plus 29 lines of JSON metadata. No bridges or aliases added.

**Proof.** ComfyUI 22/22 through the real host and loopback wire; AI unit 451/451, including both retry scopes.
The full solution build (`dotnet build Koan.sln -m:2`) passed with 0 errors and two existing warnings
in Cache and Identity.

**Consolidation seen.** `ComfyUiAdapter.cs:233` shares its probe protocol between discovery and node reach.
The node's already bound client replaces an additional pool. The native workflow override selects a template,
while the generic payload overlay edits JSON fields after the payload exists.

**Seen, not done.** ComfyUI's edit wire continues to use the image and strength. It does not claim a native
mask capability. RA21 and RA3 are outside this adapter's responsibilities.

**RA16 proof.** A public facade test opens transcription and speech on the same one-permit source, releases transcription before its end and verifies both receipts. Whole-only sources retain their nullable result. Solution build, AI Unit 454/454 and OpenAI/GLM 115 passed with four opt-in skips.

### AI6 · RA19 sampling limits — Done

- Layer chat preparation copies options only when an excluded typed sampling field is present; the caller's options and
  unrestricted requests stay unchanged. The completed `AiStepReceipt.Note` names each dropped field on chat and
  stream/fallback. `VendorOptions` keep their explicit override behavior; restrictions caused by thinking/reasoning
  remain with the wire after vendor overlay.
- Anthropic and OpenAI configured default limits reuse their existing model sampling declarations; no second prefix
  table was added.
- Proof: solution build passed (0 errors); AI unit 452/452; Anthropic 98 passed (3 live skipped); OpenAI 116 passed
  (4 live skipped). After the trace-neutral preparation refactor, AI unit 452/452 and both new public loopback wire
  specs passed again.

### RA3 · AI failure declaration convergence — Done

**Commit:** this slice. **Explore:** adapter ownership was the accepted boundary; OpenAI/GLM, Gemini and Ollama already
declared their `FailureMap` and HTTP code readers, while Anthropic's shared vendor classifications had no adapter map.
The AI translator now receives each wire's map and readers for HTTP and stream failures. Anthropic declares its own
codes; Gemini's stream status and retry delay use its DTO and `GeminiFailures`; AI diagnostics retain only the generic
error message and use the wire reader for native codes. `RetrySafe`, bounded/redacted diagnostics and native codes remain.

**Proof:** AI unit and web suites passed; OpenAI, Anthropic, Gemini, Ollama and ComfyUI connector suites passed on the
loopback host, including HTTP failures and stream error cells. Gemini's array-shaped stream error cell verifies an
unmapped reason followed by the mapped `RESOURCE_EXHAUSTED` code, its embedded 429 status and retry delay. Live provider
cases remain opt-in. No core contract change.

**Consolidation seen:** `AiProviderErrorDetail` had provider-specific code, reason and retry-delay parsing beside each
wire's reader; the AI resilience seam now owns generic message extraction only. Stream classification reads the same
bound `HttpProfile` as the request, so its failure map, code reader and retry reader have one declaration.

**Seen, not done:** none.

### P24 · Integrated on the data spine

The clean review checkout built the full solution at `8ea63bc4a` with zero errors and 13 warnings.
All 12 AI and Data.AI test projects ran. They passed 1,047 tests with nine opt-in live tests skipped.
Docker-free Forge passed all 74 cells for InMemory, JSON and SQLite record stores and InMemory
and SqliteVec vector stores. Documentation lint returned zero errors and 2,402 warnings.
AI14 depends on phase 2.

### AI14 · Embedding declarations (R47) — Done

**Commits:** Data/AI `d3e5d7cde`; Core generator `2b6d22cb7` (2026-12-06).

**Changed.**
- `Koan.Data.Abstractions` (`IEntityDeclaration.cs`): added `IEmbeddingIgnoreAttribute : IEntityDeclaration`.
- `Koan.Data.AI`: `EmbeddingAttribute` implements `IEntityTraitAttribute` (`EntityTraitKind.Embedded`, inherited by `EmbedAttribute`); `EmbeddingIgnoreAttribute` implements `IEmbeddingIgnoreAttribute`.
- `Koan.Data.Core` (`EntityDescriptor.cs`): folded `IEmbeddingIgnoreAttribute` into `EntityMemberFlags.EmbeddingIgnored` in `EntityMember.FoldFlags`; deleted `EmbeddingAttributeName`, `EmbeddingIgnoreAttributeName`, `DeclaresByName`, and name-based trait/flag lookups from `EntityDescriptor.Reflect`; defaulted `EntityDescriptor` constructor `traits = EntityTraitKind.None`.
- `Koan.Core.Registry.Generators` (`2b6d22cb7`, Core-only): deleted `embeddingIgnoreAttribute`, `FindPropertyAttribute`, `EntityDescriptorInfo.Traits`, and all R47 trait/flag special-cases from `ResolveEntityDescriptorInfo` and emitted registrations (keeping `embeddingAttribute` only for `EmbeddingRegistry`). Updated `EntityDescriptorSourceGeneratorSpec` and added `DescriptorExplicitEmbedding` to `EntityDescriptorEqualitySpec`.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: 0 errors; `scripts/aot-lint.ps1`: 0 hazards; `Koan.Core.Tests`: **597/597**; `Koan.Tests.Data.Core` (`EntityDescriptor`): **29/29**; `Koan.Data.AI.Tests`: **117/117**; `Koan.Tests.AI.Unit`: **456/456**. Closes R47.
