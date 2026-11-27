# Pick an idea. Make it run.

> Koan 1.0 is the stable .NET 10 release train.

Choose the result that sounds fun. Every sample starts as an ordinary .NET application, runs locally,
and keeps the interesting code about the thing being built.

## Feel the magic

### Single-file zero-project quickstart

[Quickstart](quickstart/README.md) runs one standalone [`app.cs`](quickstart/app.cs) with zero project ceremony: one `Entity`, one `EntityController`, and `AddKoan()`.

```powershell
dotnet run samples/quickstart/app.cs
```

### Entity. Controller. Agent.

[FirstUse](FirstUse/README.md) turns one `Approval` model—with a one-line controller and one agent
declaration—into persisted data, an HTTP API, optimistic concurrency (`ETag` / `If-Match`), live SSE updates, and a governed MCP tool. Start here for the smallest complete expression of Koan.

```powershell
dotnet run --project samples/FirstUse
```

### Flagship B2B Agentic Ops Desk

[PulseDesk](applications/PulseDesk/README.md) composes Canon customer intake, `[Pii]` field encryption,
multi-tenant isolation (`acme` / `globex`), local ONNX + `SqliteVec` semantic search, live SSE, declared DuckDB analytics,
MCP Explorer, and traced `AiPlaybook` triage (`SafetyGate` → `OpsInvestigator` → `Understand<DraftReply>` → `Verify`)
behind an interactive Koan Dev Ribbon.

```powershell
dotnet run --project samples/applications/PulseDesk
```

## Watch an idea grow (`GardenCoop`)

[Explore the complete GardenCoop journey](journeys/GardenCoop/README.md) to watch one useful
application learn something new without losing what already worked:

| Chapter | What it adds | Run this |
|---|---|---|
| 01 — Garden Journal | Entity lifecycle, SQLite, Web, and runtime facts | [Garden Journal](journeys/GardenCoop/01-GardenJournal/README.md) |
| 02 — Local Discovery | Local ONNX embeddings and `SqliteVec` semantic search | [Local Discovery](journeys/GardenCoop/02-LocalDiscovery/README.md) |
| 03 — Multi-Coop | Tenant isolation across cooperative plots and sensors | [Multi-Coop](journeys/GardenCoop/03-MultiCoop/README.md) |
| 04 — Market Day | Harvest scheduling, orders, and durable fulfillment | [Market Day](journeys/GardenCoop/04-MarketDay/README.md) |

## Reference applications & focused bites

| I want to… | Run this |
|---|---|
| Upload a photo and watch a durable workflow organize it into a private gallery | [SnapVault](applications/SnapVault/README.md) |
| Turn messy customer arrivals into one trusted customer—or reject them with reasons | [CustomerCanon](applications/CustomerCanon/README.md) |
| Approve articles and publish them to another named data source | [DevPortal](applications/DevPortal/README.md) |
| Save a checklist, complete an item, and reload in a tiny console app | [LocalChecklist](fundamentals/LocalChecklist/README.md) |
| Make relationships readable across one Entity, a set, and a stream | [TaskGraph](fundamentals/TaskGraph/README.md) |

Run any sample from the repository root with the command on its page. On Windows, its `start.bat`
does the same thing from any directory and forwards any application arguments.

These applications target the Koan 1.x train. See [what works today](../docs/reference/what-works.md)
when deciding what to add to your own application.

Want to see Koan inside a standalone product? Explore
[Usagi Picks](https://github.com/lbotinelly/usagipicks), an agent-guided recommendation experience.
