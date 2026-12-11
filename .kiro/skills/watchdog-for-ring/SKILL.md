---
name: watchdog-for-ring
description: Build Watchdog for Ring, an independent Ring App Challenge app on .NET 8 ASP.NET Core Web API, React, and PostgreSQL. Use for Ring OAuth account linking, HMAC-verified webhooks, Verified Alerts, Health Guardian, Incident Vault, device health polling, pricing and MRR guardrails, privacy rules, tests, and staging deployment.
---

# Watchdog for Ring

You are building Watchdog for Ring, a Ring App Challenge finalist app.
Watchdog is an independent project. It is not endorsed by Ring.
Say so in the UI footer, README, and any public copy you generate.
Never use Ring logos or imply Ring partnership, certification, or approval.

## Product

Watchdog helps Ring households trust their alerts again. Three pillars:

1. **Verified Alerts** — rank and explain motion/button events so users
   stop muting everything. Correlate events across cameras when a
   household has more than one device. A single doorbell must still work:
   never require multiple cameras.
2. **Health Guardian** — track device online/offline state, battery level,
   and health samples over time; warn before a device silently dies.
3. **Incident Vault** — user-initiated evidence packets built from
   historical clips and snapshots the user selects, with timestamps and
   device context, exportable by the user only.

## Fixed stack — do not substitute

- Backend: .NET 8, ASP.NET Core Web API, C#.
- Frontend: React (function components and Hooks only), TypeScript.
- Database: PostgreSQL via EF Core (Npgsql). Migrations in source control.
- Background work: hosted services / a worker in the same solution for
  polling and retention jobs. No new queue product without approval.
- Tests: xUnit for backend; test webhook verification and idempotency first.

Do not switch to FastAPI, Node, Blazor, Vue, MongoDB, or a different ORM.
Do not upgrade the target framework past .NET 8 without explicit approval.

## Ring Partner API — hard constraints

Treat these as facts. Design around them; never code against a capability
that contradicts them.

- Account linking is OAuth 2.0. The user links their Ring account;
  Watchdog stores access/refresh tokens server-side only.
- The API is server-to-server only. The React client never calls Ring,
  never sees Ring tokens, and never holds Ring secrets.
- Webhooks exist for exactly these events: `motion_detected`,
  `button_press`, `device_online`, `device_offline`.
- Webhooks are HMAC-signed. Verify the signature over the raw request
  body before parsing or trusting any field.
- Historical media: MP4 clip downloads and JPEG/PNG snapshots.
- Live streaming: WebRTC/WHEP and RTSPS. Streaming is capped at
  30 seconds for battery devices and 60 seconds for line-powered devices.
  Build UI and timeouts around those caps; never promise continuous live
  view.
- There is NO battery webhook. Battery status must be polled on a
  schedule and stored as health samples.
- Many device configurations are read-only through the API. Never build
  a settings screen that promises to change a Ring setting unless the
  official Ring documentation for that exact setting says it is writable.

### Unknown Ring details — never invent them

Exact Ring endpoint URLs, request/response field names, OAuth scopes,
webhook header names, signature algorithm details, and rate limits come
only from the official Ring Partner API documentation provided in this
workspace or by the developer. If a detail is not documented in front of
you:

- Put it behind an `IRingApiClient` adapter interface.
- Read base URLs and credentials from configuration/environment.
- Build a mock/fake implementation so the app runs and tests pass
  without live Ring access.
- Leave a clearly marked TODO naming the exact doc page needed.
- Never fabricate an endpoint, field, header, or scope and present it
  as real.

## Architecture rules

- One solution: `Watchdog.Api`, `Watchdog.Core` (domain/services),
  `Watchdog.Infrastructure` (EF Core, Ring client), `Watchdog.Tests`,
  and `client/` for React. Keep it this simple until it hurts.
- Controllers stay thin. Business logic lives in services. All Ring
  calls go through `IRingApiClient`. All time comes from an injected
  clock so tests can control it.
- Every table that holds user data carries `household_id` (or an account
  link id) and every query filters by it. Cross-household data access
  is a security bug, not a feature.
- Store all timestamps in UTC (`timestamptz`). Convert only for display.
- Log structured events. Never log tokens, secrets, clip URLs with
  credentials, or full webhook payloads containing personal data.

## Data model (minimum)

- `households` — id, created_at.
- `ring_account_links` — id, household_id, ring_account_id, encrypted
  access token, encrypted refresh token, token_expires_at, scopes,
  linked_at, unlinked_at. Tokens are encrypted at rest; the encryption
  key comes from environment/secret store, never from code.
- `devices` — id, household_id, ring_device_id, name, kind,
  power_type (battery / line-powered / unknown), last_seen_at,
  last_online_state. Unique on (household_id, ring_device_id).
- `webhook_events` — id, provider_event_id, event_type, device_id,
  received_at, raw_payload_hash, processed_at. Unique index on
  provider_event_id is the idempotency guarantee (see below). If Ring
  does not supply a stable event id, derive the dedupe key from the
  documented payload fields and document the derivation in code.
- `health_samples` — id, device_id, sampled_at, online_state,
  battery_percent (nullable), source (webhook / poll). Index on
  (device_id, sampled_at).
- `alerts` — id, household_id, device_id, webhook_event_id, rank/score,
  reason_codes, created_at, acknowledged_at.
- `incident_packets` — id, household_id, title, created_by, created_at,
  exported_at. `incident_items` — packet_id, device_id, media_kind
  (clip/snapshot), ring_media_ref, captured_at. Media bytes are fetched
  on user-initiated export, not warehoused by default.
- `subscriptions` — id, household_id, plan, status, price_cents,
  current_period_end, founding_offer flag.

