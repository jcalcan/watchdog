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
- `TOKEN_ENCRYPTION_KEY` (32-byte key, Base64 or 64 hex chars; required to encrypt Ring tokens at rest)
- `APP_BASE_URL`

The Ring API adapter uses a deterministic mock by default, so no live Ring
credentials are needed for local dev or tests. To wire the real adapter once the
official Ring Partner API docs are available, set the optional `RING_API_BASE_URL`,
`RING_AUTH_BASE_URL`, and `Ring__UseLive=true`.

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

## Ring account linking (Week 1)

Account linking is OAuth 2.0 and server-side only; the React client never sees
Ring tokens. Endpoints:

- `GET /auth/ring/start` begins linking and redirects to Ring's authorization URL.
- `GET /auth/ring/callback` validates the CSRF state, exchanges the code, stores
  encrypted tokens, then runs idempotent device discovery.
- `POST /auth/ring/unlink` clears tokens and stops polling for the household.

All Ring calls go through the `IRingApiClient` adapter. The exact Ring endpoint
URLs, OAuth scopes, and response field names are not documented in this repo;
the real `RingApiClient` leaves each such call as a `TODO(ring-docs)` naming the
Ring Partner API page needed, and the `MockRingApiClient` (registered by default)
returns deterministic fake data so the app runs and tests pass without live Ring
access.

**Week-1 simplification (not a Ring assumption):** with no auth system yet, the
auth endpoints act on a single demo household resolved from configuration. A real
auth layer replaces this later; every endpoint already scopes by household id.

## Status

Week 1: the solution, the four .NET projects, and the React client build green.
The data model + migrations, the Ring API adapter (mock + skeleton), encrypted
token storage, OAuth account linking, and idempotent device discovery are in
place. The webhook endpoint, health polling, and the dashboard arrive in later
features.
