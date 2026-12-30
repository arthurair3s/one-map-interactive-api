# One Piece Interactive Map — API

ASP.NET Core Web API for the [One Piece Interactive Map](../docs/project_overview.md) project: persistence, business validation and the REST contract consumed by the frontend.

For the full data model, business rules (RN01–RN12) and API contract, see [`backend-planning.md`](../docs/backend-planning.md). For the internationalization plan, see [`i18n-planning.md`](../docs/i18n-planning.md).

## Stack

- ASP.NET Core 10 (single-project, namespace-separated "simplified Clean Architecture": `Domain` / `Application` / `Infrastructure` / `Api`)
- Entity Framework Core 10 + Npgsql (PostgreSQL 17)
- FluentValidation
- Scalar (OpenAPI UI)

## Prerequisites

- [Docker](https://www.docker.com/) and Docker Compose
- (Optional, for running outside Docker) [.NET 10 SDK](https://dotnet.microsoft.com/)

## Running with Docker (recommended)

Commands below run from the **repository root** (one level up from this folder), where `docker-compose.yml` and `.env.example` live.

```bash
cp .env.example .env
docker compose up -d --build
```

This starts:

- **postgres** — PostgreSQL 17, exposed on host port `5435` by default (`POSTGRES_PORT` in `.env`)
- **api** — the backend, exposed on host port `5000` by default (`API_PORT` in `.env`)

On startup (in the Development environment, or with `Database__MigrateAndSeedOnStartup=true`), the API automatically applies pending EF Core migrations and re-seeds the database from `src/OnePieceMap.Infrastructure/Seed/` — `characters.json`, `factions.json` and one file per saga under `sagas/` (the seed clears and reloads everything each time, in one transaction, so IDs never drift between runs).

Once running:

- API base URL: `http://localhost:5000/api/v1`
- Scalar API reference (interactive docs): `http://localhost:5000/scalar/v1`
- Operational endpoints, outside `/api/v1`: `/health` (liveness), `/ready` (checks the database) and `/version`

### CRUD is off by default

There's no login yet, so only the `GET`s of `/api/v1/wiki/*`, which are all the frontend uses, are exposed unless `Api__WritesEnabled=true` is set: without it the CRUD routes, reads included, don't exist (`404`) and Scalar doesn't list them. `/health`, `/ready` and `/version` are always there. `docker-compose.yml` and `launchSettings.json` turn it on for local use. Never turn it on in a public deployment.

## Production

Deployed on [Railway](https://railway.app) (API + Postgres), auto-deploying from `main`:

- API base URL: `https://api-production-15b3.up.railway.app/api/v1`
- Consumed by the frontend at `https://one-map-interactive-web.vercel.app`

Runs with `ASPNETCORE_ENVIRONMENT=Production`, plus:

- `Database__MigrateAndSeedOnStartup=true` — every deploy/restart migrates and reseeds the database from `Seed/`, which currently doubles as the only content-update mechanism (no admin panel — see `project_overview.md` §10). The reload is one transaction: readers keep the old content until the new one is whole, and a broken file changes nothing. Without this setting, a deploy stops updating the content.
- `OpenApi__Enabled=false` — `/openapi/v1.json` and Scalar are not served.

`Api__WritesEnabled` isn't set there, so only `/api/v1/wiki/*` is public and CORS only allows `GET` (see [CRUD is off by default](#crud-is-off-by-default)). Revisit this once there's a real reason to (an admin panel, or write endpoints gaining auth).

These can be set by themselves, and when unset `Database__MigrateAndSeedOnStartup` and `OpenApi__Enabled` follow the environment:

| Variable | Effect |
|---|---|
| `Database__MigrateAndSeedOnStartup` | Migrates and re-seeds on startup |
| `ConnectionStrings__MigrationConnection` | User that migrates and seeds on startup, and only that, see [Two database users](#two-database-users). Unset: `ConnectionStrings__DefaultConnection` |
| `OpenApi__Enabled` | Serves `/openapi/v1.json` and Scalar (rate limited per IP) |
| `Proxy__ClientIpHeader` | Header the rate limit reads the caller's address from, e.g. `X-Real-IP` on Railway. Only name one the proxy always overwrites. Unset: `X-Forwarded-For` |

Stop everything with:

```bash
docker compose down
```

Add `-v` to also drop the Postgres volume (full reset).

### Two database users

Migrating and seeding on startup need a user that writes; serving `/api/v1/wiki/*` only needs `SELECT`. With `ConnectionStrings__MigrationConnection` set, that user is used on startup and nowhere else, and the one in `ConnectionStrings__DefaultConnection`, which requests and `/ready` go through, can be denied writes by PostgreSQL itself (`42501`, `insufficient_privilege`), whatever the code does.

Create the read-only user once, connected to the API's database **as the user that migrates**: default privileges only reach the tables created by whoever sets them, and without them a table from a future migration couldn't be read.

```sql
CREATE ROLE onepiecemap_reader LOGIN PASSWORD '<strong password>'
    NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION;

REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT CONNECT ON DATABASE onepiecemap TO onepiecemap_reader; -- the name of the database in use
GRANT USAGE ON SCHEMA public TO onepiecemap_reader;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO onepiecemap_reader;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO onepiecemap_reader;
```

Then, in the same deploy:

1. `ConnectionStrings__MigrationConnection` gets the current value of `ConnectionStrings__DefaultConnection`.
2. `ConnectionStrings__DefaultConnection` gets the same host and database, with `onepiecemap_reader` and its password.

To go back, restore `DefaultConnection` and remove `MigrationConnection`. Remove it, don't leave it empty: an empty value counts as set, and the API doesn't start.

Both passwords are still in the process's environment: this contains SQL injection, or a write that slips into the code, not someone who takes over the container. And `Api__WritesEnabled=true` doesn't work with a read-only `DefaultConnection`, since the CRUD writes through it.

## Running locally without Docker

Requires a PostgreSQL instance reachable via a connection string in `src/OnePieceMap.Api/appsettings.Development.json` (or the `ConnectionStrings__DefaultConnection` environment variable).

```bash
cd src
dotnet restore
dotnet run --project OnePieceMap.Api.csproj
```

Migrations and seeding also run automatically on startup in Development (see `Database__MigrateAndSeedOnStartup` under Production).

## Running tests

```bash
dotnet test tests/OnePieceMap.Tests
```

- **Unit tests** (`Unit/`) — Service-layer business rules (RN01, RN05, RN12), backed by EF Core's InMemory provider. No external dependency.
- **Integration tests** (`Integration/`) — hit real HTTP endpoints via `WebApplicationFactory`, backed by a real Postgres instance spun up per test run with Testcontainers (covers RN07, RN08, RN11). **Requires Docker running.**

### On GitHub

`.github/workflows/tests.yml` runs on every push to `main` and on every pull request:

- **API tests** — the command above, after a locked restore that fails on any package with a known vulnerability.
- **Production image** — builds the `Dockerfile`, starts it over an empty database and checks that the islands are there and that only the wiki is public. It catches what the tests can't see, like a seed file left out of the image.

Railway deploys every push to `main`, but only after these pass: **Wait for CI** is on in the service's settings ([docs](https://docs.railway.com/deployments/github-autodeploys)). A commit that fails is never deployed. That switch lives in Railway, not here: with it off, everything goes online at once.

## Project structure

```
one-map-interactive-api/
├── Dockerfile
├── OnePieceMap.slnx
└── src/
    ├── OnePieceMap.Api/              # Controllers, middleware, DI, OpenAPI/Scalar
    ├── OnePieceMap.Application/      # Services, DTOs, validators — organized by feature
    │   └── Features/
    │       ├── Sagas/  Arcs/  Islands/  ArcIslands/
    │       ├── Characters/  CharacterVersions/
    │       ├── Events/  EventParticipants/
    │       └── Wiki/                 # read-only endpoints tailored for the frontend map
    ├── OnePieceMap.Domain/           # Entities, enums — no framework dependencies
    └── OnePieceMap.Infrastructure/   # DbContext, EF configurations, migrations, seed data
```

## Useful commands

```bash
# After changing a package in the .csproj: updates src/packages.lock.json, which goes in the same commit
dotnet restore src/OnePieceMap.Api.csproj

# Add a new EF Core migration
dotnet ef migrations add <MigrationName> --project src/OnePieceMap.Infrastructure --startup-project src/OnePieceMap.Api
```

## Environment variables

Set in `.env` at the repository root (see `.env.example`):

| Variable            | Default       | Description                  |
| ------------------- | ------------- | ---------------------------- |
| `POSTGRES_USER`     | `postgres`    | Postgres user                |
| `POSTGRES_PASSWORD` | `postgres`    | Postgres password            |
| `POSTGRES_DB`       | `onepiecemap` | Database name                |
| `POSTGRES_PORT`     | `5435`        | Host port mapped to Postgres |
| `API_PORT`          | `5000`        | Host port mapped to the API  |
