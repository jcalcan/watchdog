# Watchdog for Ring

Watchdog helps Ring households trust their alerts again, built around three pillars:

- **Verified Alerts** — rank and explain motion and button events so users stop muting everything.
- **Health Guardian** — track device online/offline state and battery over time, and warn before a device silently dies.
- **Incident Vault** — user-initiated evidence packets built from clips and snapshots the user selects.

Watchdog is an independent project and is not endorsed by Ring.

## Stack

- Backend: .NET 8, ASP.NET Core Web API (`Watchdog.Api`), domain/services in `Watchdog.Core`, EF Core + Ring client in `Watchdog.Infrastructure`.
- Tests: xUnit (`Watchdog.Tests`).
- Frontend: React + TypeScript (Vite) in `client/`, function components and Hooks only.
- Database: PostgreSQL via EF Core (Npgsql). (Data model and migrations arrive in a later feature.)

## Solution layout

```
Watchdog.sln
Watchdog.Api/             ASP.NET Core Web API host
Watchdog.Core/            Domain entities and service interfaces
Watchdog.Infrastructure/  EF Core, Ring API adapter, background jobs
Watchdog.Tests/           xUnit test suite
client/                   React + TypeScript (Vite) frontend
```

## Required environment variables

Secrets are supplied only via environment variables or a host secret store, never committed.
See [`.env.example`](.env.example) for the full list of names:

- `RING_CLIENT_ID`
- `RING_CLIENT_SECRET`
- `RING_WEBHOOK_SECRET`
- `DATABASE_URL`
- `TOKEN_ENCRYPTION_KEY`
- `APP_BASE_URL`

Copy `.env.example` to `.env` and fill in values locally. Never commit a real secret.

## Run the API locally

```bash
dotnet build Watchdog.sln -c Debug
dotnet run --project Watchdog.Api
```

## Run the tests

```bash
dotnet test Watchdog.sln
```

## Run the client

```bash
cd client
npm install
npm run dev     # development server
npm run build   # type-check and production bundle
```

## Status

Week 1 scaffold: the solution, the four .NET projects, and the React client build green.
The data model, Ring API adapter, OAuth account linking, webhook endpoint, health polling,
and the dashboard are implemented in later features.
