---
type: RECIPE
recipe: poc-an-idea
title: "Turn an idea into a running application"
domain: core
status: current
last_updated: 2026-11-28
audience: [developers, ai-agents]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-08-23
  status: passed
  scope: cold-executed end-to-end per evals/koan/recipe-runs/poc-an-idea.md (iteration 4) - scaffold, search trio, seeded bridge, ONNX side-load via environment config, ranked semantic search (9/9 evidence), reset-by-rerun proven
gets_you: "A running, seeded application built from an idea described in plain language - entities named as nouns, one flow chosen to feel great, the first slice alive before the coffee cools."
works_if: "You can say who uses it and what it should do. Code can come later; the conversation comes first."
costs: "Nothing beyond the local floor: SQLite, embedded vectors, in-process ONNX. No accounts, no services, everything stays on your machine."
ingredients:
  - "one | the application bundle and a local database | Sylin.Koan.App, Sylin.Koan.Data.Connector.Sqlite"
  - "optional | meaning-based search from day one | Sylin.Koan.Data.AI, Sylin.Koan.Data.Vector.Connector.SqliteVec, Sylin.Koan.AI.Connector.Onnx"
---

# Turn an idea into a running application

This is the first destination: an idea described in sentences becomes an application you can
click. It is also a conversation, not a form. Expect a few turns about nouns and flows before
anything compiles - that is the work.

## Start in business language

Name the actors and objects as they would be said out loud, not as tables:

> "a tool to help our kitchen team track prep work" becomes PrepTask, Recipe, Station, and a
> prep schedule.

If the idea is fuzzy, two questions usually sharpen it: who uses this, and which single flow
must feel great when they do? Everything else can wait.

## Stand up the smallest living slice

```powershell
dotnet new install Sylin.Koan.Templates
dotnet new koan-web -o KitchenPrep
# Or start directly with an agentic starter ([Mcp], Lifecycle.States, AiPlaybook):
# dotnet new koan-agent -o KitchenAgent
```

Three code files, two references. Entities become classes, flows become controller methods or agent
sentences, and storage starts as local SQLite. Koan provisions on demand: on first run the SQLite
adapter creates `.koan/data/Koan.sqlite` with the schema for every entity - there is no database
setup in this recipe because none is needed. Saves index themselves; embedding width is measured
from the first document. The one deliberate exception is the ONNX model artifacts further down.

If the idea leans on meaning rather than keywords, add the search trio now:

```powershell
dotnet add package Sylin.Koan.AI.Connector.Onnx          # embeddings, in-process
dotnet add package Sylin.Koan.Data.Vector.Connector.SqliteVec
dotnet add package Sylin.Koan.Data.AI                    # owns [Embed]
```

> **Owned flow:** vector spaces have a dedicated authority -
> [search-by-meaning](search-by-meaning.md). Read it before inventing any wiring; if saves ever
> report "no declared space", that page owns the fix.

The entity file, complete - usings included, because symbol origins are where time goes missing:

```csharp
using Koan.Data.Abstractions.Annotations; // [Searchable]
using Koan.Data.AI.Attributes;            // [Embed]
using Koan.Data.Core.Model;               // Entity

namespace KitchenPrep;

// saves index themselves - vectors land beside the SQLite file; [Searchable] adds progressive full-text & hybrid search
[Embed("{Title}. {Notes}")]
public class PrepTask : Entity
{
    [Searchable, Trim]
    public string Title { get; set; } = "";
    [Searchable]
    public string Notes { get; set; } = "";
}
```

If you need zero-key LLM calls during prototyping, the Anthropic, OpenAI, and Gemini connectors also support local subscription CLIs (`claude`, `codex`, `agy`/`gemini`) in development alongside Cloud API keys, selectable via the `Koan:Providers` switchboard (`Data`, `Vector`, `Storage`, `Ai`, `Ai.Imagine`). For structured extraction (`Ai.Understand<T>`), verification (`Verify` System-1/2 cascade), image generation (`AiImage`), or multi-step tool agents (`AiAgent` + `InSession`, `AiPlaybook`), add `Sylin.Koan.AI` and a provider connector.

> **Tip:** To test a single-file `.NET 10` spike before creating a project, you can also run a single `app.cs` file directly with `dotnet run app.cs` (see [samples/quickstart](../../samples/quickstart/README.md)). And when your prototype needs quick persona switching during local testing, `Sylin.Koan.Web.Auth` exposes zero-config Dev Persona endpoints (`/auth/dev`, `/auth/dev/login`, `/auth/dev/logout`) automatically in `Development` (and returns `404` in `Production`).

