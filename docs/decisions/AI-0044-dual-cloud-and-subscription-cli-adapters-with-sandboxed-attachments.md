---
id: AI-0044
slug: dual-cloud-and-subscription-cli-adapters-with-sandboxed-attachments
domain: AI
status: Accepted
date: 2026-11-27
title: Dual Cloud HTTP and sandboxed subscription CLI AI adapters with zero-token discovery and host-tool bridging
amends:
  - AI-0015
related:
  - AI-0019
  - AI-0041
  - AI-0043
  - ARCH-0122
  - ARCH-0127
  - ARCH-0148
---

# AI-0044: Dual Cloud HTTP and sandboxed subscription CLI AI adapters with zero-token discovery and host-tool bridging

## Context

Developers and self-hosted deployments frequently have active developer subscriptions and authenticated local AI CLIs (`codex`, `claude`, `gemini`, or bundled IDE CLIs such as Antigravity `agy`) before they provision separate pay-as-you-go API keys for every environment. Conversely, production deployments typically use direct Cloud HTTP endpoints with API keys.

Running local CLI binaries naively from an application host introduces three hazards:

1. **Repository contamination.** Running a coding CLI in the application's working directory exposes local source files or writes temporary artifacts into the workspace.
2. **Startup token burn and Windows shim fragility.** Probing CLI health by sending a test prompt wastes tokens and latency, and invoking npm `.cmd`/`.bat` shims directly fails or hangs without resolving the underlying executable or bundled IDE resources.
3. **Disconnected host tools.** A CLI subprocess cannot natively invoke the Koan host's in-process `[Mcp]` / `[Tools<...>]` entity actions unless tool calls cross a structured turn boundary.

**The business sentence:** every frontier AI connector works through either an API key over HTTP or your local authenticated CLI subscription, safely sandboxed and inspectable at `/ai/sources`.

## Decision

1. **Expose dual Cloud HTTP and subscription CLI adapters per frontier connector.** Each frontier AI connector (`OpenAI`, `Anthropic`, `Gemini`) registers both its Cloud HTTP adapter and a local subscription CLI adapter built on `Koan.AI.Cli.CliAdapterBase`:
   - `OpenAI` connector: `openai` (HTTP) and `openai-cli` (`OpenAiCliAdapter` via `codex`, including `IImagineAdapter` support).
   - `Anthropic` connector: `anthropic` (HTTP) and `anthropic-cli` (`AnthropicCliAdapter` via `claude`).
   - `Gemini` connector: `gemini` (HTTP) and `gemini-cli` (`GeminiCliAdapter` via `gemini` or `agy`, including `IImagineAdapter` support on `codex` and `agy`/`gemini`).
2. **Discover and probe CLIs with zero tokens spent at startup.**
   - `CliExecutableResolver` locates executables across `PATH`, standard platform install directories, Windows `.exe`/`.cmd`/`.bat` and npm JS entrypoints (`node.exe` + script), and bundled IDE/desktop paths (such as `Codex.app` and Antigravity `agy` resources).
   - `CliReadinessProbe` reports `CliReadinessState` (`Functional`, `Unauthenticated`, or `NotInstalled`) by checking executable resolution, `--version` output, and local credential file / environment variable presence — never issuing an inference call during startup.
3. **Isolate subprocess execution and `AiAttachment` inputs in `CliAttachmentSandbox`.** Every `CliAdapterBase.Chat` (and `Imagine`) invocation runs under a bounded concurrency gate (`SemaphoreSlim`) inside a fresh per-invocation temporary `CliAttachmentSandbox` directory (`koan-ai-cli-<guid>`). `AiAttachment` inputs (`Vision`, `PdfIn`) are materialized with sanitized filenames inside the sandbox and deleted recursively on dispose, ensuring CLI subprocesses never execute inside the caller's source repository.
4. **Bridge host-managed tools via a structured JSON envelope.** When an agent supplies `Tools`, `CliAdapterBase` injects `HostToolBridgeSystemDirective` and constrains output with `HostToolEnvelopeSchemaJson` (`{"tool_calls": [{"name", "arguments_json"}], "text": "..."}`), disabling native CLI tool blocks so the Koan host executes governed `[Tools<...>]` / `[Mcp]` actions in-process between turns.
5. **Surface live endpoint state and runtime switching at `/ai/sources` and `Ai.Sources`.** `IAiEndpointCatalog` tracks discovered Cloud, CLI, and Local endpoints and their capabilities; `GET /ai/sources` (`AiController.Sources` in `Koan.AI.Web`) reports the live snapshot, and `Ai.Sources` (`AiSourceSelector`) allows runtime inspection and selection.

## What this amends

- **AI-0015:** extends source registration, inspection (`IAiSourceInspector`), and runtime selection with `IAiEndpointCatalog`, subscription CLI adapter candidates, `/ai/sources`, and `Ai.Sources`.

## Consequences

- **Positive:** Applications gain zero-API-key local and developer ergonomics using `codex`, `claude`, `gemini`, or `agy` while keeping the exact same `Ai.*`, `AiAgent`, `AiJudge`, and `IImagineAdapter` contracts as Cloud HTTP adapters.
- **Positive:** `CliAttachmentSandbox` prevents workspace side-effects and guarantees cleanup of temporary vision/PDF files.
- **Negative / Trade-offs:** CLI subprocess turns incur process-spawn latency compared to persistent HTTP pools and rely on bounded per-adapter concurrency (`maxConcurrency = 2` by default).

## Coalescence

- **Owner:** `Koan.AI` (`CliAdapterBase`, `CliExecutableResolver`, `CliReadinessProbe`, `CliAttachmentSandbox`, `AiSourceSelector`, `AiEndpointCatalog`), `Koan.AI.Web` (`AiController.Sources`), and `Koan.AI.Connector.{OpenAI,Anthropic,Gemini}` (`OpenAiCliAdapter`, `AnthropicCliAdapter`, `GeminiCliAdapter`).
