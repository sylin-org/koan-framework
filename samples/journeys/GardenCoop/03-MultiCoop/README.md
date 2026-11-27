# GardenCoop 03 — Multi-Co-op

Chapter 3 turns GardenCoop into a multi-tenant cooperative platform. Two distinct neighborhoods—**Riverside Co-op** (`riverside`) and **Hilltop Co-op** (`hilltop`)—share one process and one SQLite file while staying strictly isolated across plots, sensors, readings, reminders, members, and semantic produce vectors. `Member.Phone` marked `[Pii]` is encrypted at rest with tenant-scoped AES-256-GCM keys and decrypted automatically for authenticated members.

## Diff Receipt vs Chapter 02

| Change | Added / Updated | Outcome |
|---|---|---|
| Packages Added | `Koan.Tenancy`, `Koan.Tenancy.Web`, `Koan.Identity`, `Koan.Identity.Tenancy`, `Koan.Identity.Web`, `Koan.Web.Auth`, `Koan.Classification`, `Koan.Classification.Contracts` | Tenant isolation, durable memberships, `/auth/dev` persona floor, `[Access]` gates, and AES-GCM `[Pii]` encryption |
| Domain Model | `[Pii]` on `Member.Phone`; `[Access(...)]` gates on entities | `Member.Phone` encrypts at rest with tenant-scoped AES-256-GCM keys; endpoints require authenticated co-op membership |
| Multi-Co-op Seeding & UI | `Tenant.Use("riverside")` / `Tenant.Use("hilltop")` + browser Persona & Co-op switcher | Live toggling between Riverside Co-op and Hilltop Co-op via `/auth/dev/login` and `X-Koan-Tenant` |

## Run the cumulative result

From the repository root:

```pwsh
dotnet run --project samples/journeys/GardenCoop/03-MultiCoop -- --urls http://localhost:5093
```

Or on Windows, run `start.bat` inside `samples/journeys/GardenCoop/03-MultiCoop`.

Open <http://localhost:5093>. Use the **Persona & Co-op Switcher** bar at the top to toggle live between **Riverside Co-op** (`riley`, `mara`, or `admin`) and **Hilltop Co-op** (`devon` or `admin`). Notice how plots, watering reminders, member phone numbers, and semantic produce search immediately scope to the active co-op.

Useful inspection points:

- `GET /auth/dev` & `POST /auth/dev/login` — zero-config development persona sign-in;
- `GET /api/garden/plots` (authenticated + tenant-scoped) — returns only the active co-op's beds;
- `GET /api/garden/members` — returns decrypted `Phone` for authenticated members while SQLite stores a `kfe1:` ciphertext envelope;
- `GET /api/garden/produce/search?q=ripe%20red%20tomato&topK=3` — tenant-isolated semantic search;
- `GET /.well-known/Koan/facts` — reports `Koan.Tenancy` and `Koan.Classification` composition decisions.

---

**Working with a coding agent?** [AGENTS.md](../../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, the evidence an application produces about itself, and the capability map. If you lifted this sample out of the repository, start from the [agent retrieval map](https://github.com/sylin-org/koan-framework/blob/main/llms.txt).
