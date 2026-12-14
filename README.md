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
- `RING_HMAC_SIGNATURE_KEY`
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
npm run dev     # development server (http://localhost:5173)
npm run build   # type-check and production bundle
```

The client reads the Watchdog API base URL from the Vite env var
`VITE_API_BASE_URL` (default `http://localhost:5000`). Set it for a non-local
backend, for example:

```bash
VITE_API_BASE_URL=https://staging.example.com npm run dev
```

The dashboard is the Health Guardian view: a device list (name, kind, power
type, online/offline badge, latest battery, or `n/a` when a device reports no
battery) and a per-device time-series chart of battery % and online/offline
built from the stored health samples the API returns. Selecting a device loads
its chart. Consistent with the Ring API being server-to-server only, the client
calls **only** the Watchdog API and never contacts Ring or handles Ring tokens.
Every page shows the footer: *Watchdog is an independent project and is not
endorsed by Ring.*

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

## Webhooks (Week 1)

`POST /webhooks/ring` receives Ring deliveries. The handler reads the RAW body
bytes first, verifies the HMAC over those bytes (constant-time comparison,
`RING_HMAC_SIGNATURE_KEY`) BEFORE parsing, and returns 401 storing nothing on a bad
or missing signature. Only `motion_detected`, `button_press`, `device_online`,
and `device_offline` are processed; unknown types return 200 and store nothing
else. Each event is stored exactly once via the UNIQUE `provider_event_id` index,
so a duplicate delivery returns 200 with no second row and no second alert. Side
effects run only on a first insert: online/offline write a health sample and
update `last_online_state` (out-of-order deliveries never corrupt current state);
motion/button create exactly one alert.

The signature header name, HMAC algorithm, signature encoding, and the webhook
payload field names are undocumented Ring details: they sit behind the `Webhook`
config section with `TODO(ring-docs)` placeholders, so they can be set from
config once the official Ring docs are available.

## Health Guardian polling (Week 1)

Because Ring has no battery webhook, a `HealthPollingHostedService` polls device
health on a configurable interval (`HealthPolling:IntervalHours`, default 6) and
writes a `health_samples` row per device per cycle (source = poll), backing off
on HTTP 429. The per-cycle logic is a public method so a test can run one
deterministic cycle without waiting.

## Dashboard data endpoints (Week 1)

- `GET /api/devices` lists the household's devices with online state and latest battery.
- `GET /api/devices/{id}/health?from=&to=` returns the device's health samples in
  `sampled_at` order for charting.

Both are household-scoped. The React dashboard in `client/` consumes exactly
these two endpoints (see [Run the client](#run-the-client)).

## Health probes

- `GET /health/live` returns 200 if the process is up.
- `GET /health/ready` returns 200 only if the database is reachable and migrations
  are current, otherwise 503. Both are unauthenticated and return no secrets.

## Status

Week 1 backend is feature-complete: the solution and four .NET projects build
green, the data model + migrations, the Ring API adapter (mock + skeleton),
encrypted token storage, OAuth account linking, idempotent device discovery, the
HMAC-verified webhook endpoint with exactly-once storage, health polling, the
health probes, and the dashboard data endpoints are all in place and covered by
tests (including the four Week-1 exit behaviors). The React dashboard UI
(device list plus per-device health chart, with the not-endorsed-by-Ring footer)
is built in `client/` and consumes the two household-scoped dashboard endpoints.
