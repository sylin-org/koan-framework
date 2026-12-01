# Pick an idea. Make it run.

> Koan 2.0 is the stable .NET 10 release train.

Choose the result that sounds fun. Every sample starts as an ordinary .NET application, runs locally,
and keeps the interesting code about the thing being built.

## Feel the magic

### Single-file zero-project quickstart

[Quickstart](quickstart/README.md) runs one standalone [`app.cs`](quickstart/app.cs) with zero project ceremony: one `Entity`, one `EntityController`, and `AddKoan()`.

```powershell
dotnet run samples/quickstart/app.cs
```

### Entity. Controller. Agent.

[FirstUse](FirstUse/README.md) turns one `Approval` model—with a one-line controller and one `[Mcp]`
declaration—into persisted data, an HTTP API, optimistic concurrency (`ETag` / `If-Match`), live SSE updates, and a governed MCP tool. Start here for the smallest multi-file expression of Koan.

```powershell
dotnet run --project samples/FirstUse
```

### Adopt a legacy table, then change paradigm

[ParadigmShift](journeys/ParadigmShift/README.md) binds one `Order` Entity to a flat SQLite table another system
owns (`StorageLayout.Columns`, `'Y'`/`'N'` flags, `yyyyMMdd` dates, one-letter status codes), serves it as REST with
`[Pii]` redaction, state transitions, OpenAPI 3.1, a live `watch()` client, Studio, and MCP tools, then cuts over to a
Koan document store while the same requests keep working—without changing a line of the application.

```powershell
dotnet run --project samples/journeys/ParadigmShift
```

### Full-stack Agentic Market Day (`GardenCoop` Ch. 04)

[GardenCoop Market Day](journeys/GardenCoop/04-MarketDay/README.md) runs with zero Docker and zero
required API keys—automatically discovering any signed-in `claude`, `codex`, or `agy` (`gemini`)
CLI alongside in-process `ONNX` (embeddings + System-1 grounding), `SqliteVec`, `DuckDB` analytics,
`Koan.Media`, `AiPlaybook`, `AiImage`, `AiAgent`, and a live `Koan:Providers` switchboard.

```powershell
dotnet run --project samples/journeys/GardenCoop/04-MarketDay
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
| 02 — Local Discovery | Local ONNX `[Embed]` + `[Searchable]` discovery and governed `[Mcp]` tools | [Local Discovery](journeys/GardenCoop/02-LocalDiscovery/README.md) |
| 03 — Multi-Co-op | Tenant isolation (`[CurrentTenant]`) and role-based `[Access]` gates across REST & MCP | [Multi-Co-op](journeys/GardenCoop/03-MultiCoop/README.md) |
| 04 — Market Day | Agentic Market Day studio (`AiPlaybook`, `AiImage`, `AiAgent`), `Koan.Media` poster storage, DuckDB analytics, and live Cloud/CLI/local AI switchboard | [Market Day](journeys/GardenCoop/04-MarketDay/README.md) |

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

These applications target the Koan 2.x train. See [what works today](../docs/reference/what-works.md)
when deciding what to add to your own application.

Want to see Koan inside a standalone product? Explore
[Usagi Picks](https://github.com/lbotinelly/usagipicks), an agent-guided recommendation experience.
