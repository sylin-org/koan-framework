---
type: REFERENCE
domain: ai
title: "AI capabilities"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-25
framework_version: v1.0.0
validation:
  date_last_tested: 2026-11-25
  status: passed
  scope: docs/capabilities/ai.md - route table verified against active leaf targets
---

# AI capabilities

Koan's AI supports both local-first providers (in-process ONNX, Ollama, LM Studio, llama.cpp, and
ComfyUI) and hosted frontier providers (OpenAI, Anthropic, and Gemini), with embedding width
measured from your first document. Pick the capability; the node or leaf carries the constraints.

- **Semantic search** - index entities by meaning, query by intent:
  [semantic-search](ai/semantic-search.md)
- **Chat and completion** - provider-neutral completion through one client facade:
  [AI reference](../reference/ai/index.md)
- **Vision** - read and reason over images:
  [read-an-image](../recipes/read-an-image.md)

Constraints that span steps live on the capability nodes - read them before writing code.

## Standing constraints

- Local providers run without external API keys; hosted connectors (OpenAI, Anthropic, Gemini)
  activate cleanly when their API key is configured and stay inactive otherwise.
- `Sylin.Koan.Data.AI` owns `[Embedding]` - no other package brings it in transitively; reference
  it explicitly whenever a save should produce a vector.
- Capabilities marked *not assessed* on the product surface carry no guarantees.

## Do not, at this level

- Do not hard-code API keys in source or quote per-token pricing as a framework contract.
- Do not mix embedding models between indexing and querying - the constraint lives on the
  semantic-search node and it is absolute.
