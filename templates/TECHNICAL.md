# Sylin.Koan.Templates technical contract

## Responsibility

This is a content-only standard NuGet `Template` package shipping four templates: `koan-web` (App bundle + SQLite),
`koan-semsearch` (App bundle + SQLite + AI + Data.AI + Ollama + SqliteVec), `koan-agent` (App bundle + SQLite + AI +
Mcp), and `koan-console` (foundation bundle + SQLite). Generated source contains no Koan data registration because the
provider reference and SQLite's autonomous local target are sufficient intent; `koan-semsearch` includes only the
local Ollama endpoint and model selection in `appsettings.json`.

## Preparation and packing

Template source contains its standard NuGet compatibility policy directly. Generated Koan references use `2.*`,
which selects the latest available 2.x train and cannot cross into a future breaking 3.0 family.
The content-only project packs directly with `dotnet pack`; there is no preparation or token-replacement phase.

The packed artifact must contain all four `.template.config/template.json` files, `README.md`, and the exact
repository `icon.png`. It must contain no `bin`, `obj`, unresolved token, runtime dependency, or build output.

## Clean-consumer proof

The release clean room installs the exact template nupkg into an isolated `DOTNET_CLI_HOME`, creates the projects by
public short name, and restores/builds them only against the staged Koan feed plus NuGet.org dependencies. The console
proof requires visible Entity save/load/`Where(...)` query results. The web proof starts without an injected provider
setting and requires a persisted Todo through `EntityController<Todo>`, proving SQLite's zero-configuration local
election.

The templates do not own provider guarantees, host security, or application policy; they express only the shortest
honest composition and business-visible result.
