# Sylin.Koan.AI.Connector.ComfyUi — technical contract

## Responsibility

This package owns ComfyUI REST workflow translation, image upload, history polling, and discovery health checks. `Sylin.Koan.Core` owns discovery order; `Sylin.Koan.AI` owns provider-plan compilation and protocol election.

Referencing the package contributes one provider id, `comfyui`, to the host's immutable AI provider plan. `ComfyUiAdapter` is a DI-owned singleton disposed with the host.

## Configuration and election

- Options bind at `Koan:Ai:ComfyUi`.
- `Endpoint` and `ConnectionStrings:ComfyUi` are mutually exclusive; setting both leaves the host starting and the
  `ai:comfyui` node Misconfigured, with a correction naming the two settings.
- When neither is set and discovery is permitted by `AiOptions`, `ComfyUiDiscoveryAdapter` probes port `8188` via `GET /system_stats`.
- The AI layer derives one `comfyui` source (`Priority = options.Priority`, default `55`) advertising `Imagine` and `Edit`. When no endpoint is configured or discovered, the source is not usable and shows as inactive.

## Workflow protocol behavior

- `Imagine` substitutes safe JSON-escaped prompt parameters (`{{PROMPT}}`, `{{NEGATIVE}}`, `{{WIDTH}}`, `{{HEIGHT}}`, `{{STEPS}}`, `{{CFG}}`, `{{SEED}}`, `{{CHECKPOINT}}`) into `Txt2ImgWorkflowJson` (or the built-in `KSampler` workflow), or uploads `Reference` via `POST /upload/image` and runs the img2img workflow.
- `Edit` uploads the source image via `POST /upload/image` (`multipart/form-data` field `image`), substitutes the returned filename and `Strength` (`denoise`) into `Img2ImgWorkflowJson` (or the built-in `LoadImage` + `VAEEncode` + `KSampler` workflow), and executes it.
- Execution posts `{ "prompt": ... }` to `POST /prompt`, polls `GET /history/{prompt_id}` every `PollIntervalMs` up to `TimeoutSeconds`, and downloads the first output image from `GET /view`.

## Boundaries

Koan does not install ComfyUI, download checkpoints or custom nodes, manage VRAM, or retry failed workflows.
