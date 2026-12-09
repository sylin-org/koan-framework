codex adapter (OpenAiCliAdapter, OpenAiCliAdapterContributor) | directory src/Connectors/AI/OpenAI | .cs lines in scope 965 (OpenAiCliAdapter.cs 792 + Initialization/OpenAiCliAdapterContributor.cs 173)

Scope: only the two files above were read in full. Base read for signatures: src/Koan.AI/Cli/CliAdapterBase.cs. Shared CLI helpers were checked for assembly and signature only. Sections A, E, F, G, I. UNSURE rows: 0.

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 OpenAiCliAdapter | OWN(777) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:16 | sealed partial; base CliAdapterBase; implements IImagineAdapter, IAiSourceInspector; lines 16-792 |
| A1 OpenAiCliAdapterContributor | OWN(158) | src/Connectors/AI/OpenAI/Initialization/OpenAiCliAdapterContributor.cs:16 | sealed; no base; implements IAiProviderActivator; lines 16-173 |
| A2 repository type | N/A | - | CLI transport has no repository type |
| A2 adapter base | SHARED(CliAdapterBase) | src/Koan.AI/Cli/CliAdapterBase.cs:15 | abstract; supplies Chat, ListModels, RunGated, ProcessRunner, Dispose |
| A2 adapter overrides | OWN(~129) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:48 | overrides Id, Name, Type, Capabilities, GetCuratedModels, Stream; implements ExecuteCli |
| A2 contributor overrides | OWN(89) | src/Connectors/AI/OpenAI/Initialization/OpenAiCliAdapterContributor.cs:18 | no base; implements Activate directly |
| A3 I*Repository | N/A | - | AI surface has no repository interface |
| A3 capability interfaces | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:16 | own: IImagineAdapter (Imagine :91), IAiSourceInspector (Inspect :72); IChatAdapter inherited via base |
| A3 interface assembly | SHARED(Koan.AI.Contracts.Adapters) | src/Koan.AI/Contracts/Adapters/IImagineAdapter.cs:9 | IImagineAdapter, IAiSourceInspector, IChatAdapter all in this namespace |
| A3 provider activator | SHARED(IAiProviderActivator) | src/Koan.AI/Providers/IAiProviderActivator.cs:12 | implemented by OpenAiCliAdapterContributor (Contributor.cs:16) |
| A4 supported capability set | OWN(11) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:23 | Chat, Streaming, Vision, PdfIn, JsonSchema, Tools, Imagine; set by AiCapability names |
| A4 Capabilities property | OWN(1) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:51 | returns SupportedCapabilities; copied again in Inspect (:84) |
| A4 Describe(...) / [Flags] | ABSENT | - | no Describe call or capability [Flags] value in scope |
| A4 contributor capability map | OWN(11) | src/Connectors/AI/OpenAI/Initialization/OpenAiCliAdapterContributor.cs:135 | same seven keys, each Model plus AutoDownload=false; Imagine uses DefaultSentinelModel |
| A4 endpoint transport value | OWN(1) | src/Connectors/AI/OpenAI/Initialization/OpenAiCliAdapterContributor.cs:126 | Transport literal "cli"; BaselinePriority from CliPriority |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 container provisioning | N/A | - | no container; startup activation only (see E4) |
| E2 index creation | N/A | - | no index |
| E3 validation of existing container | N/A | - | no container |
| E4 readiness and health | MIX | src/Connectors/AI/OpenAI/Initialization/OpenAiCliAdapterContributor.cs:62 | SHARED(CliReadinessProbe.Probe); default version timeout 2500 ms (CliReadinessProbe.cs:28); MapState OWN (:108) |
| E5 caches or memos | ABSENT | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:23 | no cache or memo; static set and GeneratedRegex only; base SemaphoreSlim is a gate (CliAdapterBase.cs:46) |
| E6 client lifetime, pooling, retry | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:136 | one CLI process per call via SHARED(ICliProcessRunner.Run); no pooling; no retry; gate default 2 (CliAdapterBase.cs:52) |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 scoping | OWN(4) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:139 | reads UserProfile to find .codex/generated_images; no EntityContext, tenant or partition read in scope |
| F2 managed fields, transforms, soft delete | ABSENT | - | none in scope; attachments go through shared normalizer (see I2) |
| F3 serialization | OWN(~163) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:556 | System.Text.Json JsonDocument per JSONL line; no serializer options; schema written as raw text (:365) |
| F4 failure mapping | OWN(~12) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:175 | InvalidOperationException carrying exit code or detail; matches JSON "type" values only (:578), not message text |
| F5 options, resolution, discovery, auto | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:77 | SHARED(CliExecutableResolver.Resolve) does PATH lookup; transport string compare OWN (Contributor.cs:29); "auto" absent in scope |
| F6 logs, facts, provenance | MIX | src/Connectors/AI/OpenAI/Initialization/OpenAiCliAdapterContributor.cs:96 | SHARED(KoanLog.BootInfo) logs executable, priority, version; OWN LogWarning with detail (:527); no key logged |
| F7 direct environment reads | MIX | src/Connectors/AI/OpenAI/Initialization/OpenAiCliAdapterContributor.cs:41 | SHARED(KoanEnv.Gate.Announce); one OWN direct read at OpenAiCliAdapter.cs:139; no IsDevelopment or IsProduction read |

