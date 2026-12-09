ai-gemini-cli (Gemini CLI / agy): dir src/Connectors/AI/Gemini, 3104 .cs lines excl. obj; in scope 1144 (src/Connectors/AI/Gemini/GeminiCliAdapter.cs 956, src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs 188)
Base read by signature only: src/Koan.AI/Cli/CliAdapterBase.cs. Sections A, E, F, G, I.

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 GeminiCliAdapter | OWN(956) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:15 | sealed class; base CliAdapterBase; implements IImagineAdapter, IAiSourceInspector |
| A1 GeminiCliAdapterContributor | OWN(188) | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:16 | sealed class; no base; implements IAiProviderActivator |
| A2 GeminiCliAdapter base | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:15 | Base CliAdapterBase (src/Koan.AI/Cli/CliAdapterBase.cs:15). Overrides: Id, Name, Type, Capabilities, GetCuratedModels, Stream |
| A2 contributor base | N/A | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:16 | No base class; no repository or factory type |
| A3 IChatAdapter | SHARED(CliAdapterBase) | src/Koan.AI/Cli/CliAdapterBase.cs:15 | Inherited via base; Chat and Stream surfaces |
| A3 IImagineAdapter | OWN(94) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:87 | Imagine method, lines 87-180 |
| A3 IAiSourceInspector | OWN(14) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:68 | Inspect reports whether executable resolves |
| A3 IAiProviderActivator | OWN(104) | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:18 | Activate, lines 18-121 |
| A4 SupportedCapabilities | OWN(11) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:19 | Chat, Streaming, Vision, PdfIn, JsonSchema, Tools, Imagine; no Supports* property |
| A4 descriptor and source capabilities | OWN(11) | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:150 | Each capability AiCapabilityConfig; Imagine model is sentinel "default" (line 159); Transport "cli" (line 141) |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 container provisioning | N/A | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:138 | No container; model passed per call with -m or --model |
| E2 index creation | N/A | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:138 | No indexes |
| E3 existing container validation | N/A | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:60 | No container; executable and auth checked at activation (E4) |
| E4 readiness and health | SHARED(CliReadinessProbe.Probe) | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:60 | Probes executable and auth files; agy fallback probe lines 71-75; no health-check base |
| E5 memos and caches | ABSENT | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:90 | No cache in either file; endpoint and source registered per activation |
| E6 client lifetime, retry | SHARED(SystemCliProcessRunner) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:155 | New process per call; no pooling; no retry in adapter |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 scoping | ABSENT | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:346 | No tenant, partition or EntityContext read; only API key env var set on child |
| F2 managed fields, transforms, classification | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:243 | Shared CliAttachmentSandbox and AiAttachmentNormalizer; own attachment text lines 503-508 |
| F3 serialization | OWN(30) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:845 | JsonDocument.Parse per document or line; no serializer options; schema raw text passed as arg (403) |
| F4 failure mapping | OWN(230) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:527 | InvalidOperationException; classifies by JSON status and error fields (635-637, 893-895), not message text |
| F5 options, resolution, discovery, auto | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:325 | Shared CliExecutableResolver.Resolve; own fallback to "agy" (326-330); "auto" has no branch |
| F6 logs, facts, provenance | MIX | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:111 | Shared KoanLog.BootInfo; own LogWarning logs stderr or stdout text (GeminiCliAdapter.cs:539, 574, 621, 687) |
| F7 direct environment reads | SHARED(KoanEnv.Gate.Announce) | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:41 | Gate via KoanMagic; no IsDevelopment, IsProduction or environment read in either file |

## I. AI

