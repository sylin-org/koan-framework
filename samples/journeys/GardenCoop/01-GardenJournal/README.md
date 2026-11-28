# GardenCoop 01 — Garden Journal

The first chapter receives sensor readings, binds them to garden beds, keeps one watering reminder active while recent soil humidity is dry, and streams reminder changes live over Server-Sent Events (SSE). SQLite, REST, OpenAPI, admin, development authentication, SSE change streaming, startup facts, and the dashboard arrive through referenced Koan capabilities.

## Foundation Receipt

| Capability | Package Reference | What It Lights Up |
|---|---|---|
| Core & Entity Lifecycle | `Koan.Data.Core` | `Entity`, `IConfiguredEntity`, `[Parent<T>]`, `EntityScope` (`Where`/`Sort`/`Page`), and `Lifecycle.States` |
| Local Relational Store | `Koan.Data.Connector.Sqlite` | Zero-config SQLite persistence |
| HTTP Surface | `Koan.Web` | 4-tier controllers (`EntityReadController<T>`, `EntityWriteController<T>`) and `/_koan/client.mjs` |
| Live Streaming | `Koan.Web.Sse` | `[StreamChanges]` SSE endpoint at `/api/garden/reminders/stream` |
| OpenAPI & Admin | `Koan.Web.OpenApi`, `Koan.Web.Admin` | `/_koan` Studio, `/openapi/v1.json`, `/.well-known/Koan/facts`, `/health/ready` |
| Dev Auth Floor | `Koan.Web.Auth.Connector.Test` | Local test authentication floor |

## Run the meaningful result

From the repository root:

```pwsh
dotnet run --project samples/journeys/GardenCoop/01-GardenJournal -- --urls http://localhost:5091
```

Or on Windows, double-click or run `start.bat` inside `samples/journeys/GardenCoop/01-GardenJournal`.

Open <http://localhost:5091>. A fresh database (`Data Source=.koan/gardencoop-c01.db`) starts with three plots and three readings. Bed 3 is dry, so `Reading`'s `IConfiguredEntity` lifecycle policy creates one active reminder. Post a recovery reading and that reminder becomes acknowledged, pushing an update to `/api/garden/reminders/stream`. No external service or configuration is required.

The same story is inspectable through HTTP (or via [requests.http](requests.http)):

```pwsh
Invoke-RestMethod http://localhost:5091/api/garden/plots
Invoke-RestMethod http://localhost:5091/api/garden/reminders
Invoke-RestMethod http://localhost:5091/.well-known/Koan/facts
```

## Read the application

`Program.cs` is the complete four-line host ending with `await app.RunAsync();`. Entities name members, plots, sensors, readings, and reminders (`[StreamChanges]`, `[Parent<T>]`). `Reading`, `Sensor`, and `Reminder` implement `IConfiguredEntity` (`Configure()`) directly on the domain entities for sensor binding, orphan reading backfill, `EntityScope` queries (`Reading.Where(...).Sort("-SampledAt").Page(...)`), and `Reminder.Lifecycle.States(...)` watering transitions. `Controllers/GardenControllers.cs` declares the 4-tier controllers (`EntityReadController<Member>`, `EntityWriteController<Plot|Sensor|Reminder|Reading>`). `GardenCoopModule` seeds the starter data and reports startup facts. Visit `/_koan` for the Development Studio, `/_koan/client.mjs` for the typed JS client, or `/openapi/v1.json` for the OpenAPI spec.

This chapter also carries Koan's win-x64 NativeAOT configuration. On the pinned .NET 10.0.302 SDK with 10.0.10 runtime packs it publishes to a native executable and serves its reminders endpoint with `/health/ready` green. NativeAOT sits outside the 1.x guarantee; the [NativeAOT guide](../../../../docs/guides/nativeaot-howto.md) carries the recipe and its limits.

[GardenCoop Journey](../README.md) | [Next: Chapter 2 — Local Discovery →](../02-LocalDiscovery/README.md)

---

**Working with a coding agent?** [AGENTS.md](../../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, the evidence an application produces about itself, and the capability map. If you lifted this sample out of the repository, start from the [agent retrieval map](https://github.com/sylin-org/koan-framework/blob/main/llms.txt).
