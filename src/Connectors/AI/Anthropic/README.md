# Sylin.Koan.AI.Connector.Anthropic

Anthropic Claude provider for Koan AI with dual Cloud HTTP (`anthropic`) and local Claude Code
subscription CLI (`anthropic-cli` via `claude`) endpoints: chat, streaming, sandboxed `AiAttachment`
(`Vision` & `PdfIn`), tool calling, prompt caching, and strict JSON Schema (`Ai.Understand<T>`).

The generated [product surface](../../../../docs/reference/product-surface.md) owns support
disposition; this page owns Anthropic setup and limits.

## Install

```powershell
dotnet add package Sylin.Koan.AI.Connector.Anthropic
```

The package reference is the provider declaration. There is no Anthropic-specific registration call:

```csharp
using Koan.AI;
using Koan.Core;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();
using var app = builder.Build();
await app.StartAsync();

Console.WriteLine(await Ai.Chat("Summarize this design document."));
```

## Exact configuration

Set `ANTHROPIC_API_KEY` in the environment, authenticate the local Claude Code CLI (`claude login`),
or configure `Koan:Ai:Anthropic`:

```json
{
  "Koan": {
    "Providers": {
      "Ai": "anthropic-cli",
      "Ai.Understand": "anthropic"
    },
    "Ai": {
      "Anthropic": {
        "ApiKey": "sk-ant-...",
        "BaseUrl": "https://api.anthropic.com",
        "AnthropicVersion": "2023-06-01",
        "DefaultModel": "claude-sonnet-4-5",
        "DefaultMaxTokens": 4096,
        "EnablePromptCaching": true,
        "Priority": 51,
        "CliPriority": 32,
        "Transport": "auto",
        "AllowCliInProduction": false,
        "CliExecutable": "claude",
        "CliModel": null
      }
    }
  }
}
```

### Dual Cloud + CLI endpoints and `Koan:Providers` routing

- **Cloud HTTP (`anthropic`, Priority 51):** activates when `ApiKey` (config or `ANTHROPIC_API_KEY`)
  is present.
- **Local Claude CLI (`anthropic-cli`, Priority 32):** when `Transport` is `"auto"` or `"cli"`
  (outside Production unless `AllowCliInProduction` is `true`), Koan probes `claude` and activates
  `anthropic-cli` when authenticated (`~/.claude/.credentials.json`, `~/.claude.json`, or
  `ANTHROPIC_API_KEY`) for `Chat`, `Streaming`, `Vision`, `PdfIn`, `JsonSchema`, and `Tools`.
- **Sandboxed attachments:** when `AiAttachment` (`Vision` or `PdfIn`) payloads route to
  `anthropic-cli`, `CliAttachmentSandbox` materializes them into an isolated temp directory outside
  the repository and deletes them when the invocation completes.
- **Provider pinning:** pin `"anthropic"` or `"anthropic-cli"` globally via `Koan:Providers:Ai` or
  per verb via `Koan:Providers:Ai.Understand` / `Koan:Providers:Ai.Chat`, or switch live via
  `Ai.Sources.Select(...)` / `POST /ai/sources/select`.

## Runtime contract

- Startup performs zero blocking network calls.
- Endpoint states (`anthropic` and `anthropic-cli`) are published to `IAiEndpointCatalog` for
  `Ai.Sources.All()` and `GET /ai/sources` inspection.
- When neither Cloud credentials nor an authenticated CLI is available, the provider logs inactive
  and leaves routing to other configured providers.
- System messages map to Anthropic's top-level `system` blocks with automatic ephemeral prompt
  caching for blocks of 1024+ characters when `EnablePromptCaching` is enabled.
- Consecutive `"tool"` result messages are coalesced into a single `"user"` turn to satisfy
  Anthropic's alternating-role specification.
- `ResponseSchema` (`Ai.Understand<T>`) uses forced tool calling (`__koan_structured_output`) and
  returns the resulting tool input JSON as `AiChatResponse.Text`.

## Boundaries

The provider does not manufacture API credentials, retry failed requests, or implement
embeddings/media generation endpoints not provided by Anthropic's Messages API.

See [TECHNICAL.md](./TECHNICAL.md) for wire mapping details.
