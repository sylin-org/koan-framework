# Sylin.Koan.AI.Connector.ComfyUi — technical contract

## Responsibility

This package owns ComfyUI workflow translation, image upload, and the native history and image protocols.
`Sylin.Koan.Core` owns route discovery, the bound HTTP client, retry policy, and the clock.
`Sylin.Koan.AI` owns provider election, model catalogs, and readiness at use.

Referencing the package contributes one provider id, `comfyui`, to the host's immutable AI provider plan. The `ai:comfyui` node owns the shared HTTP client. The server expects no credential.

## Configuration and election

- Options bind at `Koan:Ai:ComfyUi`.
- `Endpoint` and `ConnectionStrings:ComfyUi` are mutually exclusive; setting both leaves the host starting and the
  `ai:comfyui` node Misconfigured, with a correction naming the two settings.
- When neither is set and discovery is permitted by `AiOptions`, `ComfyUiDiscoveryAdapter` probes port `8188` via `GET /system_stats`.
- The AI layer derives one `comfyui` source (`Priority = options.Priority`, default `55`) from the Imagine and Edit
  interfaces. It reads the installed checkpoint catalog from `GET /object_info/CheckpointLoaderSimple` at validation.
  A malformed listing degrades the node. An empty list of choices is a valid catalog.

## Workflow protocol behavior

- `Imagine` substitutes safe JSON-escaped prompt parameters (`{{PROMPT}}`, `{{NEGATIVE}}`, `{{WIDTH}}`, `{{HEIGHT}}`, `{{STEPS}}`, `{{CFG}}`, `{{SEED}}`, `{{CHECKPOINT}}`) into `Txt2ImgWorkflowJson` (or the built-in `KSampler` workflow), or uploads `Reference` via `POST /upload/image` and runs the img2img workflow.
- `Edit` uploads the source image via `POST /upload/image` (`multipart/form-data` field `image`), substitutes the returned filename and `Strength` (`denoise`) into `Img2ImgWorkflowJson` (or the built-in `LoadImage` + `VAEEncode` + `KSampler` workflow), and executes it.
- Execution submits the rendered workflow once via `POST /prompt`. Upload is also sent once. A missing history
  entry is outstanding, so the adapter polls `GET /history/{prompt_id}` on the host clock at `PollIntervalMs`.
  After submission, `TimeoutSeconds` bounds history polling and downloading the first listed image from
  `GET /view`. Those reads use core's HTTP retry policy within that deadline.
- A completed job without output, malformed success bodies, and empty image downloads give `InvalidResponse`.
  Workflow failures and expired deadlines surface as `AdapterFailureException`, and caller cancellation
  propagates as cancellation.

## Boundaries

Install ComfyUI, its workflow nodes, and the checkpoint on the server. A timeout ends Koan's wait. Job
management remains on the server.

The [connector suite](../../../../tests/Suites/AI/Connectors/Koan.AI.Connector.ComfyUi.Tests) exercises a real
`AddKoan()` host and loopback HTTP server, including probe and catalog conformance, image workflows, and
deadline, cancellation, and retry behavior.
