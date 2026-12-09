ai-cli (CLI subprocess base: CliAdapterBase, CliAttachmentSandbox, CliExecutableResolver, CliProcessRunner, CliReadinessProbe), directory src/Koan.AI/Cli, total .cs lines 1561

| Q | Code | Where | Note |
|---|---|---|---|
| A1 CliAdapterBase | OWN(653) | src/Koan.AI/Cli/CliAdapterBase.cs:15 | Abstract; class lines 15-667; base object; implements IChatAdapter and IDisposable. |
| A1 CliExecutableResolver | OWN(413) | src/Koan.AI/Cli/CliExecutableResolver.cs:18 | Static partial class, lines 18-430; base object; no interfaces. |
| A1 CliReadinessProbe | OWN(171) | src/Koan.AI/Cli/CliReadinessProbe.cs:26 | Sealed class, lines 26-196; base object; no interfaces. |
| A1 CliAttachmentSandbox | OWN(108) | src/Koan.AI/Cli/CliAttachmentSandbox.cs:16 | Sealed class, lines 16-123; base object; implements IDisposable. |
| A1 SystemCliProcessRunner | OWN(109) | src/Koan.AI/Cli/CliProcessRunner.cs:37 | Sealed class, lines 37-145; base object; implements ICliProcessRunner declared in the same directory. |
| A2 | ABSENT | src/Koan.AI/Cli/CliAdapterBase.cs:15 | Root of the hierarchy: base object, overrides nothing. Virtual hooks for derived: Type, ModelManager, CanServe, ListModels, Stream, Dispose(bool). |
| A3 | SHARED(IChatAdapter) | src/Koan.AI/Cli/CliAdapterBase.cs:15 | IChatAdapter : IAiAdapter (src/Koan.AI/Contracts/Adapters/IChatAdapter.cs:8). No I*Repository. |
| A4 | ABSENT | src/Koan.AI/Cli/CliAdapterBase.cs:63 | Capabilities is abstract, so each derived adapter sets it. No Supports*, Describe or flags value in this directory. |
| E1 | N/A | src/Koan.AI/Cli/CliAttachmentSandbox.cs:23 | No store container. Constructor creates a per-call temp directory; no schema step. |
| E2 | N/A | src/Koan.AI/Cli/CliAttachmentSandbox.cs:23 | No indexes. |
| E3 | N/A | src/Koan.AI/Cli/CliAdapterBase.cs:15 | No existing container to validate. |
| E4 | OWN(171) | src/Koan.AI/Cli/CliReadinessProbe.cs:36 | Probe(): resolve executable, check auth files or env vars, optional --version with 2500 ms default. Returns Functional, Unauthenticated or NotInstalled. No base class. |
| E5 | ABSENT | src/Koan.AI/Cli/CliExecutableResolver.cs:23 | No cache or memo. Resolve re-scans PATH and install directories on every call. Static fields are only a regex and a timeout. |
| E6 | OWN(109) | src/Koan.AI/Cli/CliProcessRunner.cs:84 | One OS process per call. No pooling, no retry. Per-instance SemaphoreSlim gate of 2 (CliAdapterBase.cs:52) is in I11. |
| F1 | N/A | src/Koan.AI/Cli/CliAttachmentSandbox.cs:23 | No tenant, EntityContext or partition reads. The per-call temp directory isolates files; it does not scope data. |
| F2 | N/A | src/Koan.AI/Cli/CliAttachmentSandbox.cs:60 | No managed fields, soft delete or classification. Only attachment file name sanitising (lines 60-101). |
| F3 | OWN(248) | src/Koan.AI/Cli/CliAdapterBase.cs:415 | Hand-written System.Text.Json (JsonDocument) envelope parsing. No JsonSerializerOptions, no converters. Koan.Core.Json not referenced. |
| F4 | OWN(8) | src/Koan.AI/Cli/CliProcessRunner.cs:87 | Start failure throws InvalidOperationException (:87). Timeout throws TimeoutException (:142). Non-zero exit is returned as ExitCode (:138). No message matching. |
| F5 | OWN(372) | src/Koan.AI/Cli/CliExecutableResolver.cs:23 | Discovery only: PATH then per-OS install directories (:132-208), codex bundled lookup (:296-373). No options binding, no auto value. |
| F6 | ABSENT | src/Koan.AI/Cli/CliReadinessProbe.cs:118 | No logs or facts in this directory. Version-check exception text is returned as Detail (:120). |
| F7 | OWN(40) | src/Koan.AI/Cli/CliExecutableResolver.cs:165 | Reads PATH (:165), ComSpec (:258) and special folders. Probe reads auth env vars by presence (CliReadinessProbe.cs:154). No IsDevelopment or IsProduction read. |
| I1 chat | OWN(12) | src/Koan.AI/Cli/CliAdapterBase.cs:74 | Gate (:78), sandbox (:81), then abstract ExecuteCli (:82, declared :183). Derived adapter runs the CLI. |
| I1 stream | OWN(16) | src/Koan.AI/Cli/CliAdapterBase.cs:166 | Virtual default: calls Chat and yields one chunk with the full text (:170-180). Derived may override. |
| I1 embeddings | ABSENT | src/Koan.AI/Cli/CliAdapterBase.cs:15 | No embedding operation in this directory. |
| I1 structured output | OWN(14) | src/Koan.AI/Cli/CliAdapterBase.cs:273 | Prompt text only: "Respond ONLY with valid JSON" plus raw schema (:283-284). No native schema mode in base. |
| I1 tool calls | OWN(282) | src/Koan.AI/Cli/CliAdapterBase.cs:288 | Prompt envelope text and two JSON parsers. Host runs the tools between turns per directive (:41-44). See I6. |
| I1 vision or attachments | UNSURE | src/Koan.AI/Cli/CliAdapterBase.cs:255 | Prompt names file, MIME and size only; sandbox path is not written. Whether the CLI can read it depends on derived working directory. Searched this directory only. |
| I1 image generation | ABSENT | src/Koan.AI/Cli/CliAdapterBase.cs:104 | Only input format detection (TryDetectImageFormat). No generation operation. |
| I1 model listing | OWN(4) | src/Koan.AI/Cli/CliAdapterBase.cs:69 | ListModels returns virtual GetCuratedModels (:72), default empty. Derived overrides. No discovery. |
| I2 | MIX | src/Koan.AI/Cli/CliAdapterBase.cs:193 | SHARED(AiAttachmentNormalizer.FromChatRequest) at :80. OWN(79) prompt build (:193-271) and sandbox writes (CliAttachmentSandbox.cs:36-58). Roles become [role] blocks. |
| I3 | ABSENT | src/Koan.AI/Cli/CliAdapterBase.cs:83 | Base sets only AdapterId. FinishReason, TokensIn and TokensOut are never set here; derived ExecuteCli returns them. |
| I4 | OWN(16) | src/Koan.AI/Cli/CliAdapterBase.cs:166 | No transport (no SSE or NDJSON). One delta after the whole CLI run. A Chat failure propagates; no in-stream error event. |
| I5 | MIX | src/Koan.AI/Cli/CliAdapterBase.cs:501 | SHARED(AiShape.StripCodeFences) at :508. OWN(36): ExtractJsonPayload falls back to the stripped text when there are no braces (:521). Truncation or refusal not detected. |
| I6 | OWN(282) | src/Koan.AI/Cli/CliAdapterBase.cs:288 | Outbound text (:288-344), inbound parsers (:400-489, :527-627). Keys differ: "arguments" (:596) versus "arguments_json" (:458). Loop is host-owned per directive (:41-44). |
| I7 | OWN(8) | src/Koan.AI/Cli/CliProcessRunner.cs:87 | Base classifies nothing. Start failure: InvalidOperationException (:87). Timeout: TimeoutException (:142). Non-zero exit returned (:138). Nothing logged here. |
| I8 | OWN(109) | src/Koan.AI/Cli/CliProcessRunner.cs:84 | Process created per call; default runner injected at CliAdapterBase.cs:55. No reuse, no retry. Timeout only if caller passes one (:90-96); tree kill (:105). |
| I9 | OWN(29) | src/Koan.AI/Cli/CliReadinessProbe.cs:143 | Presence only: env vars checked first (:152-159), then files (:161-168). Whitespace-only values ignored (:154). Values never read. |
| I10 | OWN(4) | src/Koan.AI/Cli/CliAdapterBase.cs:72 | Virtual GetCuratedModels, default empty; derived overrides. No discovery, no per-model capability decisions. ModelManager is null (:62). |
| I11 | OWN(125) | src/Koan.AI/Cli/CliAdapterBase.cs:87 | Per-instance SemaphoreSlim (:56) held across the whole Chat including the CLI run (:93-100). Process launch in CliProcessRunner.cs:37-145. stderr read fully (:117), returned unparsed. |
| I12 | ABSENT | src/Koan.AI/Cli/CliAdapterBase.cs:83 | No AiReceipt reference in this directory. Only AdapterId is filled (:83). |