## I. AI only

| Q | Code | Where | Note |
|---|---|---|---|
| I1 chat | MIX | src/Koan.AI/Cli/CliAdapterBase.cs:74 | SHARED(CliAdapterBase.Chat) wraps RunGated and sandbox; calls OWN ExecuteCli (OpenAiCliAdapter.cs:195) |
| I1 stream | OWN(88) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:215 | override of base virtual Stream; does not call Chat or RunGated |
| I1 embeddings | ABSENT | - | no embedding call in scope |
| I1 structured output | OWN(~7) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:362 | --output-schema with a schema file; see I5 |
| I1 tool calls | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:369 | envelope schema file OWN; parse SHARED(CliAdapterBase.TryParseHostToolEnvelope) at :531 |
| I1 vision and attachments | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:350 | images passed with -i; other files named in prompt text; normalizer SHARED (:222) |
| I1 image generation | OWN(103) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:91 | Imagine runs codex exec with image_generation feature; reads image from sandbox or Codex cache |
| I1 model listing | MIX | src/Koan.AI/Cli/CliAdapterBase.cs:69 | ListModels inherited SHARED; curated list OWN in GetCuratedModels (OpenAiCliAdapter.cs:53) |
| I2 request building | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:400 | OWN BuildPrompt (72 lines): system block, role-labelled turns; ExtractMessageContent SHARED (:411) |
| I2 attachments resolved | SHARED(AiAttachmentNormalizer.FromChatRequest) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:222 | normalizer in src/Koan.AI/AiAttachment.cs:83; sandbox SHARED(CliAttachmentSandbox) (:223) |
| I3 finish reason | OWN(82) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:545 | vocabulary is "stop" and "tool_calls" only (:536, :548) |
| I3 token usage on chat | OWN | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:501 | reads top-level usage input_tokens and output_tokens; absent values stay null |
| I3 token usage on stream | OWN | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:298 | TokensOutInc set only on the fallback path; TokensIn never set in Stream |
| I4 transport | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:233 | SHARED(ICliProcessRunner.Run) reads full stdout (CliProcessRunner.cs:116); lines split after exit, not incremental |
| I4 parsing | OWN(~95) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:576 | TryExtractStreamError, DeltaText and AgentMessageText parse event JSON |
| I4 error event in successful stream | OWN | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:249 | error or turn.failed event throws InvalidOperationException; chunks already yielded stay delivered |
| I5 structured output | OWN | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:362 | native --output-schema file; output not validated in adapter |
| I5 truncated or refused response | OWN | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:518 | no branch; returns raw stdout as text when no agent message; non-zero exit with none throws (:520) |
| I6 tool call mapping | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:531 | OWN schema file write (:369); SHARED TryParseHostToolEnvelope maps tool_calls to AiToolCall |
| I6 tool loop owner | ABSENT | - | one CLI call per Chat or Stream; the adapter runs no tool loop |
| I7 failure exception | OWN(~15) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:528 | non-zero exit with no agent message throws InvalidOperationException with exit code and detail |
| I7 body logged | OWN | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:527 | LogWarning logs detail (stderr, error, or model text); no redaction applied |
| I8 process creation | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:128 | SHARED(CliExecutableResolver.BuildRequest) at src/Koan.AI/Cli/CliExecutableResolver.cs:108; SHARED runner |
| I8 timeout | MIX | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:309 | OWN default 180 s (Constants.cs:32); Imagine floor 180 (:127); runner throws TimeoutException (CliProcessRunner.cs:142) |
| I8 retry | ABSENT | - | no retry in adapter or src/Koan.AI/Cli |
| I9 credential resolution | OWN(~12) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:312 | only options.ApiKey, trimmed; passed to child as OPENAI_API_KEY (:321); config source not in scope |
| I9 empty or whitespace | OWN | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:314 | empty or whitespace yields null overrides; no env var set |
| I9 probe interaction | OWN | src/Connectors/AI/OpenAI/Initialization/OpenAiCliAdapterContributor.cs:69 | ApiKey presence turns an Unauthenticated probe result into Functional; probe checks ~/.codex/auth.json (:64) |
| I10 default model | OWN | src/Connectors/AI/OpenAI/Initialization/OpenAiCliAdapterContributor.cs:90 | CliModel if set, else DefaultSentinelModel |
| I10 catalog | OWN(18) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:53 | single entry from CliModel; empty list when unset |
| I10 discovery | ABSENT | - | no discovery; ListModels inherited returns the curated list (CliAdapterBase.cs:69) |
| I10 per-model decisions | OWN(~17) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:382 | ResolveExplicitCliModel drops sentinel and image model names, incl. dall-e-2 and dall-e-3 literals (:387-391) |
| I11 concurrency gate | SHARED(CliAdapterBase.RunGated) | src/Koan.AI/Cli/CliAdapterBase.cs:87 | used by Chat (base :78) and Imagine (OpenAiCliAdapter.cs:96); Stream bypasses it |
| I11 process launch | SHARED(CliExecutableResolver.BuildRequest) | src/Koan.AI/Cli/CliExecutableResolver.cs:108 | argument vector OWN (OpenAiCliAdapter.cs:101-114, 327-338) |
| I11 stderr handling | OWN | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:171 | stderr used only in error detail (:524) and warning (:527); not read on Stream path |
| I12 AiReceipt fields | ABSENT | - | no AiReceipt reference in scope; type at src/Koan.AI/Tracing/AiReceipt.cs:13 |
| I12 response fields filled | OWN(9) | src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:545 | chat: AdapterId, Model, FinishReason, TokensIn, TokensOut; chunks: Model, AdapterId (:262) |

