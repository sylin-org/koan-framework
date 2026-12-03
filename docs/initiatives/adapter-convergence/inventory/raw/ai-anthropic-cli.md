Adapter: anthropic-cli (Claude subscription CLI). Directory: src/Connectors/AI/Anthropic. Scope: AnthropicCliAdapter.cs (670 lines) + Initialization/AnthropicCliAdapterContributor.cs (172 lines) = 842 lines. Sections A, E, F, G, I.

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 AnthropicCliAdapter | OWN(670) | src/Connectors/AI/Anthropic/AnthropicCliAdapter.cs:15 | sealed class; base CliAdapterBase; implements IAiSourceInspector. Nested PreparedInvocation record is 6 lines. |
| A1 AnthropicCliAdapterContributor | OWN(172) | src/Connectors/AI/Anthropic/Initialization/AnthropicCliAdapterContributor.cs:16 | sealed class; no base; implements IAiProviderActivator (src/Koan.AI/Providers/IAiProviderActivator.cs:12). |
| A2 adapter base and overrides | MIX | AnthropicCliAdapter.cs:15 | Base SHARED(CliAdapterBase) (src/Koan.AI/Cli/CliAdapterBase.cs:15). Overrides own: Id, Name, Type, Capabilities, GetCuratedModels, Stream. Chat, ListModels, Dispose inherited. |
| A2 contributor | OWN(172) | contributor:16 | No base class; the activator is the factory for the adapter and its source. |
| A3 IChatAdapter | SHARED(CliAdapterBase.Chat) | CliAdapterBase.cs:74 | Inherited through base. Chat is not overridden; the adapter implements ExecuteCli (adapter:84). |
| A3 IAiSourceInspector | OWN(18) | AnthropicCliAdapter.cs:65 | Inspect() checks CLI resolution only; does not run the readiness probe. |
| A3 IAiProviderActivator | OWN(172) | contributor:16 | Activate() is the whole contributor; see section F and E4. |
| A3 IDisposable | SHARED(CliAdapterBase.Dispose) | CliAdapterBase.cs:657 | Adapter owns no disposable state of its own. |
| A4 capability set | OWN(8) | AnthropicCliAdapter.cs:17-26 | Chat, Streaming, Vision, PdfIn, JsonSchema, Tools. No Supports* property, no Describe(...), no [Flags]. |
| A4 model capabilities | OWN(8) | contributor:135-144 | Each capability config: Model = CliModel or "default", AutoDownload = false. Same set for every model. |
| A4 endpoint descriptor | OWN(8) | contributor:122-132 | Transport "cli", ProviderFamily anthropic, state from probe, BaselinePriority = CliPriority option. |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 container provisioning | N/A | n/a | No container; the CLI is an executable, not a store. |
| E2 index creation | N/A | n/a | Not applicable. |
| E3 existing-container validation | N/A | n/a | Not applicable. |
| E4 readiness probe | SHARED(CliReadinessProbe.Probe) | contributor:60-66 | Probe runs once at activation, with auth paths and ANTHROPIC_API_KEY. No health-check type in scope. |
| E5 caches or memos | ABSENT | adapter:217-220 | Adapter holds no cache; resolves the executable on every call. Shared resolver internals not inspected. |
| E6 process lifetime, timeout, retry | SHARED(SystemCliProcessRunner.Run) | src/Koan.AI/Cli/CliProcessRunner.cs:41 | One process per call. Timeout 180 s by default (adapter:222-223; Constants.cs:31). No retry in these files. Cancel kills process tree (CliProcessRunner.cs:105). |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 ambient context and scoping | N/A | adapter:95, adapter:112 | No tenant, partition or EntityContext. Per-call sandbox directory is passed as working directory. |
| F2 managed fields, soft delete, classification | N/A | n/a | Not applicable to a chat adapter. |
| F3 serialization | OWN(~60) | adapter:537, adapter:368-662 | System.Text.Json JsonDocument with default options; no converters; schema sent as raw JSON text (adapter:277). |
| F4 failure mapping | OWN(~30) | adapter:140, adapter:381, adapter:426 | Non-zero exit, error results and stream errors become InvalidOperationException. Timeout passes through as TimeoutException from the runner. No message-text matching. |
| F5 options, resolution, discovery, auto | MIX | contributor:24, adapter:70, contributor:29-40, contributor:62 | Options via IOptionsMonitor. Executable via SHARED(CliExecutableResolver.Resolve). Transport "auto" is the default; only "cloud" and "cli" are compared. |
| F6 logs and provenance | MIX | adapter:380, adapter:425, contributor:96-99 | Warn logs stderr or raw stdout on failure. Boot log holds executable, priority, version, no credentials. Logging via SHARED(KoanLog). |
| F7 direct environment reads | SHARED(KoanEnv.Gate) | contributor:41-45 | No Environment or IsDevelopment reads in these two files. Gate via KoanMagic (src/Koan.Core/KoanEnvGate.cs:52). |

