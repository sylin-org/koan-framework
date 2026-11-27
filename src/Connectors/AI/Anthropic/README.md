# Sylin.Koan.AI.Connector.Anthropic

Anthropic Claude provider for Koan AI: chat, streaming, vision, PDF documents, tool calling, prompt caching, and strict JSON Schema (`Ai.Understand<T>`).

The generated [product surface](../../../../docs/reference/product-surface.md) owns support maturity;
this page owns Anthropic setup and limits.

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

Set `ANTHROPIC_API_KEY` in the environment, or configure `Koan:Ai:Anthropic`:

```json
{
  "Koan": {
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

When `Transport` is `"auto"` or `"cli"` (and allowed outside Production or via `AllowCliInProduction`), Koan also probes the local Claude Code CLI (`claude`) and registers `anthropic-cli` (`Priority = 32`) when authenticated (`~/.claude/.credentials.json`, `~/.claude.json`, or `ANTHROPIC_API_KEY`).

## Runtime contract

- Startup performs zero blocking network calls.
- When `ApiKey` (config or `ANTHROPIC_API_KEY`) is present, the provider activates and publishes source `anthropic` (`Priority = 51`).
- When the Claude CLI is installed and authenticated, `anthropic-cli` activates at `CliPriority` (`32`).
- Endpoint states (`anthropic` and `anthropic-cli`) are published to `IAiEndpointCatalog` for `/ai/sources` inspection.
- When absent, the provider logs `inactive (reason=api-key-not-configured)` and leaves routing to other configured providers.
- System messages map to Anthropic's top-level `system` blocks with automatic ephemeral prompt caching for blocks of 1024+ characters when `EnablePromptCaching` is enabled.
- Consecutive `"tool"` result messages are coalesced into a single `"user"` turn to satisfy Anthropic's alternating-role specification.
- `ResponseSchema` (`Ai.Understand<T>`) uses forced tool calling (`__koan_structured_output`) and returns the resulting tool input JSON as `AiChatResponse.Text`.

## Boundaries

The provider does not manufacture API credentials, retry failed requests, or implement embeddings/media generation endpoints not provided by Anthropic's Messages API.

See [TECHNICAL.md](./TECHNICAL.md) for wire mapping details.