## G. What is left

G1 store-specific spelling:
- Codex argv: exec, --sandbox read-only, --ephemeral, --json, -c approval_policy: src/Connectors/AI/OpenAI/OpenAiCliAdapter.cs:101-114, 327-338.
- Imagine flags -s workspace-write and features.image_generation=true: OpenAiCliAdapter.cs:108-113.
- JSONL event names thread.started, item.delta, agent_message, item.completed, turn.failed: OpenAiCliAdapter.cs:578-582, 606-607, 636-648, 698.
- Usage field names input_tokens, output_tokens: OpenAiCliAdapter.cs:503, 508.
- Codex image cache path .codex/generated_images: OpenAiCliAdapter.cs:142.
- Schema file names output-schema.json and tool-envelope-schema.json: OpenAiCliAdapter.cs:364, 372.
- Auth file ~/.codex/auth.json in probe: OpenAiCliAdapterContributor.cs:64.
- Image path regex over model prose: OpenAiCliAdapter.cs:18.
- Model literal codex-imagegen fallback: OpenAiCliAdapter.cs:163.
- Child env var OPENAI_API_KEY: OpenAiCliAdapter.cs:321.

G2 generic logic:
- BuildPrompt role-labelled transcript assembly, ~72 lines: OpenAiCliAdapter.cs:400-471.
- Attachment split into image flags and file names, schema file writes, ~30 lines: OpenAiCliAdapter.cs:347-376.
- JSONL line loop repeated in ParseChatResult and ParseJsonlMetadata, ~35 lines each: OpenAiCliAdapter.cs:480-514, 685-715.
- Stream fallback to full parse when no deltas, ~14 lines: OpenAiCliAdapter.cs:287-300.
- Output path containment by prefix check, ~27 lines: OpenAiCliAdapter.cs:741-767.
- Newest image search by write time, ~12 lines: OpenAiCliAdapter.cs:771-782.
- Timeout resolution with default fallback: OpenAiCliAdapter.cs:309-310.
- Activation flow and probe-to-state mapping, ~89 lines: OpenAiCliAdapterContributor.cs:18-106 and :108-113.
- Best-effort recursive directory delete: OpenAiCliAdapter.cs:180-190.
- Environment override builder: OpenAiCliAdapter.cs:312-323.

G3 surprises:
- Stream path does not use RunGated, while Chat and Imagine do: OpenAiCliAdapter.cs:233.
- Imagine recursively deletes the whole Codex thread image directory, outside the sandbox: OpenAiCliAdapter.cs:180-190.
- Imagine runs with workspace-write sandbox; Chat runs read-only: OpenAiCliAdapter.cs:108 versus :333-334.
- Capability list is written twice, in the adapter (:23-33) and the contributor (:135-145), with no shared constant.
- Contributor returns activation without sources when the source already exists: OpenAiCliAdapterContributor.cs:85-88.
- ApiKey presence overrides an Unauthenticated probe to Functional: OpenAiCliAdapterContributor.cs:69-72.
- No TODO, HACK or FIXME markers in either file.