## I. AI

| Q | Code | Where | Note |
|---|---|---|---|
| I1 chat | MIX | CliAdapterBase.cs:74; adapter:84 | Entry SHARED(CliAdapterBase.Chat); execution OWN(ExecuteCli, ~20). |
| I1 stream | OWN(112) | adapter:104-215 | Overrides base Stream; base Stream would call Chat. |
| I1 embeddings | ABSENT | n/a | Not in capability set; no member. |
| I1 structured output | OWN(~15) | adapter:272-283 | Passes --json-schema. |
| I1 tool calls | MIX | adapter:339-341, adapter:430 | Catalog and envelope text SHARED(CliAdapterBase.AppendHostToolsCatalog); parse SHARED(CliAdapterBase.TryParseHostToolEnvelope). |
| I1 vision and PDF attachments | MIX | adapter:111-112, adapter:344-347 | Normalizer and sandbox SHARED(AiAttachmentNormalizer, CliAttachmentSandbox). Files named as @file in prompt. |
| I1 image generation | ABSENT | n/a | Not offered. |
| I1 model listing | MIX | CliAdapterBase.cs:69; adapter:46-63 | ListModels SHARED; returns OWN curated list: zero or one model from CliModel. |
| I2 request building | OWN(67) | adapter:300-366 | System messages joined; tool turns labelled tool:name; other turns labelled [role]; single user turn passed bare. |
| I2 system prompt | OWN(~5) | adapter:259-263 | Passed as --system-prompt argument, not stdin. Prompt body goes to stdin (adapter:96). |
| I2 attachments | SHARED(AiAttachmentNormalizer.FromChatRequest) | adapter:111 | Sandbox copies files; adapter only lists names. |
| I3 finish reasons | OWN(~4) | adapter:435, adapter:447 | Returns "stop" or "tool_calls" only. Stream chunks carry no finish reason. |
| I3 token usage, chat | OWN(~15) | adapter:494-511 | Input = input + cache_creation + cache_read; output = output_tokens. |
| I3 token usage, stream | OWN(~3) | adapter:211 | Only fallback chunk sets TokensOutInc; delta chunks carry no usage. |
| I4 streaming transport | MIX | adapter:122, adapter:127-198 | Process fully buffered by SHARED runner; stdout split on newline and parsed as JSON lines by OWN code. Chunks emitted after exit. |
| I4 error event in stream | OWN(~4) | adapter:138-141 | Throws InvalidOperationException mid-enumeration. |
| I5 structured output | OWN(~25) | adapter:474-481, adapter:645-651 | Native --json-schema; prefers structured_output. Truncated or refused output is not detected; text returned as is. |
| I6 tool calls | MIX | adapter:430-441 | Envelope mapping SHARED; host runs the loop between turns (directive text, CliAdapterBase.cs:40). |
| I7 failure | OWN(~30) | adapter:375-381, adapter:422-427 | Non-zero exit or error result becomes InvalidOperationException. Classification by exit code and JSON type. Body logged at Warning. |
| I8 process | SHARED(SystemCliProcessRunner) | CliAdapterBase.cs:53; CliProcessRunner.cs:41 | Default runner injected by base constructor. No HTTP client. No retry. |
| I9 credentials | OWN(~12) | adapter:225-236; contributor:64-72 | Options ApiKey, trimmed, passed as ANTHROPIC_API_KEY to child; empty or whitespace skipped. Env var read only by shared probe. |
| I10 models | OWN(~12) | contributor:90-92; adapter:288-298 | Default CliModel else sentinel "default"; request "default", "anthropic-cli" or empty uses CliModel or no --model. No discovery. |
| I11 concurrency gate | SHARED(CliAdapterBase.RunGated) | CliAdapterBase.cs:87; CliAdapterBase.cs:52 | Chat uses gate, max 2 by default. Stream calls ProcessRunner.Run directly (adapter:122), bypassing the gate. |
| I11 process launch and stderr | SHARED(CliExecutableResolver.BuildRequest) | adapter:92-98; CliProcessRunner.cs:117-128 | Stderr read to end and returned with exit code; used only on failure paths. |
| I12 AiReceipt fields | UNSURE | adapter:145-152, adapter:208-211 | Adapter sets AdapterId, Model, TokensIn, TokensOut, Text, FinishReason on responses. Searched src/Koan.AI for AiReceipt (Tracing/AiReceipt.cs, AiTraceScope.cs); did not trace the mapping. |