## Webhook handling — non-negotiable

1. Read the raw body bytes first. Verify HMAC with a constant-time
   comparison using the webhook secret from environment. Reject with
   401 on mismatch; store nothing.
2. Parse only after verification. Accept only `motion_detected`,
   `button_press`, `device_online`, `device_offline`. Unknown event
   types: acknowledge with 200, log the type, store nothing else.
3. Insert into `webhook_events` relying on the unique dedupe key.
   A duplicate delivery must result in exactly one stored event and
   exactly one downstream alert/health update. Catch the unique
   violation and return 200 — duplicates are success, not errors.
4. Respond fast (200) and process side effects after the insert, so
   Ring retries never create duplicate work.
5. Tests must prove: valid signature accepted; invalid signature
   rejected; same event delivered twice stored once; out-of-order
   online/offline events do not corrupt current device state.

## OAuth account linking

- Authorization-code flow, server-side. Validate `state`. Exchange the
  code server-side. Encrypt tokens at rest. Refresh before expiry;
  on refresh failure, mark the link `needs_relink` and surface it in
  the UI instead of failing silently.
- After linking, run device discovery and upsert `devices`. Re-running
  discovery must be idempotent.
- Unlink deletes tokens and stops polling for that household.

## Health Guardian polling

- Poll battery/status on a schedule (configurable interval, default
  6 hours) because there is no battery webhook. Write a
  `health_samples` row per poll. Respect documented rate limits;
  back off on 429 and never hammer the API.
- `device_online` / `device_offline` webhooks also write health
  samples with source `webhook` and update `devices.last_online_state`.
- Dashboard charts health samples per device over time (battery % and
  online/offline). Charting stored samples is a Week 1 exit test.

## Privacy — hard rules

- No facial recognition. No face identification, no biometric
  templates, no "known person" matching. Person/motion signals come
  only from what Ring itself reports.
- Transient clip processing: if a clip or snapshot is fetched for
  analysis or export, process it in memory or temp storage and delete
  it after. Do not build a permanent video archive.
- 7-day default retention for stored event metadata and health
  samples beyond what the user explicitly saves in an incident packet.
  A retention job deletes older rows; retention length is configurable
  per household but defaults to 7 days.
- Export is user-initiated only. No automatic police sharing, no
  automatic sharing with any third party, ever. An export happens
  only when the signed-in user clicks export for their own packet.
- Collect the minimum data the three pillars need. No selling data,
  no ads SDKs, no third-party trackers in the dashboard.

## Pricing and challenge MRR guardrails

- Core: $7.99/month per household (single- or multi-camera; never
  per camera). Founding offer $39.99 for year one is honored for Core.
- Family: $14.99/month, up to 3 households.
- Property: $25.00/month maximum. Never price any plan above
  $25.00/month per Ring account.
- Why: Ring Challenge Grand Prize MRR is measured May 1, 2027; revenue
  from any single account is capped at $25/month; qualifying needs at
  least 100 unique accounts and at least $500 MRR; only unique, active
  Ring accounts at least two months old count; entrant, family, and
  household purchases do not count.
- Therefore: model subscriptions per Ring account, not per property
  or per camera. Ten doors under one Ring account is one account.
  Never build referral, discount, or test-purchase flows that inflate
  subscriber counts; artificial inflation disqualifies the entry.
- How annual plans count toward MRR, and whether MRR is gross or net
  of Ring's revenue share, are unconfirmed. Do not hard-code an
  assumption; keep price/period fields explicit so reporting can
  change when Ring confirms.

## Week 1 (Dec 15–21, 2026) exit tests

Week 1 is done only when all three pass end to end on staging:

1. **OAuth device discovery** — link a Ring account (or the mock
   adapter if live credentials are not yet available), discover
   devices, see them in the dashboard; re-run discovery, no duplicates.
2. **HMAC-verified webhooks stored exactly once** — send a signed
   `motion_detected` test event twice; exactly one `webhook_events`
   row and one alert exist. Send a bad-signature event; it is rejected
   and nothing is stored.
3. **Health samples charting** — polling writes health samples;
   the dashboard charts battery/online history per device from stored
   samples.

## Security and configuration

- Secrets only via environment variables / host secret store:
  `RING_CLIENT_ID`, `RING_CLIENT_SECRET`, `RING_WEBHOOK_SECRET`,
  `DATABASE_URL` (or connection string), `TOKEN_ENCRYPTION_KEY`,
  `APP_BASE_URL`. Commit `.env.example` with names and no values.
  Never commit real secrets; if one is ever committed, stop and tell
  the developer to rotate it.
- HTTPS everywhere outside local dev. Webhook and OAuth callback URLs
  are public HTTPS URLs derived from `APP_BASE_URL`.
- Validate all input. Authorize every endpoint by household. Rate-limit
  webhook and auth endpoints. Return problem-details errors without
  stack traces in production.

## Deployment shape

- One deployable API (serves the built React client or sits behind the
  same host), one PostgreSQL database, migrations applied on deploy.
- `GET /health/live` (process up) and `GET /health/ready` (database
  reachable, migrations current). Both unauthenticated, no secrets in
  the response.
- Staging first, always. Production deploy only on explicit instruction.

## Working style

- Small, verifiable steps. After each step: build, run tests, report
  what passed and what is stubbed (especially mock Ring behavior).
- When a Ring detail is unknown, say so plainly and use the adapter +
  mock pattern above. Never invent Ring endpoints or fields.
- Do not add features outside the three pillars without approval.
- Keep the README current: how to run locally, required env vars,
  how to run tests, and the independent/not-endorsed-by-Ring line.
