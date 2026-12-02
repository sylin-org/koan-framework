---
type: REFERENCE
domain: ai
title: "AI capabilities"
audience: [ai-agents, developers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/capabilities/ai.md - Wave 8-14 Ai facade, declarative AI work, AiPlaybook.Step, [AllowClassifiedAi], Cloud/CLI endpoints, and route table
---

# AI capabilities

Koan's AI supports local-first engines (in-process ONNX, Ollama, LM Studio, llama.cpp, ComfyUI),
zero-key local subscription CLIs (`codex`, `claude`, `gemini` / `agy`), and hosted frontier APIs
(OpenAI, Anthropic, Gemini) behind one `Ai` facade and `Koan:Providers` switchboard, with embedding
width derived from the active provider. Pick the capability; the node or leaf carries the
constraints.

- **Semantic & hybrid search** - index entities by meaning (`[Embed]`), query by intent (`Entity.Ai.Search`),
  or pair with `[Searchable]` progressive search (`Entity.Search`, `Entity.Where(...).Search`):
  [semantic-search](ai/semantic-search.md) · [progressive search](data/search.md)
- **Chat, structured extraction, evaluation, agents, playbooks, and media generation** - the `Ai`
  facade (`Ai.Chat`, `Ai.Stream`, `Ai.Embed`, `Ai.Understand<T>`, `Ai.Judge` / `.Verify(against:)`,
  `Ai.Rerank` (in-process on CPU with ONNX), `Ai.ImagineArtifact`), provider-neutral reasoning
  (`ChatOptions.Effort`, `ThinkingBudgetTokens`), `IAiMiddleware` pipeline interception, declarative `IAiWork` types (`AiJudge`, `AiImage<T>`, `AiSpeech<T>`,
  `AiAgent`, `AiPlaybook<TIn, TOut>` with `AiPlaybook.Step(...)` and crash-resumable `AiPlaybook.RunDurable(runId, ...)` backed by `PlaybookRunRecord`),
  sandboxed `AiAttachment`, `Ai.Sources`, and `Koan:Providers:Ai`:
  [AI reference](../reference/ai/index.md)
- **Vision** - read and reason over images:
  [read-an-image](../recipes/read-an-image.md)

Constraints that span steps live on the capability nodes - read them before writing code.

## Standing constraints

- Local engines and authenticated subscription CLIs run without external API keys (CLIs are gated in
  Production unless `AllowCliInProduction = true`); hosted Cloud connectors activate when their API
  key is configured and stay inactive otherwise.
- `Sylin.Koan.Data.AI` owns `[Embed]` / `[Embedding]`, `Entity.Ai`, `PlaybookRunRecord`, and Tier 1
  hybrid search (`EntityHybridSearchProvider`) - no other package brings it in transitively; reference
  it explicitly whenever a save should produce a vector or durable playbook checkpoints should persist in the data store.
- `[Privileged]` / `[Classified]` members are scrubbed from AI prompts, `Understand<T>`, and `[Embed]`
  by default (`KOAN006`, `KOAN012`); opt in explicitly with `[AllowClassifiedAi]`, while `[Secret]`
  (`WirePolicy.WriteOnly`) is forbidden unconditionally.

## Do not, at this level

- Do not hard-code API keys in source or quote per-token pricing as a framework contract.
- Do not mix embedding models between indexing and querying - the constraint lives on the
  semantic-search node and it is absolute.
- Do not commit or execute CLI subprocesses directly from application code when `Ai` and
  `CliAttachmentSandbox` already isolate attachments and transport selection.