## G. What is left

- G1 Store-specific spelling: CLI flags -p, --safe-mode, --strict-mcp-config, --no-chrome, --tools, --no-session-persistence, --output-format (adapter:240-251).
- G1 --verbose, --system-prompt, --model, --json-schema argument names (adapter:255-283).
- G1 JSON field names: structured_output, result, usage, input_tokens, cache_creation_input_tokens, cache_read_input_tokens, output_tokens, modelUsage, is_error (adapter:474-511, 558-580).
- G1 Stream event names: stream_event, content_block_delta, assistant, result, error (adapter:582-662).
- G1 Env var ANTHROPIC_API_KEY (adapter:234; contributor:65; Constants.cs:14).
- G1 Auth paths ~/.claude/.credentials.json and ~/.claude.json (contributor:64).
- G1 Attachment reference syntax "Attachments: @name" (adapter:346-347).
- G1 Role labels [role] and tool:name (adapter:322, adapter:359).
- G1 Endpoint cli://claude, member anthropic-cli::local, policy Fallback (Constants.cs:110-113).
- G1 Default executable "claude" and install hint text (Constants.cs:29, 115).
- G2 Stream line parse, delta de-duplication and fallback yield (adapter:104-215, ~110 lines).
- G2 ParseChatResult decision tree: exit, error, text choice, envelope (adapter:368-453, ~85 lines).
- G2 Result element fallback chain: structured, result, assistant text, usage, model (adapter:455-531, ~75 lines).
- G2 Prompt assembly and turn formatting (adapter:300-366, ~65 lines).
- G2 Invocation argument assembly (adapter:238-286, ~50 lines).
- G2 Text extractors for stream delta, assistant, final result (adapter:582-662, ~80 lines).
- G2 Error-result detection for both JSON shapes (adapter:558-580, ~23 lines).
- G2 JSON document and line parse helpers (adapter:533-556, ~24 lines).
- G2 Environment override and timeout resolution (adapter:217-236, ~20 lines).
- G2 Contributor activation gating and transport switch (contributor:18-106, ~89 lines).
- G2 Contributor state mapping and descriptor registration (contributor:108-133, ~26 lines).
- G2 Capability and source construction (contributor:135-171, ~37 lines).
- G3 Stream() bypasses RunGated (adapter:122) while Chat() uses it (CliAdapterBase.cs:81-83).
- G3 Stream fallback path yields Text and TokensOutInc only; parsed ToolCalls are dropped (adapter:202-212).
- G3 Contributor writes Healthy and not auto-discovered into the member, regardless of probe result (contributor:164-165).
- G3 Inspect() checks executable resolution only; the readiness probe is not used there (adapter:65-82).
- G3 BuildPrompts is a private static copy; base BuildPromptText (CliAdapterBase.cs:193) is not called from this adapter.
- G3 No TODO, HACK or FIXME in either file.