G1 (store-specific spelling, CLI-specific here)
- src/Koan.AI/Cli/CliExecutableResolver.cs:20-21: npm .cmd shim regex that extracts the JS entrypoint.
- src/Koan.AI/Cli/CliExecutableResolver.cs:186: agy/bin install directory.
- src/Koan.AI/Cli/CliExecutableResolver.cs:337-339, :370: openai.chatgpt-* extension packages and windows-*, macos-*, linux-* platform folders.
- src/Koan.AI/Cli/CliExecutableResolver.cs:343: C:\Tools\VSCodeExtensions hard-coded path.
- src/Koan.AI/Cli/CliExecutableResolver.cs:355: WindowsApps OpenAI.Codex_* package lookup.
- src/Koan.AI/Cli/CliExecutableResolver.cs:364: /Applications/Codex.app/Contents/Resources.
- src/Koan.AI/Cli/CliExecutableResolver.cs:300-301: bundled-tool branch that applies only to codex.
- src/Koan.AI/Cli/CliExecutableResolver.cs:202-204: /opt/homebrew/bin and /usr/local/bin.
- src/Koan.AI/Cli/CliReadinessProbe.cs:134-140: per-CLI auth file paths and env var names for claude, codex, gemini.
- src/Koan.AI/Cli/CliReadinessProbe.cs:95: "--version" argument; :28 default 2500 ms.
- src/Koan.AI/Cli/CliProcessRunner.cs:105: process.Kill(entireProcessTree: true).
- src/Koan.AI/Cli/CliAttachmentSandbox.cs:23: temp directory prefix koan-ai-cli-.
- src/Koan.AI/Cli/CliAdapterBase.cs:40-44 and :310: host-tool directive text and the "arguments" tool-call shape.

