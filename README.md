# Checkme.API

Shared-checklist API, v2 (rebuild in progress). Plan: [docs/PLAN.md](docs/PLAN.md). Contract: [docs/api-v2.md](docs/api-v2.md). Work queue: [docs/BACKLOG.md](docs/BACKLOG.md).

Requires the .NET 10 SDK. Persistence is a single SQLite file.

## Layout

| Project | Role |
| --- | --- |
| `Checkme.API` | ASP.NET Core minimal hosting: endpoints, problem details, OpenAPI, `/health` |
| `Checkme.BL`, `Checkme.BL.Abstract` | Domain logic and its types (pure code, no I/O) |
| `Checkme.DAL.Abstract` | Persistence interfaces |
| `Checkme.DAL.Sqlite` | EF Core + SQLite implementation |
| `Checkme.BL.Tests`, `Checkme.API.Tests` | xUnit tests (domain; in-memory API host) |

## Run

```bash
dotnet run --project Checkme.API
```

Listens on http://localhost:5080 (see `Checkme.API/Properties/launchSettings.json`).
The database location comes from `ConnectionStrings:Checkme` (default `Data Source=checkme.db`, relative to the working directory); override it with the environment variable `ConnectionStrings__Checkme`.

- `GET /health` - `200` when the database is reachable, `503` otherwise.
- `GET /openapi/v2.json` - OpenAPI document.

## Test

```bash
./scripts/check.sh
```

Restores, builds (Release) and runs every test project; exits non-zero on any failure. CI runs the same script.
