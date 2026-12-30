# Week 1 Implementation Spec — Ring Integration Foundation

Feature: `week1-ring-integration`
Window: Dec 15–21, 2026
Status: Spec only. No new code is written from this document until the task list is approved.

Watchdog for Ring is an independent project and is not endorsed by Ring. That line belongs in the UI footer, the README, and any public copy.

Every Ring API detail below was verified against the connected Ring Appstore Knowledge MCP server (`ring-appstore-knowledge-mcp-server`). Sources are cited inline by knowledge-base path. Nothing here is invented: where a detail is not in the docs, it is listed as an open office-hours question (`OH#`) and must sit behind the `IRingApiClient` adapter with a mock implementation and a `TODO(ring-docs)` marker.

Referenced project docs (post-rename paths, applied in tasks.md Task H0):

- Office-hours questions: `docs/ring/office-hours-questions.md` (`OH#` numbers map here).
- MCP verification log: `docs/ring/week1-mcp-verification.md`.

The audit gate for this feature is `audit.md` in this folder. **Gate B1 passed** (2026-12-13, .NET 8.0.428): build succeeded with 0 warnings/0 errors, and 24 tests passed (0 failed, 0 skipped). No _exit_ gate (M1–M3 / L1–L3) is claimed yet — those require the feature work and, for live gates, the physical kit and staging.

