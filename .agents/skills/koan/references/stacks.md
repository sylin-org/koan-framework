# Runnable counterparts

The compositions themselves live in the [recipe index](https://github.com/sylin-org/koan-framework/blob/main/docs/recipes/index.md) — each recipe states what an outcome gets you, what must already be true, what it costs to operate, and which packages it needs. Read that first; this file exists only to point at the version that runs.

Prefer showing a developer a running shape over describing one. These are compiled applications, so they cannot drift from the framework:

| Outcome | Runs today |
|---|---|
| Store my things and expose them over HTTP · Let an agent use my application | [FirstUse](../../../../samples/FirstUse/README.md) — one Entity becomes persisted data, an HTTP API, and a governed agent tool |
| Run a multi-tenant B2B agentic desk with Canon intake, `[Pii]`, local search, and traced `AiPlaybook` triage | [PulseDesk](../../../../samples/applications/PulseDesk/README.md) — `CanonEntity`, `[Pii]`, ONNX + `SqliteVec`, SSE, MCP, and `SupportTriage` |
| A useful application learning something new without losing what worked | [GardenCoop journey](../../../../samples/journeys/GardenCoop/README.md) |
| Search by meaning | [GardenCoop: Local Discovery](../../../../samples/journeys/GardenCoop/02-LocalDiscovery/README.md) — no Docker, API key, or vector server |
| Isolate cooperative tenants across plots and sensors | [GardenCoop: Multi-Coop](../../../../samples/journeys/GardenCoop/03-MultiCoop/README.md) |
| Schedule harvest orders and durable fulfillment | [GardenCoop: Market Day](../../../../samples/journeys/GardenCoop/04-MarketDay/README.md) |
| Let people upload files and serve them back · Keep customers from seeing each other's data | [SnapVault](../../../../samples/applications/SnapVault/README.md) |
| Turn inconsistent arrivals into one trusted record | [CustomerCanon](../../../../samples/applications/CustomerCanon/README.md) |
| Publishing to a second named source | [DevPortal](../../../../samples/applications/DevPortal/README.md) |
| Exploring the domain before choosing infrastructure | [LocalChecklist](../../../../samples/fundamentals/LocalChecklist/README.md) |
| Relationships across Entity, set, and stream | [TaskGraph](../../../../samples/fundamentals/TaskGraph/README.md) |

Control who can do what, tell another system when something happens, and make repeated reads fast have no single counterpart; compose them from the recipes and the samples above. The [full catalog](../../../../samples/README.md) lists every runnable example.