Seed before serving - but a web host needs its composition live first, and the intuitive shape
crashes. This is the working bridge (starting the module host twice is the trap: `RunAsync` after
`StartAsync` throws "AI adapter registry is already compiled"):

```csharp
using KitchenPrep;              // your entities
using Koan.Core;                // template default
using Koan.Core.Hosting.App;    // AppHost
using Koan.Data.Abstractions;   // RemoveStrategy
using Koan.Data.Core;           // array .Save()

// ...top of Program.cs, before the bridge:

await app.StartAsync();                    // composition live: providers elected
using (AppHost.PushScope(app.Services))    // ambient scope for entity calls
{
    await PrepTask.RemoveAll(RemoveStrategy.Safe);    // reset-by-rerun, LocalChecklist-style
    await new[] { /* lived-in PrepTasks */ }.Save();
}
await app.WaitForShutdownAsync();
```

**Give the embedder its model.** The ONNX connector is air-gap friendly and downloads nothing:
side-load the MiniLM artifacts once and point three configuration keys at them. Koan requires no
config file - set these from any .NET configuration source you like (the generated template ships
none and needs none):

```json
{ "Koan": { "Ai": { "Onnx": {
  "ModelPath": "models/all-MiniLM-L6-v2/model_quantized.onnx",
  "VocabPath": "models/all-MiniLM-L6-v2/vocab.txt",
  "ModelName": "all-MiniLM-L6-v2" } } } }
```

As environment variables that is `Koan__Ai__Onnx__ModelPath=...` (double underscores), or set
them in code. The artifacts ship in the Koan checkout
([`assets/models/all-MiniLM-L6-v2/`](../../assets/models/all-MiniLM-L6-v2/)) and are also on
GitHub for NuGet-only users
([assets/models/all-MiniLM-L6-v2/](https://github.com/sylin-org/koan-framework/tree/main/assets/models/all-MiniLM-L6-v2));
GardenCoop chapter 2 is a working consumer.

Relative paths resolve against the build output, so copy them into the project and let the SDK
carry them: `<Content Include="models\**" CopyToOutputDirectory="PreserveNewest" />`.

## Let the data shape argue back

When entities start looking tabular - rows, joins, totals - relational storage (SQLite here,
Postgres later) fits naturally. When something is schema-flexible JSON inside a row, keep it a
document column in that same relational shell instead of reaching for a second engine. The
capability map carries this guidance as a table; cite it, choose once, move on.

Seed a handful of realistic records through ordinary saves so the first look shows a lived-in
application rather than an empty grid. Because `PrepTask` already declares `[Searchable, Trim]`,
keyword search works immediately on both code and HTTP (`await PrepTask.Search("sauce", limit: 10, ct: ct)`
and `GET /api/preptasks/search?q=sauce`). For a zero-build browser UI, import `koan` from `/_koan/client.mjs`
(`koan.preptasks.live(items => render(items))` for live SSE sync), then inspect runtime composition
at `/.well-known/Koan/facts` or (with `Sylin.Koan.Web.Admin`) in the Unified Development Studio at `GET /_koan`:
which store was elected, which embedder joined, what the composition locked in.

## Copy, do not invent

Agents lose hours rebuilding solved structure. These shipped files are the canonical shape -
open them before writing anything:

| Pattern | Where it already works |
|---|---|
| An entity that indexes meaning (`[Embed]`) | [GardenCoop ch. 2 - `Models/Produce.cs`](../../samples/journeys/GardenCoop/02-LocalDiscovery/Models/Produce.cs) |
| Seeding through ordinary saves (reset-by-rerun) | [LocalChecklist - `Program.cs`](../../samples/fundamentals/LocalChecklist/Program.cs) |
| The local search UI over the same origin | [GardenCoop ch. 2 - `wwwroot/index.html`](../../samples/journeys/GardenCoop/02-LocalDiscovery/wwwroot/index.html) |
| A semantic search controller (`EntityReadController<Produce>` `/search`) | [GardenCoop ch. 2 - `Controllers/GardenControllers.cs`](../../samples/journeys/GardenCoop/02-LocalDiscovery/Controllers/GardenControllers.cs) |

## When the idea survives contact

Someone besides you wants to click it. That is the next destination - see
[share-a-prototype](share-a-prototype.md) for sign-in, access rules, and an exposure path.

## Boundaries

- The local floor has no authentication ceremony yet; adding it early is prototype work.
- Seeded records are for eyes, not for keeps - graduation to a real database starts empty by design.
- Retrieval quality on your own vocabulary is unmeasured until you measure it.