Scope decision (pending OH#6 confirmation of the unnamed groups): **Cameras and Doorbells + Sensors → contact sensor only.** Source for scope-group model: `dev_portal/configure.md` ("API Scopes": four groups, first three configurable, fourth always granted; at least one required; after certification scopes can be added but not removed without Ring Support).

## 1. Goal and exit criteria

Week 1 has **two separate gate sets**. The mock/local gates do not require live Ring access; the live staging gates require real credentials and the physical kit. A mock gate passing does **not** satisfy the corresponding live gate.

### Mock/local exit gates (run against `MockRingApiClient`, local PostgreSQL)

- **M1 — Discovery idempotency.** Mock link → discover → devices appear → re-run discovery → no duplicates; a device removed from the mock set is marked removed, a renamed device updates its name.
- **M2 — Webhook stored exactly once.** Signed `motion_detected` sent twice → one `webhook_events` row + one `alerts` row; bad-signature → 401, nothing stored; unknown event type → 200 + one minimal audit row + no downstream action.
- **M3 — Health charting.** Mock poll series (declining battery, 255 sentinel, absent battery, never-reported epoch) → `health_samples` written with correct null handling → dashboard charts battery + online/offline + signal strength per device.

### Live staging exit gates (real Ring account + kit, staging deploy)

- **L1 — Real OAuth + discovery.** One-way link with a real Ring account → real device discovery → **Indoor Cam 2nd Gen**, **Outside Door Sensor 3rd Gen**, and **Battery Doorbell Plus 2nd Gen** appear with correct derived power type; re-link/re-discover is idempotent.
- **L2 — Real signed webhooks.** Real motion/button/online-offline (and contact-sensor open/close from the Outside Door Sensor, if contact scope is active) deliver, verify against the real `X-Signature`, and store exactly once.
- **L3 — Real battery + health history.** Battery Doorbell Plus battery percentage and online/offline history chart from stored samples; signal strength recorded.

Out of scope for Week 1 (do not build without approval): live video/WHEP, clip/snapshot download, Incident Vault export, subscription/billing paid gate, pricing UI. Subscription webhook handling is limited to "verify, store state, 200" (Section 6), not a paid gate.

## 2. Current repo state (reconcile, do not rebuild)

The solution already contains scaffolding that this spec builds on:

- Domain entities: `Household`, `RingAccountLink`, `Device`, `WebhookEvent`, `HealthSample`, `Alert`, `IncidentPacket`, `IncidentItem`, `Subscription`, `RingLinkState`, `Enums`.
- Service interfaces and services: `IRingApiClient`, `AccountLinkingService`, `DeviceDiscoveryService`, `WebhookProcessingService`, `WebhookSignatureVerifier`, `HealthPollingService`.
- Infrastructure: EF Core `WatchdogDbContext`, two migrations (`InitialSchema`, `AddRingLinkStates`), `AesTokenProtector`, `HealthPollingHostedService`, `SystemClock`.
- Controllers: `RingAuthController`, `RingWebhookController`, `DevicesController`, `HealthController`.

Week 1 work is to make these correct against the verified Ring details and prove the exit gates — not to regenerate the structure. Each task names the existing file it touches.

**Per-file implemented/partial/stub status with evidence is in `audit.md` §4.** Summary of the material gaps this revision closes:

- Webhook side effects run synchronously in the request thread with no transactional outbox (`RingWebhookController`, `WebhookProcessingService`).
- Every delivery is attributed to one configured demo household; no per-delivery account/device ownership validation.
- No Watchdog identity/session/household-creation, no CSRF/state on the link flow, no React link/device/health screens wired to real flows.
- No unclaimed-token lifecycle (expiry, cleanup, nonce-replay guard, concurrent-claim guard); no token-refresh concurrency guard.
- `HealthSample` has no `signal_strength`; `Subscription` lacks the verified `subscription_activated` fields; discovery does not reconcile removed/renamed devices.
- `AesTokenProtector` not confirmed to use authenticated encryption.
- DB tests run on SQLite, not the real PostgreSQL provider.

## 3. Account linking (one-way, Ring-driven)

Verified source: `amazon_vision_api/authentication/account_linking.md`, `amazon_vision_api/app_integrations.md`, `amazon_vision_api/authentication/access_tokens.md`, `architecture/app-deployment.md`, `dev_portal/develop-faq-best-practices.md`.

Watchdog uses the **one-way (Ring-driven)** flow. The Partner-Initiated OAuth 2.0 flow (PKCE, `scope=ava.v1:read`, DELETE support) is invitation-only and **not** what we use; do not copy its scope string or DELETE behavior.

Flow, server-to-server (the React client never sees Ring tokens or secrets):

1. **Token exchange.** Ring POSTs the authorization code to our Token Exchange URL as `application/x-www-form-urlencoded`. Parse form fields, not JSON. The code lives **60 seconds** — exchange promptly.
2. **Exchange at Ring.** `POST https://oauth.ring.com/oauth/token` with `grant_type=authorization_code`, `code`, `client_id`, `client_secret` (form-encoded). Response: `access_token`, `refresh_token`, `scope`, `expires_in` (~14400s), `token_type`. Read `expires_in`; do not hard-code lifetimes.
3. **Account ID.** `GET https://api.amazonvision.com/v1/users/me` with the access token to get the Ring Account ID. Store the token as **unclaimed** keyed by Account ID.
4. **Redirect.** Ring redirects the browser to our Account Link URL with `time` and `nonce` query params. `time` is **epoch milliseconds**; validity window is **10 minutes (600s)**.
5. **Sign-in (mandatory).** The user must be signed in to a Watchdog household before the token is claimed. Passwordless (recommended): match the nonce first, use the matched token to fetch the Ring email, sign the user in. Manual: match the nonce after sign-in. The `account_identifier` must come from the signed-in partner account, never from the browser.
6. **Nonce match.** Query unclaimed tokens with `status = UNCLAIMED` only. For each, recompute `HMAC-SHA256(hmac_key_as_utf8, "{time_ms}:{account_id}")`, encode **URL-safe Base64 without padding**, compare constant-time to the received nonce. This encoding differs from the webhook hex encoding — do not mix them. Nonce-match failure is the most-cited certification failure; keep the millisecond and no-padding details explicit.
7. **Claim.** `POST https://api.amazonvision.com/v1/accounts/me/app-integrations` with `{ account_identifier, nonce }` → status `awaiting`. Then `PATCH …/app-integrations` with `{ status: "completed" }` → status `completed`. **Both calls are mandatory**; without PATCH the integration stays `awaiting` and is not operational.
8. **Post-link.** Run device discovery (Section 5) and upsert devices. Re-running discovery is idempotent.

Unlink: for one-way apps, `DELETE …/app-integrations` returns **403** — Ring users remove the integration from the Ring AppStore, and we learn of it via the `app_integration_removed` webhook. On that webhook (or on refresh failure), delete tokens and stop polling for that household. To pause processing without forcing a re-link, `PATCH status: awaiting`.

Maps to: `AccountLinkingService`, `RingOAuthOptions`, `IAccountLinkStore`, `RingAuthController`, `IRingApiClient.ExchangeAuthorizationCodeAsync`.

Open questions: OH#11 (is passwordless required for certification), OH#14 (end-to-end linking with own account vs sandbox).

## 4. Token storage and refresh

Verified source: `amazon_vision_api/authentication/access_tokens.md`, `amazon_vision_api/authentication/refresh_tokens.md`.

- **Rotation.** Every exchange (auth-code and refresh) returns a **new** `refresh_token`. Persist the newest access+refresh pair **atomically**; always use the latest refresh token. Losing rotation = the user must re-link.
- **Lifetimes.** Access ~4h (14400s), refresh ~30 days. Refresh tokens cannot be used as Bearer tokens — exchange first at `POST https://oauth.ring.com/oauth/token` with `grant_type=refresh_token`.
- **Proactive refresh.** Background job refreshes before expiry (docs recommend ~every 24h). Compute from stored `token_expires_at` (derived from `expires_in`), not a constant.
- **Reactive refresh.** On `401`, refresh once and retry. If refresh fails, mark the link `needs_relink` and surface it in the UI; stop polling for that household.
- **At rest.** Tokens encrypted via `ITokenProtector` / `AesTokenProtector`; key from `TOKEN_ENCRYPTION_KEY` env, never from code. Never log tokens.

Maps to: `RingAccountLink` (`token_expires_at`, encrypted token columns), `AccountLinkingService.RefreshTokenAsync`, `NeedsRelinkException`, `AesTokenProtector`, `IRingApiClient.RefreshTokenAsync`.

## 5. Device discovery

Verified source: `amazon_vision_api/device_discovery.md`, `amazon_vision_api/device_discovery/capabilities.md`, `amazon_vision_api/device_discovery/status.md`, `amazon_vision_api/api_reference.md`.

- `GET https://api.amazonvision.com/v1/devices` with `Authorization: Bearer <access_token>`, JSON:API. Optional `?include=status,capabilities,location,configurations` returns related resources in a top-level `included` array, matched by `type`+`id`.
- `data[]` fields we can rely on: `type` (always `"devices"`), `id` (opaque directed ID — do not parse), `attributes.name` (user-assigned name). Relationships: `status`, `capabilities`, `configurations`, `location`.
- Included `device-status.attributes.online` (bool) and `device-capabilities.attributes` (e.g. `button_press.supported`, `battery_status`).
- **No documented `kind`, `model`, or `power_type` field** on the device resource. These are **Watchdog-derived**, default `unknown`:
  - Power type: `capabilities.battery_status` present (`{"supported": true}`) ⇒ battery; `null` ⇒ not battery. Do not infer device _type_ from capability keys (shared across families); store our own mapping at link time.
- Idempotent upsert on `(household_id, ring_device_id)`. Re-running discovery must not create duplicates (E1).
- Respect 100 TPS, exponential backoff on 429, cache device info.

Maps to: `DeviceDiscoveryService`, `IDeviceStore`, `EfDeviceStore`, `Device`, `DevicesController`, `IRingApiClient.DiscoverDevicesAsync`, `RingDtos`.

Open questions: OH#6 (exact scope groups), OH#19 (any sanctioned device kind/model/power-type field).

## 6. Webhook verification and idempotency

Verified source: `amazon_vision_api/notifications.md`, `.../notifications/motion_detection.md`, `.../device_online.md`, `.../device_offline.md`, `.../button_press.md`, `.../subscription_activated.md`.

Endpoint requirements: HTTPS (TLS 1.2+), `POST`, `Content-Type: application/json`, respond within **5 seconds**.

Verification (fail closed):

- Signature header is **`X-Signature`**, value `sha256=<lowercase hex>`.
- `signature = "sha256=" + hex(HMAC-SHA256(signing_key_as_utf8_bytes, raw_body_bytes))`. Key used as UTF-8 bytes (not Base64-decoded). Verify over the **raw body bytes** as received — do not parse-and-reserialize. Constant-time compare. Reject mismatch with **401**, store nothing.
- `WebhookSignatureVerifier` already does raw-body HMAC with constant-time compare and a `sha256=` prefix tolerance. Week 1 confirms config defaults: `SignatureHeader = X-Signature`, `SignatureEncoding = hex`, `HmacAlgorithm = HMACSHA256`.

Payload (v1.1), after verification only:

```
meta: { version "1.1", time (ISO8601), request_id, account_id }
data: { id (opaque), type, attributes: { source (device_id), source_type "devices", timestamp (epoch ms), [sub_type] }, relationships }
```

- **Idempotency key = `meta.request_id`**, stored as `webhook_events.provider_event_id` with a unique index. A duplicate delivery ⇒ exactly one stored event and exactly one downstream alert/health update. Catch the unique violation and return **200** (duplicates are success). Device `data.id` is unique but opaque; use `request_id` (OH#20).
- **Fallback id when `meta.request_id` is absent** (Watchdog-defined, pending OH#20). The dedupe key is derived in this fixed order, with the chosen source recorded on the row so the derivation is auditable:
  1. `meta.request_id` verbatim (expected normal case).
  2. else, if `data.id` is present, `"eventid:" + data.id` (opaque, used as-is — not parsed).
  3. else, if the identifying fields are present, `"derived:" + lowercase_hex(SHA256(basis))` where `basis` concatenates, pipe-delimited and in this fixed field order, the values that are present: `meta.account_id`, `data.type` (event type), `data.attributes.source`, `data.attributes.timestamp` (ms), and `data.attributes.sub_type` **when present**. Including `account_id` scopes the key per Ring user (so the same device id under two accounts can't collide), and `sub_type` distinguishes, e.g., a `human` from a `vehicle` motion event at the same timestamp. A field that is absent is omitted from `basis` (not substituted with an empty token), and the derivation records which fields went into the hash so it is auditable. This collapses Ring retries of the same logical event to one row.
  4. else `"raw:" + lowercase_hex(SHA256(raw_body))` so at least byte-identical retries dedupe.
     This fallback is a Watchdog policy for resilience, **not** a Ring-documented scheme; it is revisited once OH#20 confirms whether `meta.request_id` is always present and stable across retries.
- **Respond fast, process async.** Verify → insert `webhook_events` → return 200 → process side effects after the insert, so Ring retries never create duplicate work.
- **Retry/status contract.** 200–299 = delivered; **4xx = permanent, no retry** (reserve for genuinely invalid requests); **5xx/timeout = retried** (6 retries, 1s→1h, dead-letter 72h). Return 5xx for transient/recoverable errors so Ring retries.

Event types handled in Week 1:

- `motion_detected` → create one `Alert`. `sub_type` is at `data.attributes.sub_type` (`motion`, `human`, `vehicle`, `package_delivery`, or `glass_break` from a sensor with no video). Check `sub_type` before any future media request; pass unknown values through, do not drop.
- `button_press` → create one `Alert`.
- `device_online` / `device_offline` → write a `health_samples` row (`source = webhook`) and update `devices.last_online_state`. Out-of-order events must not corrupt current state (compare `timestamp`).
- `app_integration_added` → log. `app_integration_removed` → tokens revoked: delete tokens, stop polling for that household.
- `subscription_activated` / `subscription_deactivated` → store state only (not a paid gate in Week 1). Verified `subscription_activated` attributes: `source "subscriptions"`, `source_id`, `sub_type` (`paid`|`trial`), `plan_id` (null for trials), `expires_at`; `relationships.devices.data[]` with type `"device"` (singular). The deactivated payload fields are not yet retrieved (OH#22). Treat the webhook as a trigger; the Subscriptions API gives full state.
- Sensor events (e.g. `contact_sensor_faulted`/`contact_sensor_cleared`) → store if the contact-sensor scope is selected; otherwise acknowledge 200 and store nothing.
- Unknown event types → acknowledge 200, log the type, store nothing else.

Maps to: `WebhookSignatureVerifier`, `WebhookOptions`, `WebhookProcessingService`, `WebhookPayload`, `IWebhookStore`, `RingWebhookController`, `WebhookEvent`, `Alert`.

Open questions: OH#20 (request_id stable across retries), OH#21 (device deletion vs device_removed), OH#22 (subscription payloads), OH#23 (staging/prod webhook URL process).

## 7. Health polling

Verified source: `amazon_vision_api/device_discovery/status.md`, `amazon_vision_api/notifications/device_online.md`, `.../device_offline.md`.

- **No battery webhook.** Poll `GET https://api.amazonvision.com/v1/devices/{id}/status` on a schedule (configurable, default 6h) and write one `health_samples` row per poll (`source = poll`).
- **Poll only eligible devices.** Skip devices with `removed_at` set (no longer in the Ring device set — see §19) and skip any link whose state is `needs_relink` (its access token can't be refreshed, so a poll would only 401). Polling a removed device or a needs-relink link wastes rate budget and generates noise; neither is polled until it returns.
- **Coordinate with token refresh.** The poller must obtain a valid access token through the same per-link refresh path as §19 (serialized refresh), not refresh independently. If a refresh is in flight, wait for it; if refresh fails, mark `needs_relink` and stop polling that link rather than retrying the status call.
- Status `attributes`: `online` (always present); telemetry `signal_strength.value`, `battery_status.percentage` (battery devices only) appear **only after a device has reported**.
- **Battery edge cases → store `null`:** absent `battery_status.percentage`, and the value **255** (0xFF sentinel on line-powered devices). Never chart 255 as a charge level.
- **`signal_strength` units and range (Watchdog storage contract).** The Ring docs give `signal_strength.value` as a **qualitative string** (example value `good`) in `device_discovery/status.md`; no numeric unit (dBm/RSSI) or bounded range is documented. Watchdog therefore stores `signal_strength` as **text**, verbatim, from `status.attributes.signal_strength.value`, and stores `null` when absent/never-reported. The dashboard renders it as a categorical indicator, not a numeric axis. Confirm the full value vocabulary at office hours (added as OH#25); do not assume a numeric scale.
- `reported_at`: `1970-01-01T00:00:00Z` means never reported — gate on `online` first, do not treat the epoch as a real timestamp.
- `device_online`/`device_offline` webhooks also write `health_samples` (`source = webhook`) and update `last_online_state`.
- Respect rate limits; back off on 429; never hammer the API.
- Dashboard charts battery % and online/offline per device from stored samples (E3).

Maps to: `HealthPollingService`, `IHealthPollingStore`, `EfHealthPollingStore`, `HealthPollingHostedService`, `HealthPollingOptions`, `HealthSample`, `DashboardQueries`, `IRingApiClient.GetDeviceHealthAsync`.

Open questions: OH#7 (recommended polling interval under rate limits), OH#24 (confirm 255/absent/epoch handling).

## 8. Database schema

Verified against the skill's data model; reconcile existing migrations (`InitialSchema`, `AddRingLinkStates`) rather than rewriting. All user-data tables carry `household_id` and every query filters by it. All timestamps `timestamptz` (UTC); convert only for display.

- `households` — id, created_at.
- `ring_account_links` — id, household_id, ring_account_id, encrypted access token, encrypted refresh token, token_expires_at, scopes, linked_at, unlinked_at, link state (`RingLinkState`, incl. `needs_relink`).
- `devices` — id, household_id, ring_device_id, name, kind (derived), power_type (derived: battery/line-powered/unknown), last_seen_at, last_online_state. Unique `(household_id, ring_device_id)`.
- `webhook_events` — id, provider_event_id (= `meta.request_id`), event_type, device_id, received_at, raw_payload_hash, processed_at. **Unique index on provider_event_id** is the idempotency guarantee.
- `ring_account_links` additionally needs unclaimed-token lifecycle fields (Section 14): `nonce`, `nonce_time_ms`, `claim_status` (`unclaimed`/`claimed`/`expired`), `unclaimed_created_at`.
- `devices` additionally needs `removed_at` (nullable) for discovery reconciliation (Section 19).
- `health_samples` — id, device_id, sampled_at, online_state, battery_percent (nullable), **signal_strength (nullable text)**, source (webhook/poll). Index `(device_id, sampled_at)`. `signal_strength` stores `status.attributes.signal_strength.value` (source: `device_discovery/status.md`); null when absent/never-reported.
- `alerts` — id, household_id, device_id, webhook_event_id, rank/score, reason_codes, created_at, acknowledged_at.
- `incident_packets` / `incident_items` — present in schema; no Week 1 behavior beyond migrations.
- `subscriptions` — id, household_id, plan, status, price_cents, current_period_end, founding_offer flag. **Add verified `subscription_activated` fields** (source: `notifications/subscription_activated.md`): `source_id` (directed subscription id), `sub_type` (`paid`|`trial`), `plan_id` (nullable; null for trials), `expires_at`. Covered-device association uses the payload `relationships.devices.data[]` (type `"device"`, singular). Keep price/period explicit (MRR accounting unconfirmed, OH#1–5). Deactivated-payload fields remain OH#22.
- `webhook_outbox` (new, Section 16) — id, webhook_event_id, kind, payload_json, created_at, processed_at (nullable), attempts. Drives side effects after the fast 200.

Migrations stay in source control and apply on deploy. Add a **new** migration for these changes; never edit `InitialSchema` or `AddRingLinkStates`. Back up before any destructive migration.

## 9. Local mock behavior

Per the skill's adapter + mock rule, the app must run and tests must pass without live Ring access.

- `IRingApiClient` has a mock/fake implementation selectable by configuration (e.g. a `Ring:UseMock` flag), chosen in `Program.cs` / `InfrastructureServiceCollectionExtensions`.
- Mock behavior:
  - `ExchangeAuthorizationCodeAsync` / `RefreshTokenAsync` return deterministic fake tokens with a near-future `expires_in` and a **rotating** refresh token (so rotation logic is exercised).
  - `DiscoverDevicesAsync` returns a small fixed device set: one battery device, one line-powered device, one with absent battery — so power-type derivation and null-battery handling are covered.
  - `GetDeviceHealthAsync` returns a configurable series including a **declining battery curve**, a **255 sentinel**, an **absent battery**, and a **never-reported epoch** case, so E3 and Section 7 edge cases are testable without hardware. (Real battery testing is now also possible on the Battery Doorbell Plus 2nd Gen; mocks remain for fast decline and edge cases.)
- Webhook tests sign requests through `WebhookSignatureVerifier.ComputeSignature` (the same code the server verifies with) — no divergent test-only crypto.
- Every mock has a `TODO(ring-docs)` naming the doc page it stands in for where a real detail is still unknown.

## 10. Tests (xUnit, `Watchdog.Tests`)

Per the skill, test webhook verification and idempotency first.

Webhook (highest priority):

- Valid signature accepted; handler returns 200.
- Invalid/tampered body or wrong signature rejected with 401; nothing stored.
- Missing/malformed `X-Signature` → 401 (verifier returns false, never throws).
- Missing secret → fail closed (every request 401).
- Same event (same `meta.request_id`) delivered twice → exactly one `webhook_events` row and one `alert`.
- Out-of-order `device_online`/`device_offline` do not corrupt `last_online_state`.
- Unknown event type → 200, nothing stored beyond a log.

Account linking:

- Nonce computed over `"{time_ms}:{account_id}"`, URL-safe Base64 no padding, matches; wrong time/account fails.
- Expired `time` (outside 10-minute window) rejected.
- POST-then-PATCH sequence; missing PATCH leaves `awaiting` (asserted via state).
- Token rotation: refresh persists the new pair; old refresh token not reused.

Discovery:

- Discovery upserts devices; re-run produces no duplicates (`(household_id, ring_device_id)`).
- Power type derived from `capabilities.battery_status`; defaults to `unknown`.

Health:

- Poll writes a `health_samples` row; battery 255 and absent both stored as `null`; never-reported epoch handled.
- `device_online`/`device_offline` webhook writes a sample and updates state.
- Dashboard query returns per-device battery/online series for charting.

All time comes from the injected `IClock` so tests control it.

## 11. Security and configuration

Secrets only via env / host secret store: `RING_CLIENT_ID`, `RING_CLIENT_SECRET`, `RING_HMAC_SIGNATURE_KEY`, `DATABASE_URL`, `TOKEN_ENCRYPTION_KEY`, `APP_BASE_URL`. `.env.example` lists names, no values. Never commit real secrets; if one is committed, stop and tell the developer to rotate it.

HTTPS outside local dev. Account Link, Token Exchange, and Webhook URLs are public HTTPS URLs derived from `APP_BASE_URL`. Validate all input, authorize every endpoint by household, rate-limit webhook and auth endpoints, return problem-details errors without stack traces in production.

Health endpoints: `GET /health/live` (process up) and `GET /health/ready` (DB reachable, migrations current), both unauthenticated, no secrets in the response.

Staging first. Production deploy only on explicit instruction. Do not create Ring credentials until secure storage is confirmed working.

## 12. Open office-hours questions (blocking vs non-blocking)

Full list and wording: `docs/ring/office-hours-questions.md` (Office Hours #1, Dec 15). Week 1 relevance:

- **Can proceed with documented defaults, confirm at OH:** OH#6 (scope groups — select Cameras and Doorbells now), OH#7 (polling interval — default 6h), OH#20 (request_id idempotency), OH#24 (battery 255/absent/epoch).
- **Behind adapter + mock until answered:** OH#19 (device kind/model/power-type field), OH#21 (device deletion vs `device_removed` — affects Health Guardian "silently died" logic), OH#22 (subscription payload fields), OH#23 (staging/prod webhook URL process).
- **Not Week 1 blocking:** OH#1–5 (MRR/pricing), OH#12–13 (certification timing), OH#17–18 (naming/listing).

## 13. Watchdog identity, sessions, households, account_identifier, CSRF, React screens

These are Watchdog-side concerns; **no Ring detail is invented here.** The only Ring touch-points are the `account_identifier` passed to the claim POST/PATCH and the nonce/time on the Account Link redirect.

- **Identity + sessions.** A Watchdog household owner signs in to Watchdog before any token is claimed (the skill and `app_integrations.md` require a verified partner identity). **Decision required before H1 coding** (see tasks.md H1-DECISION): choose the authentication method — magic link, password, or external provider (e.g. Sign in with Apple/Google) — and with it the account-recovery path and the household-membership model (single owner for Week 1, or multiple members per household). The method chosen determines the session, recovery, and `account_identifier` derivation, so it is a blocker for H1, not an implementation detail to settle mid-build. Whatever is chosen: a server-side session (HTTP-only, Secure, SameSite cookie); the React client authenticates against Watchdog only and never sees Ring tokens or secrets.
- **Household creation.** On first sign-in, create a `households` row and bind the session to it. This replaces the current `DemoHouseholdOptions` shim in `RingWebhookController`/`RingAuthController`.
- **account_identifier.** The claim value sent to Ring is derived from the **signed-in Watchdog account** (masked, e.g. `u***r@partner.example.com`), never from a browser-supplied value. Source: `app_integrations.md` POST request fields and Best Practices §9.
- **CSRF / state.** The one-way flow is not a partner-initiated OAuth redirect, so there is no Ring `state` param to echo. CSRF protection applies to Watchdog's own link-completion and sign-in POSTs: anti-forgery token on state-changing requests, and the Account Link URL handler validates the Ring `time` freshness (10-minute window, `account_linking.md`) before proceeding.
- **React screens** (`client/`, function components + Hooks): (1) **Link** screen — start/finish account linking, show link state (`unclaimed`/`awaiting`/`completed`/`needs_relink`); (2) **Devices** screen — list discovered devices with derived power type and online state; (3) **Health** screen — per-device battery, online/offline, and signal-strength charts from `health_samples`. Footer carries the "independent, not endorsed by Ring" line.

## 14. Unclaimed token storage, expiry, cleanup, nonce replay, concurrent claim

Source: `access_tokens.md` (store token as unclaimed after exchange, fetch Account ID via `GET /v1/users/me`), `develop-faq-best-practices.md` Q2–Q3 (query `status = UNCLAIMED` only; 600s window; recommend cleanup of unclaimed tokens older than 10–15 min), `account_linking.md` (600s nonce window).

- **Storage.** After token exchange, store the token pair as **unclaimed** keyed by Ring Account ID, with `unclaimed_created_at`.
- **Expiry.** An unclaimed token is only matchable within the 10-minute nonce window. Treat unclaimed tokens older than ~15 minutes as expired.
- **Cleanup.** A background job (or the existing hosted service) deletes expired unclaimed tokens so the pool stays small (per FAQ Q3).
- **Nonce replay.** A nonce may be used to claim **at most once**. Once a token transitions unclaimed → claimed, re-presenting the same nonce must not re-claim or mutate another link. Record claim completion and reject a second claim for the same nonce/time/account.
- **Concurrent claim.** Two simultaneous completions for the same unclaimed token must result in exactly one claim. Guard with a conditional state transition (optimistic concurrency on `claim_status`, or a unique constraint) so the losing request is a no-op, not a double POST to Ring.

## 15. Exact token-exchange client authentication and claim contracts (Ring MCP citations)

**Token exchange — client authentication method.** `client_id` and `client_secret` are sent in the **`application/x-www-form-urlencoded` request body** (not HTTP Basic, not JSON), for both grants. Sources: `dev_portal/credentials.md` ("Client ID + Client Secret — included in `POST https://oauth.ring.com/oauth/token` requests for both authorization code exchange and token refresh"); `amazon_vision_api/authentication/access_tokens.md`; `architecture/app-deployment.md §5.3`.

- Authorization-code grant (source: `access_tokens.md`, `app-deployment.md §5.3`):
  ```
  POST https://oauth.ring.com/oauth/token
  Content-Type: application/x-www-form-urlencoded
  grant_type=authorization_code&code=<code>&client_id=<id>&client_secret=<secret>
  ```
  Inbound code arrives at the Token Exchange URL as form-encoded; parse form, not JSON. Code lives 60s.
- Refresh grant (source: `refresh_tokens.md`, `credentials.md`):
  ```
  POST https://oauth.ring.com/oauth/token
  Content-Type: application/x-www-form-urlencoded
  grant_type=refresh_token&refresh_token=<rt>&client_id=<id>&client_secret=<secret>
  ```
- Response (both): `access_token`, `refresh_token`, `scope`, `expires_in` (14400), `token_type` `Bearer`. Refresh token rotates on every exchange.

**Claim — POST then PATCH.** Source: `amazon_vision_api/app_integrations.md`.

- POST (one-way only; status → `awaiting`):
  ```
  POST https://api.amazonvision.com/v1/accounts/me/app-integrations
  Authorization: Bearer <ava_token>
  Content-Type: application/json
  { "account_identifier": "u***r@partner.example.com", "nonce": "<nonce>" }
  ```
  Response `{ "status": "awaiting" }`. Errors: 400 Invalid Nonce, 400 Missing Required Fields, 404 Not Found. Side effects: device consents activate; Ring emails the user.
- PATCH (mandatory; status → `completed`):
  ```
  PATCH https://api.amazonvision.com/v1/accounts/me/app-integrations
  Authorization: Bearer <ava_token>
  Content-Type: application/json
  { "account_identifier": "u***r@partner.example.com", "status": "completed" }
  ```
  Response `{ account_identifier, status, updated_at }`. At least one field required. Errors: 400 Missing Required Fields, 400 Invalid Status Transition, 404 Not Found.
- DELETE returns **403** for one-way apps (source: `app_integrations.md` DELETE section) — do not call it; rely on `app_integration_removed`.

## 16. Transactional outbox for webhook side effects

Current code applies side effects synchronously inside the request and returns 200 only after. The verified contract (`notifications.md`: respond 200 within 5s, process async; retries on 5xx/timeout; idempotent on `meta.request_id`) calls for:

- Within **one DB transaction**: insert the `webhook_events` row (unique `provider_event_id`) **and** enqueue side-effect work in `webhook_outbox`. Commit, then return 200. If the unique insert loses (duplicate), commit nothing new and return 200.
- A background outbox processor applies side effects (alert creation, health-sample write, device-state update) after the response, marking `webhook_outbox.processed_at`. Side effects are themselves idempotent (one alert per `webhook_event_id` via the unique index already present).
- This keeps the request fast, survives a crash between 200 and side-effect completion, and prevents retries from doubling work.

## 17. Webhook account and device ownership validation

Source: `notifications.md` (`meta.account_id` identifies the Ring user), existing `WebhookProcessingService` device-resolution.

- The delivery's `meta.account_id` must map to a linked `ring_account_links.ring_account_id`; resolve the household from that link, **not** from a configured demo household. If no link matches, store a minimal audit row and take no downstream action.
- `data.attributes.source` (device id) must belong to that same household's devices. A device not owned by the resolved household → audit row, no side effect, never touch another household's data. (This is the account-isolation control in `dev_portal/credentials.md` Security Controls.)

## 18. Unknown events → minimal audit row + 200, no downstream action

Unknown or unhandled event types (and signed-but-unresolvable deliveries) are stored as a **minimal audit row** (event type, `provider_event_id`, received_at, raw_payload_hash — never the full payload, per the privacy rule) and acknowledged with **200**. No alert, no health sample, no device mutation.

What Ring requires vs. what is Watchdog policy:

- **Ring-documented requirement** (`notifications.md` best practices): acknowledge an unknown event type with **200** and store nothing else.
- **Watchdog policy (not a Ring requirement):** persisting the minimal audit row. Ring does not ask for it; Watchdog adds it for traceability and to back the idempotency/ownership tests. It must stay within the privacy rule (no full payload). This distinction is called out so the audit row is never mistaken for a Ring contract.

## 19. Token refresh concurrency

Source: `refresh_tokens.md` (refresh token rotates on every exchange; store the newest).

- Because refresh rotates the token, two concurrent refreshes for the same link would race and one would persist a stale pair. Serialize refresh per link (per-account lock or optimistic concurrency on `token_expires_at`/a version column) so exactly one refresh wins and the newest pair is stored atomically. A loser retries with the freshly stored access token rather than re-refreshing.

## 20. Authenticated token encryption audit

- `AesTokenProtector` must use **authenticated encryption** (AES-GCM, or AES-CBC + HMAC encrypt-then-MAC) so a tampered ciphertext fails to decrypt rather than returning garbage. Audit the current implementation; if it is unauthenticated (e.g. bare AES-CBC without a MAC), record the finding and the migration plan. Key from `TOKEN_ENCRYPTION_KEY` only. This is an audit + decision task; the code change itself is separate and not part of this spec-only pass.

## 21. Local PostgreSQL and staging deploy

- **Local PostgreSQL.** Tests currently use a SQLite fixture (`SqliteDbContextFixture`), which does not exercise Npgsql behavior (unique-violation mapping that backs idempotency, `timestamptz`). Add a local PostgreSQL path: a `docker-compose` Postgres (or documented local instance), `DATABASE_URL` wired, `dotnet ef database update` applies migrations, and the idempotency/ownership tests run against real Postgres.
- **Staging deploy.** One deployable API (serving the built React client or behind the same host), one PostgreSQL database, migrations applied on deploy, `/health/live` and `/health/ready` green. Account Link, Token Exchange, and Webhook URLs are public HTTPS derived from `APP_BASE_URL`. Webhook URL cannot be changed via API (OH#23) — confirm the staging-to-production URL process at office hours before relying on it. Staging first; production only on explicit instruction; do not create Ring credentials until Section 20's encryption audit passes.

No endpoint, field, scope, header, or payload shape in this spec is assumed beyond what the cited Ring docs state. Anything not cited is an open question above.
