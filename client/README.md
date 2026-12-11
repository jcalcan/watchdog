# Watchdog client

React + TypeScript (Vite) dashboard for Watchdog for Ring. Function components
and Hooks only; no class components.

This is the Health Guardian view: a device list (name, kind, power type,
online/offline badge, and latest battery, or `n/a` when a device reports no
battery) and a per-device time-series chart of battery % and online/offline
rendered from the stored health samples the API returns. Selecting a device
loads its chart.

The client calls **only** the Watchdog API. Per the Ring API being
server-to-server only, it never contacts Ring and never handles Ring tokens or
secrets.

Watchdog is an independent project and is not endorsed by Ring.

## Run

```bash
npm install
npm run dev     # development server (http://localhost:5173)
npm run build   # type-check (tsc) and production bundle
npm run lint    # oxlint
```

## Configuration

The Watchdog API base URL comes from the Vite env var `VITE_API_BASE_URL`
(default `http://localhost:5000`). Set it for a non-local backend:

```bash
VITE_API_BASE_URL=https://staging.example.com npm run dev
```

## API consumed

- `GET /api/devices` — devices with online state and latest battery.
- `GET /api/devices/{id}/health` — stored health samples for one device,
  ordered by `sampledAt`, used by the chart.

The typed wrappers and the TypeScript interfaces that mirror the backend DTOs
live in `src/api/watchdog.ts`.

## Structure

```
src/
  api/watchdog.ts              typed fetch wrappers + DTO interfaces
  components/DeviceList.tsx     device list, drives selection
  components/DeviceHealthChart.tsx  battery/online time-series chart (recharts)
  components/Footer.tsx         not-endorsed-by-Ring disclaimer
  App.tsx                       dashboard shell composing the above
```

Charting uses [recharts](https://recharts.org/).
