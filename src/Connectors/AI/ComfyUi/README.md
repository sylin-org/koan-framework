# Sylin.Koan.AI.Connector.ComfyUi

ComfyUI provider for Koan AI: local workflow-driven image generation (`Ai.Imagine`) and image editing (`Ai.Edit`) with automatic local/container discovery.

The generated [product surface](../../../../docs/reference/product-surface.md) owns support disposition; this page owns ComfyUI configuration and limits.

## Install

```powershell
dotnet add package Sylin.Koan.AI.Connector.ComfyUi
```

## Meaningful use

Reference the package and start a local ComfyUI instance (port `8188`) or configure an endpoint — `AddKoan()` discovers or connects the `comfyui` source automatically:

```csharp
using Koan.AI;
using Koan.Core;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();
using var app = builder.Build();
await app.StartAsync();

byte[] image = await Ai.Imagine("A sunlit botanical conservatory, architectural photography");
byte[] edited = await Ai.Edit(image, "Add warm golden-hour lighting");
```

## Exact configuration

Use one placement form (`Koan:Ai:ComfyUi:Endpoint` or `ConnectionStrings:ComfyUi`), not both:

```json
{
  "Koan": {
    "Ai": {
      "ComfyUi": {
        "Endpoint": "http://localhost:8188",
        "DefaultCheckpoint": "v1-5-pruned-emaonly.safetensors",
        "DefaultWidth": 1024,
        "DefaultHeight": 1024,
        "DefaultSteps": 20,
        "DefaultGuidance": 7.0,
        "PollIntervalMs": 250,
        "TimeoutSeconds": 180,
        "Priority": 55
      }
    }
  }
}
```

Or via connection string:

```json
{ "ConnectionStrings": { "ComfyUi": "http://localhost:8188" } }
```

When neither is configured, automatic discovery probes port `8188` (`/system_stats`) when `Koan:Ai:AutoDiscoveryEnabled` allows it. If no ComfyUI instance is reachable, the provider remains cleanly `inactive`.

## Workflows and overrides

- Built-in parameterized API workflows support text-to-image (`Imagine`) and image-to-image (`Edit` and `ImagineRequest.Reference`).
- Override defaults via `Koan:Ai:ComfyUi:Txt2ImgWorkflowJson` / `Img2ImgWorkflowJson`, or per request via `VendorOptions["workflow"]` using placeholders `{{PROMPT}}`, `{{NEGATIVE}}`, `{{CHECKPOINT}}`, `{{IMAGE}}`, `{{WIDTH}}`, `{{HEIGHT}}`, `{{STEPS}}`, `{{CFG}}`, `{{SEED}}`, and `{{DENOISE}}`.
- Default `Priority` is `55`, preferring a local GPU ComfyUI instance over cloud image providers (`50`) when both are active.

## Boundaries

- Requires a reachable ComfyUI runtime with the configured checkpoint model installed.
- Koan does not install ComfyUI, download model checkpoints, or manage GPU scheduling.
- Cancellation and workflow errors propagate directly to the caller.

See [TECHNICAL.md](./TECHNICAL.md) for workflow execution and discovery details.