| Q | Code | Where | Note |
|---|---|---|---|
| I1 chat | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:182 | Shared CliAdapterBase.Chat (RunGated at CliAdapterBase.cs:78) wraps own ExecuteCli (182-215) |
| I1 stream | OWN(105) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:217 | Overrides base Stream; agy path calls Chat and yields one chunk (224-240) |
| I1 embeddings | ABSENT | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:19 | Not in SupportedCapabilities |
| I1 structured output | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:400 | See I5 |
| I1 tool calls | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:405 | Tool envelope; see I6 |
| I1 vision or attachments | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:242 | Vision and PdfIn declared (lines 24-25); see F2 |
| I1 image generation | OWN(94) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:87 | Writes image into sandbox, reads first matching file (156-166) |
| I1 model listing | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:49 | Own GetCuratedModels(18) returns only CliModel; ListModels shared (CliAdapterBase.cs:69) |
| I2 request building | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:441 | Own BuildPrompt(85); shared ExtractMessageContent, AppendSchemaInstructions, AppendHostToolsCatalog; plain text with role blocks |
| I3 finish reason and usage | OWN(50) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:589 | FinishReason only "stop" or "tool_calls"; usage from stats (567) or usage fields (669-680); stream tokens only on fallback (317) |
| I4 streaming transport | OWN(105) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:258 | Non-agy only; stdout split by newline, parsed own (258-265); output fully buffered before yield (253); error event throws (269-272) |
| I5 structured output | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:402 | agy passes --json-schema; gemini uses prompt text; fence strip shared ExtractJsonPayload (843); truncation or refusal not detected |
| I6 tool calls | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:584 | Envelope parse shared (CliAdapterBase.cs:400); catalog shared; adapter returns tool_calls, host owns loop |
| I7 failure | OWN(40) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:540 | Throws InvalidOperationException; no classification types; body logged at 539, 574, 621, 687 |
| I8 HTTP client or process | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:147 | Shared CliExecutableResolver.BuildRequest and ICliProcessRunner.Run; own timeout (343-344, default 180); no retry |
| I9 credentials | OWN(10) | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:346 | ApiKey trimmed; empty or whitespace means no override (348); only GEMINI_API_KEY set on child (355) |
| I10 models | MIX | src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:105 | Default CliModel or sentinel "default"; no discovery; per-request sentinel and imagen names rejected (GeminiCliAdapter.cs:428-432) |
| I11 concurrency, stderr | MIX | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:92 | Imagine via shared RunGated (CliAdapterBase.cs:87); Stream path not gated (217-321); stderr captured by shared runner, surfaced at 573, 686 |
| I12 AiReceipt telemetry | UNSURE | src/Connectors/AI/Gemini/GeminiCliAdapter.cs:586 | Fills AiChatResponse TokensIn, TokensOut, Model, FinishReason, AdapterId; no AiReceipt reference in either file; receipt mapping in shared code not read |

## G. What is left

G1 store-specific spelling:
- CLI argv for gemini: -p "", --output-format json or stream-json, -m, stdin prompt. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:129-136, 144, 360-374
- agy argv: --sandbox, --disable-slash-commands, --print-timeout Ns, --print=, --model. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:108-125, 383-419
- agy-only flags: --dangerously-skip-permissions and --json-schema. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:113, 402-409
- gemini auto-approval flag --yolo. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:135
- gemini output vocabulary: response, stats.models.*.tokens input, prompt, candidates, output. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:559-565, 778-830
- agy output vocabulary: status ERROR, structured_output, usage input_tokens, output_tokens. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:635-680
- stream-json vocabulary: type message or result, role assistant or model, delta flag. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:907-948
- image file name poster.png and extensions. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:101, 156-162
- generated model labels agy-imagine and gemini-cli-imagine. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:172
- excluded imagen model names. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:430-432
- GEMINI_API_KEY injected into child environment. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:355; src/Connectors/AI/Gemini/Infrastructure/Constants.cs:58
- auth indicator paths ~/.gemini/oauth_creds.json, google_accounts.json, antigravity directories. src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:64, 73
- agy executable name fallback. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:329; src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:71
- oversize prompt spilled to koan-prompt.txt. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:414-416
- Imagine timeout floor 180 and --print-timeout cap 175. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:98, 116

G2 generic logic:
- Two parallel parse paths with the same shape, ~80 and ~112 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:527-607, 609-720
- Cumulative-to-delta stream conversion, ~30 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:274-304
- Stream text extraction across message, result and response shapes, ~40 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:907-948
- Token totalling across models, ~50 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:778-830
- Reverse-line JSON scan for agy output, ~18 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:722-740
- Failure detail choice, stderr then stdout, ~35 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:742-776
- Prompt assembly by role with system block and turns, ~85 lines; base BuildPromptText (CliAdapterBase.cs:193) overlaps in purpose, not compared. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:441-525
- Stream fallback to full parse when nothing yielded, ~15 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:306-320
- Oversize prompt spill to sandbox file, ~7 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:411-417
- Model selection and sentinel filtering, ~17 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:423-439
- Image file discovery: preferred name, then newest by extension, ~7 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:156-162
- Attachment list text in prompt, ~6 lines. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:503-508
- Activation: primary probe then agy fallback probe, ~22 lines. src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:60-81
- Source and descriptor building, ~83 lines; CLI-generic shape, sibling contributors not read. src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:105-187
- Capability config map, ~11 lines. src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:150-160

G3 surprises:
- agy Stream does not stream: the full Chat result is yielded as one chunk. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:224-240
- Non-agy Stream calls ProcessRunner directly, not the runner parameter of ExecuteCli, and has no RunGated. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:253 vs 182-215
- Transport "auto" has no branch; only "cloud" and "cli" are compared. src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:29, 40
- 180-second timeout floor applies only to Imagine. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:98
- --yolo and --dangerously-skip-permissions skip tool approval prompts. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:113, 135
- A stream error event throws after earlier chunks were already yielded. src/Connectors/AI/Gemini/GeminiCliAdapter.cs:269-272
- Probe counts GOOGLE_API_KEY as auth; adapter injects only GEMINI_API_KEY. src/Connectors/AI/Gemini/Initialization/GeminiCliAdapterContributor.cs:65; src/Connectors/AI/Gemini/GeminiCliAdapter.cs:355
- No TODO, HACK, FIXME or XXX in either file (grep).

UNSURE rows: 1 (I12).