G2 (generic logic)
- src/Koan.AI/Cli/CliAdapterBase.cs:193-271 BuildPromptText (79 lines): messages, attachment list, tool and schema text joined into one prompt.
- src/Koan.AI/Cli/CliAdapterBase.cs:527-627 TryParseToolCallsEnvelope (101 lines): parses tool_calls, default ids call_n.
- src/Koan.AI/Cli/CliAdapterBase.cs:400-489 TryParseHostToolEnvelope (90 lines): tolerant envelope parser, falls back to raw text.
- src/Koan.AI/Cli/CliAdapterBase.cs:346-398 ExtractMessageContent (53 lines): flattens text, tool-call and tool-result parts.
- src/Koan.AI/Cli/CliAdapterBase.cs:104-164 TryDetectImageFormat (61 lines): magic bytes, then extension.
- src/Koan.AI/Cli/CliAdapterBase.cs:87-102 RunGated (16 lines): semaphore gate.
- src/Koan.AI/Cli/CliAttachmentSandbox.cs:60-101 SanitizeFileName (42 lines): invalid-character replacement and duplicate-name suffix.
- src/Koan.AI/Cli/CliAttachmentSandbox.cs:36-58 Materialize (23 lines): writes non-empty attachments.
- src/Koan.AI/Cli/CliProcessRunner.cs:37-145 SystemCliProcessRunner (109 lines): spawn, stdin, timeout, tree kill.
- src/Koan.AI/Cli/CliExecutableResolver.cs:132-208 GetSearchDirectories (77 lines): PATH plus per-OS directories, de-duplicated.
- src/Koan.AI/Cli/CliExecutableResolver.cs:23-101 Resolve (79 lines): PATH and extension probing per OS.
- src/Koan.AI/Cli/CliExecutableResolver.cs:224-264 ResolveWindowsCmdShim (41 lines): shim to node plus script; falls back to cmd.exe.
- src/Koan.AI/Cli/CliReadinessProbe.cs:36-84 Probe (49 lines): resolution, auth check, version check, state.

G3 (surprises)
- src/Koan.AI/Cli/CliAdapterBase.cs:6: using Koan.Core.Json; no symbol from that namespace is referenced in the file.
- src/Koan.AI/Cli/CliAdapterBase.cs:17 and :40: protected consts HostToolEnvelopeSchemaJson (used at :340) and HostToolBridgeSystemDirective (not used in this directory).
- src/Koan.AI/Cli/CliAdapterBase.cs:255: the prompt lists FileName only; CliSandboxedAttachment.FullPath is not written into the prompt.
- src/Koan.AI/Cli/CliReadinessProbe.cs:139 and :147-149: an unknown tool name gets no auth indicators, so the probe reports it authenticated.
- src/Koan.AI/Cli/CliAdapterBase.cs:166-181: "Stream" is a single-chunk wrapper over Chat, not streaming.
- src/Koan.AI/Cli/CliAdapterBase.cs:400 and :527: two envelope parsers with different argument keys and different id fallbacks (:470 versus :608).
- src/Koan.AI/Cli/CliAttachmentSandbox.cs:118-121: Dispose swallows every exception during cleanup.
- src/Koan.AI/Cli/CliAdapterBase.cs:61: Type defaults to Id.
- Grep of the directory finds no TODO, HACK, AiReceipt or static cache.
