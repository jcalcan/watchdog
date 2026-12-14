# Week 1 Task List — Ring Integration Foundation (revised)

Feature: `week1-ring-integration` · Window Dec 15–21, 2026
Companion to `spec.md` and `audit.md`. **Planning only — no code until this list is approved.**

Reference docs (post-rename paths, applied in Task H0):

- Office-hours questions: `docs/ring/office-hours-questions.md` (`OH#` numbers).
- MCP verification: `docs/ring/week1-mcp-verification.md`.

Each task lists: **Files**, **Acceptance**, **Test** (exact command), **Deps**, and **Ring cite** (knowledge-base path) for any Ring endpoint/header/field/payload. Tasks with no Ring cite touch only Watchdog-side concerns. Where a Ring detail is unknown, the task stays behind `IRingApiClient` + mock with a `TODO(ring-docs)` and the matching `OH#`.

Scope decision (pending OH#6): **Cameras and Doorbells + Sensors → contact sensor only.** Ring cite: `dev_portal/configure.md` (API Scopes).

**Gate B1 passed** (2026-12-13, .NET 8.0.428): build 0 warnings/0 errors, 24 tests passed. The commands below are the standing commands for the tasks that follow.

Global test commands (.NET 8.0.428 installed and selected per `global.json`):

- Build: `dotnet build Watchdog.sln -c Debug --nologo`
- All tests: `dotnet test Watchdog.sln -c Debug --nologo`
- One class: `dotnet test Watchdog.Tests -c Debug --filter FullyQualifiedName~<ClassName>`

---

## Phase H0 — Repo housekeeping (approved; do first, alongside B)

### H0. Repo hygiene and secret-name consistency

- **Files:** move `.kiro/docs/ring/watchdog-office-hours-questions-dec15.md` → `docs/ring/office-hours-questions.md` and `.kiro/docs/ring/watchdog-week1-ring-mcp-verification-dec13.md` → `docs/ring/week1-mcp-verification.md` (use `git mv`); `.gitignore` (add a narrow negated exception so only `.kiro/settings/mcp.json` is tracked under the otherwise-ignored `.kiro/settings/`, add `.DS_Store`, and stop ignoring `.kiro/specs/`); `.env.example`, `Watchdog.Core/Webhooks/WebhookOptions.cs`, `appsettings*.json`, any config/docs referencing the webhook secret.
- **Acceptance:**
  1. Ring docs live at the new `docs/ring/...` paths; every reference in `spec.md`/`tasks.md`/`audit.md` resolves.
  2. `.gitignore` keeps `.kiro/settings/` ignored **except** `.kiro/settings/mcp.json`, which is now tracked (verify `git check-ignore .kiro/settings/mcp.json` prints nothing, and `git status` shows it trackable). The file contains only the server URL and autoApprove list — **no secrets** (confirm before tracking).
  3. `.DS_Store` ignored; `.kiro/specs/` tracked.
  4. `RING_WEBHOOK_SECRET` renamed to `RING_HMAC_SIGNATURE_KEY` **everywhere** (env template, options binding key, any doc). This reflects that the single HMAC signing key verifies webhooks _and_ computes the linking nonce (Ring cite: `dev_portal/credentials.md` — one HMAC Signing Key, two uses). No real secret value is added.
- **Test:** `dotnet build Watchdog.sln -c Debug --nologo` (config binding still resolves) → `dotnet test Watchdog.sln -c Debug --nologo` (24 still pass) → `git check-ignore -v .kiro/settings/mcp.json .DS_Store` behaves as specified.
- **Deps:** B1 (green baseline to diff against). **Blocks:** W1 (which touches `.env.example`/`WebhookOptions`).
- **Ring cite:** `dev_portal/credentials.md` (single HMAC Signing Key verifies webhooks and computes nonce).
- **Guard:** This renames config keys and files, which is a repo change, not application logic. Confirm the `mcp.json` has no secret before tracking; if it ever gains one, revert the exception and rotate.

---

## Phase B — Baseline (gate; must pass before feature tasks)

### B1. Restore, build, and run the existing test suite — PASSED (2026-12-13)

- **Files:** none changed.
- **Result:** `.NET 8.0.428` installed and selected; `dotnet restore` exit 0 (all 4 projects); `dotnet build -c Debug` **succeeded, 0 warnings, 0 errors**; `dotnet test -c Debug` **24 passed, 0 failed, 0 skipped**. Recorded in `audit.md` §3/§6.
- **Test (rerun command):** `dotnet --version` → `dotnet restore Watchdog.sln` → `dotnet build Watchdog.sln -c Debug --nologo` → `dotnet test Watchdog.sln -c Debug --nologo`.
- **Deps:** none. **Was blocking every task below; now satisfied.**
- **Ring cite:** none.

### B2. Stand up local PostgreSQL and run migrations

- **Files:** `docker-compose.yml` (new, optional path) and/or `docs/ring/` or `README` note for the non-Docker path; `.env` (local, untracked) for `DATABASE_URL`; no app-code change.
- **Preflight (run and record results):**
  1. `docker --version` and `docker info` — is Docker installed and the daemon running?
  2. `dotnet ef --version` — is the EF Core CLI available? If not, `dotnet tool install --global dotnet-ef --version 8.*` (tool install, not app code), then confirm it's on `PATH`.
  3. `psql --version` / check for a local/Homebrew Postgres — is a non-Docker instance already present?
- **Two supported local Postgres paths (pick based on preflight):**
  - **Docker path:** `docker compose up -d db` starts Postgres 16; `DATABASE_URL=postgres://watchdog:watchdog@localhost:5432/watchdog`.
  - **Non-Docker path (no Docker/daemon):** Homebrew `brew install postgresql@16 && brew services start postgresql@16`, then `createdb watchdog` and a `watchdog` role; same `DATABASE_URL` shape. Document both so a machine without Docker is not blocked.
- **Acceptance:** `dotnet ef database update` applies `InitialSchema` + `AddRingLinkStates` to the chosen local Postgres; app starts with `DATABASE_URL` set; `/health/ready` returns healthy. (Spec §21.) Preflight outcomes (Docker yes/no, dotnet-ef yes/no, which path chosen) recorded in `audit.md`.
- **Test:** `dotnet ef database update --project Watchdog.Infrastructure --startup-project Watchdog.Api`; then `curl -fsS localhost:<port>/health/ready`.
- **Deps:** B1. **Ring cite:** none.

---

## Phase W — Webhooks (highest priority per skill)

### W1. Confirm webhook verification config + raw-body path

- **Files:** `Watchdog.Core/Webhooks/WebhookOptions.cs`, `WebhookSignatureVerifier.cs`, `Watchdog.Api/Controllers/RingWebhookController.cs`, `appsettings*.json`, `.env.example`.
- **Acceptance:** header name `X-Signature`, hex encoding, `HMACSHA256`, key used as UTF-8 bytes; verify over raw bytes; 401 on mismatch storing nothing; fail closed when secret missing. Defaults documented as confirmed-by-docs (no longer "placeholder").
- **Test:** `dotnet test Watchdog.Tests --filter FullyQualifiedName~WebhookSignatureVerifierTests`
- **Deps:** B1.
- **Ring cite:** `amazon_vision_api/notifications.md` (`X-Signature`, `sha256=`+hex, UTF-8 key, raw-body, 5s, constant-time).

### W2. Transactional outbox for side effects

- **Files:** `Watchdog.Core/Webhooks/WebhookProcessingService.cs`, `IWebhookStore.cs`, new `WebhookOutbox` entity in `Watchdog.Core/Domain/`, `WatchdogDbContext.cs`, **migration `AddWebhookOutbox`** (per S1 policy), outbox processor in `Watchdog.Infrastructure/`.
- **Acceptance:** one transaction inserts `webhook_events` (unique `provider_event_id`) + enqueues `webhook_outbox`, commits, returns 200; background processor applies side effects and sets `processed_at`; a crash between 200 and processing leaves recoverable outbox work; duplicate delivery enqueues nothing new. (Spec §16.)
- **Test:** `dotnet test Watchdog.Tests --filter FullyQualifiedName~RingWebhookEndpointTests` + a new `WebhookOutboxTests`.
- **Deps:** B1, B2 (Postgres unique-violation mapping).
- **Ring cite:** `amazon_vision_api/notifications.md` (respond 200 within 5s, process async; retry 5xx/timeout; idempotent on `meta.request_id`).

### W3. Account + device ownership validation

- **Files:** `WebhookProcessingService.cs`, `IWebhookStore.cs`, `RingWebhookController.cs` (remove `DemoHouseholdOptions` dependency), `Watchdog.Api/Configuration/DemoHouseholdOptions.cs` (retire).
- **Acceptance:** resolve household from `meta.account_id` → `ring_account_links.ring_account_id`; unmatched account → minimal audit row + 200, no side effect; device `data.attributes.source` must belong to that household or → audit row + no side effect; never read/write another household. (Spec §17.)
- **Test:** new `WebhookOwnershipTests` (unknown account; foreign device; happy path).
- **Deps:** W2, L-auth H1 (households exist).
- **Ring cite:** `amazon_vision_api/notifications.md` (`meta.account_id`, `data.attributes.source`); `dev_portal/credentials.md` (account isolation).

### W4. Unknown events → minimal audit row + 200

- **Files:** `WebhookProcessingService.cs` (extend `WebhookResult.IgnoredUnknownType` to persist a minimal audit row), `WebhookEvent.cs`.
- **Acceptance:** unknown/unhandled signed event stores only (event_type, provider_event_id, received_at, raw_payload_hash) and returns 200; no alert/sample/device change; full payload never stored. (Spec §18.)
- **Test:** `RingWebhookEndpointTests` unknown-type case asserts exactly one minimal row and no downstream rows.
- **Deps:** W2.
- **Ring cite:** `amazon_vision_api/notifications.md` (unknown type → acknowledge 200, store nothing else).

### W5. Event routing correctness (motion/button/online/offline/sensor/subscription)

- **Files:** `WebhookProcessingService.cs`, `WebhookPayload.cs`, `Alert.cs`, `HealthSample.cs`, `Subscription.cs`, **migration `AddSubscriptionFields`** (per S1 policy).
- **Acceptance:** `motion_detected`/`button_press` → one alert (read `data.attributes.sub_type`, pass unknown subtypes through); `device_online`/`device_offline` → health sample (`source=webhook`) + order-safe state update; `app_integration_removed` → delete tokens + stop polling; `subscription_activated`/`deactivated` → store state only; contact-sensor events stored only if contact scope active. `provider_event_id` = `meta.request_id` when present (OH#20); the **ordered fallback id** of Spec §6 applies when absent (request_id → `eventid:data.id` → `derived:` hash of the present fields in order `account_id|type|source|timestamp|sub_type` → raw-body hash), with the chosen source and the fields included in the hash recorded on the row.
- **Test:** `dotnet test Watchdog.Tests --filter FullyQualifiedName~RingWebhookEndpointTests`
- **Deps:** W2, W3.
- **Ring cite:** `notifications.md` + `notifications/motion_detection.md` (sub_type at `data.attributes.sub_type`; `glass_break` has no video), `device_online.md`, `device_offline.md`, `button_press.md`, `subscription_activated.md` (fields), `notifications.md` (event names incl. `device_added`/`device_removed`, `contact_sensor_faulted`/`_cleared`). OH#20, OH#22.

---

## Phase L — Account linking, identity, tokens

### H1-DECISION. Choose the Watchdog authentication method (blocker before H1 coding)

- **Type:** decision task — no code. Produces a short ADR note in `docs/ring/` or the spec.
- **Decide:** (a) **authentication method** — magic link, password, or external provider (e.g. Sign in with Apple/Google); (b) **account recovery** path for that method (e.g. magic-link re-send, password reset, provider-managed); (c) **household membership model** — single owner for Week 1, or multiple members per household (affects the `households`/owner schema and every per-household authorization check).
- **Why a blocker:** the method sets the session mechanism, the recovery flow, and how the masked `account_identifier` sent to Ring's claim is derived (Spec §13). Picking it mid-H1 would churn schema and the claim contract.
- **Acceptance:** one option chosen for each of (a)/(b)/(c), recorded with a one-line rationale and the Week-1 scope boundary; H1 acceptance criteria updated to match before any H1 code.
- **Deps:** none (can be decided now). **Blocks:** H1, L5, R1. **Ring cite:** `app_integrations.md` (account_identifier must come from the verified partner account, not the browser).

### H1. Watchdog identity, sessions, household creation

- **Files:** new `Watchdog.Core/Accounts/` (household-owner identity), `Watchdog.Api/Controllers/` sign-in endpoint, session cookie config in `Program.cs`, retire `DemoHouseholdOptions`.
- **Acceptance:** the H1-DECISION method is implemented; sign-in creates a session (HTTP-only, Secure, SameSite); first sign-in creates a `households` row bound to the session per the chosen membership model; webhook/discovery resolve household from the link, not a demo id. (Spec §13.)
- **Test:** new `IdentitySessionTests` (sign-in creates household; session binds; recovery path works; no demo household used).
- **Deps:** B1, B2, **H1-DECISION**. **Ring cite:** none (Watchdog-side).

### L1. Token exchange: exact client-auth contract

- **Files:** `Watchdog.Core/Linking/AccountLinkingService.cs`, `RingOAuthOptions.cs`, `Watchdog.Infrastructure/Ring/RingApiClient.cs` (live, stays stubbed until live creds), `RingDtos.cs`, `Watchdog.Api/Controllers/RingAuthController.cs`.
- **Acceptance:** Token Exchange URL parses `application/x-www-form-urlencoded`; exchange posts `grant_type=authorization_code&code&client_id&client_secret` as **form body** to `https://oauth.ring.com/oauth/token`; reads `access_token/refresh_token/expires_in/scope`; 60s window respected. Mock exercises the path; live `RingApiClient` keeps `NotImplementedException` + `TODO(ring-docs)` until credentials exist.
- **Test:** `dotnet test Watchdog.Tests --filter FullyQualifiedName~AccountLinkingServiceTests`
- **Deps:** B1.
- **Ring cite:** `dev_portal/credentials.md` (client_id+secret in body for exchange and refresh), `access_tokens.md`, `architecture/app-deployment.md §5.3`.

### L2. Users/me + unclaimed token storage

- **Files:** `AccountLinkingService.cs`, `IAccountLinkStore.cs`, `RingAccountLink.cs` (+ `nonce`, `nonce_time_ms`, `claim_status`, `unclaimed_created_at`), **migration `AddUnclaimedTokenFields`** (per S1 policy).
- **Acceptance:** after exchange, `GET /v1/users/me` resolves Ring Account ID; token stored **unclaimed** keyed by account id with `unclaimed_created_at`; unclaimed query uses `status = UNCLAIMED` only. (Spec §14.)
- **Test:** new `UnclaimedTokenTests` (store/retrieve; query filter).
- **Deps:** L1.
- **Ring cite:** `access_tokens.md` (users/me, store unclaimed), `develop-faq-best-practices.md` Q2 (UNCLAIMED-only query).

### L3. Unclaimed expiry, cleanup, nonce replay, concurrent claim

- **Files:** `AccountLinkingService.cs`, `IAccountLinkStore.cs`, cleanup job in `Watchdog.Infrastructure/Health/` or a new hosted service.
- **Acceptance:** unclaimed token matchable only within the 10-min window; cleanup deletes unclaimed > ~15 min; a nonce claims at most once (replay rejected); two concurrent completions produce exactly one claim (conditional transition / unique constraint), loser is a no-op with no second Ring POST. (Spec §14.)
- **Test:** new `NonceReplayAndConcurrencyTests` (expiry; replay rejected; concurrent claim → one winner).
- **Deps:** L2.
- **Ring cite:** `account_linking.md` + `develop-faq-best-practices.md` Q3 (600s window, cleanup guidance).

### L4. Nonce computation + match

- **Files:** `AccountLinkingService.cs`.
- **Acceptance:** recompute `HMAC-SHA256(hmac_key_as_utf8, "{time_ms}:{account_id}")`, URL-safe Base64 **no padding**, constant-time compare; `time` in ms; wrong time/account fails; encoding distinct from webhook hex.
- **Test:** `AccountLinkingServiceTests` nonce cases.
- **Deps:** L2.
- **Ring cite:** `develop-faq-best-practices.md` Q2 (payload, ms, URL-safe Base64 no padding), `app_integrations.md` (nonce format).

### L5. account_identifier + CSRF on link completion

- **Files:** `AccountLinkingService.cs`, `RingAuthController.cs`, React link screen (W-react R1).
- **Acceptance:** `account_identifier` derived from the signed-in Watchdog account (masked), never browser-supplied; anti-forgery token enforced on link-completion/sign-in POSTs; Account Link handler validates Ring `time` freshness before proceeding. (Spec §13.)
- **Test:** new `AccountIdentifierCsrfTests` (browser-supplied identifier rejected; missing anti-forgery token rejected; stale `time` rejected).
- **Deps:** H1, L4.
- **Ring cite:** `app_integrations.md` (account_identifier source rule, Best Practices §9), `account_linking.md` (10-min `time`).

### L6. Claim POST then PATCH (exact contract)

- **Files:** `AccountLinkingService.cs`, `RingApiClient.cs` (live, stubbed until creds), mock in `MockRingApiClient.cs`.
- **Acceptance:** `POST /v1/accounts/me/app-integrations` `{account_identifier, nonce}` → `awaiting`; then `PATCH {status:"completed"}` → `completed`; both mandatory; missing PATCH leaves `awaiting`; DELETE not called (one-way → 403). Error handling for 400/404 on each.
- **Test:** `AccountLinkingServiceTests` (POST→PATCH; missing-PATCH state; error mapping).
- **Deps:** L5.
- **Ring cite:** `app_integrations.md` (POST/PATCH request+response fields, status lifecycle, DELETE 403 for one-way).

### L7. Token storage + rotation + refresh concurrency

- **Files:** `RingAccountLink.cs` (+ version/concurrency column), `AccountLinkingService.cs`, `AesTokenProtector.cs`, refresh job, **migration `AddTokenConcurrencyColumn`** (per S1 policy).
- **Acceptance:** every exchange persists the new access+refresh **atomically**; proactive refresh driven by `token_expires_at`; reactive refresh on 401 then one retry; refresh serialized per link so concurrent refreshes yield one winner storing the newest pair; failure → `needs_relink` + stop polling. (Spec §19.)
- **Test:** new `TokenRefreshConcurrencyTests` + `AccountLinkingServiceTests` rotation case.
- **Deps:** L2.
- **Ring cite:** `refresh_tokens.md` (rotation, `grant_type=refresh_token` form body, proactive refresh), `credentials.md` (client auth in body).

### L8. Authenticated token encryption audit

- **Files:** audit `Watchdog.Infrastructure/Security/AesTokenProtector.cs`; findings into `audit.md`.
- **Acceptance:** determine whether encryption is authenticated (AES-GCM or encrypt-then-MAC); if not, record finding + migration plan. Decision task; code change (if any) is a separate follow-up, not this spec-only pass. (Spec §20.)
- **Test:** `dotnet test Watchdog.Tests --filter FullyQualifiedName~AesTokenProtectorTests` (add a tamper-detection assertion if GCM).
- **Deps:** B1. **Ring cite:** none.

---

## Phase D — Discovery

### D1. Discovery call + documented field mapping

- **Files:** `RingApiClient.cs` (live, stubbed), `MockRingApiClient.cs`, `RingDtos.cs`, `Watchdog.Core/Discovery/DeviceDiscoveryService.cs`.
- **Acceptance:** `GET /v1/devices?include=status,capabilities` with Bearer; parse JSON:API `data[]` + `included`; map only documented fields (`id` opaque, `attributes.name`, `device-status.online`, `device-capabilities.battery_status`); `power_type` derived (battery when `capabilities.battery_status` present, else not; default `unknown`); `kind` Watchdog-mapped default `unknown`; 429 backoff.
- **Test:** `dotnet test Watchdog.Tests --filter FullyQualifiedName~DeviceDiscoveryServiceTests`
- **Deps:** L6 (needs a claimed token) or mock.
- **Ring cite:** `device_discovery.md`, `device_discovery/capabilities.md` (battery_status, do-not-infer-type), `api_reference.md` (endpoints, 100 TPS). OH#19.

### D2. Reconciliation for removed/renamed devices

- **Files:** `DeviceDiscoveryService.cs`, `IDeviceStore.cs`, `EfDeviceStore.cs`, `Device.cs` (+ `removed_at`), **migration `AddDeviceRemovedAt`** (per S1 policy).
- **Acceptance:** idempotent upsert on `(household_id, ring_device_id)`; a device present before but absent now is marked `removed_at` (not deleted, preserves health history); a renamed device updates `name`; re-run produces no duplicates. Note the known gap that device deletion may not fire `device_removed` (OH#21) — reconciliation on discovery is the Week-1 coverage.
- **Test:** new `DiscoveryReconciliationTests` (remove → marked; rename → updated; re-run → no dup).
- **Deps:** D1.
- **Ring cite:** `device_discovery.md` (device set is what the token can access); OH#21 for deletion-vs-offline.

---

## Phase Hh — Health

### Hh1. Health poll + battery/signal normalization

- **Files:** `Watchdog.Core/Health/HealthPollingService.cs`, `HealthSample.cs` (+ `signal_strength`), `RingDtos.cs`, **migration `AddHealthSignalStrength`** (per S1 policy), `HealthPollingHostedService.cs`, `HealthPollingOptions.cs`.
- **Acceptance:** poll `GET /v1/devices/{id}/status`; write one `health_samples` row per poll (`source=poll`) with `online`, `battery_percent`, `signal_strength`; `255` and absent battery → `null`; never-reported `reported_at` epoch handled via `online` gate; `signal_strength` stored as **text verbatim** from `status.attributes.signal_strength.value` (no numeric unit/range is documented — Spec §7), null when absent; default 6h interval; 429 backoff. **Skip ineligible targets:** do not poll devices with `removed_at` set, and do not poll links in `needs_relink` state. **Coordinate token refresh:** obtain the access token via the §19 serialized per-link refresh path, not an independent refresh; on refresh failure mark `needs_relink` and stop polling that link.
- **Test:** `dotnet test Watchdog.Tests --filter FullyQualifiedName~HealthPollingAndChartTests` (add cases: removed device skipped; needs_relink link skipped; refresh coordinated).
- **Deps:** D1, D2 (`removed_at`), L7 (serialized refresh).
- **Ring cite:** `device_discovery/status.md` (`online`, `battery_status.percentage`, 255 sentinel, `reported_at` epoch, `signal_strength.value`). OH#7, OH#24, OH#25 (signal vocabulary).

### Hh2. Dashboard chart queries

- **Files:** `Watchdog.Core/Dashboard/DashboardQueries.cs`, `Watchdog.Api/Controllers/DevicesController.cs`/`HealthController.cs`.
- **Acceptance:** per-device series for battery %, online/offline, and signal strength from stored samples; null battery points excluded from the battery line.
- **Test:** `HealthPollingAndChartTests` chart-query cases.
- **Deps:** Hh1. **Ring cite:** none (reads stored samples).

---

## Phase LA — Live RingApiClient implementation + contract tests

These implement the real `Watchdog.Infrastructure/Ring/RingApiClient.cs` (currently a `NotImplementedException` stub) against the exact verified contracts. Each ships with a **contract test** that drives the client against a stubbed HTTP handler and recorded JSON **fixtures** (captured from the Ring MCP doc examples), with **no real secrets and no live network** — fixtures use placeholder tokens/ids. Base URLs come from config (`RING_API_BASE_URL`, `RING_AUTH_BASE_URL`); nothing hardcoded. These tasks do not create credentials. A method stays behind an `OH#` + `TODO(ring-docs)` only where a field is still unverified.

Shared test harness: a `FakeHttpMessageHandler` returning fixtures under `Watchdog.Tests/Fixtures/ring/`; assert the **request** (method, URL, headers, body encoding) and the **parsed response**.

### LA1. Token exchange + refresh (live)

- **Files:** `RingApiClient.cs` (`ExchangeAuthorizationCodeAsync`, `RefreshTokenAsync`), `RingDtos.cs`, fixtures `token_exchange_ok.json`, `token_refresh_ok.json`.
- **Acceptance:** POST `https://oauth.ring.com/oauth/token` (from config base) with `Content-Type: application/x-www-form-urlencoded`, body `grant_type=authorization_code&code&client_id&client_secret` (and the `refresh_token` variant); client auth is **client_id+secret in the body**, not Basic; parse `access_token/refresh_token/expires_in/scope/token_type`; rotation returns a new refresh token.
- **Test:** new `RingApiClientTokenContractTests` — asserts form-encoded body, no `Authorization` header on the token call, correct parse; `dotnet test Watchdog.Tests --filter FullyQualifiedName~RingApiClientTokenContractTests`.
- **Deps:** H0 (secret-name), B1.
- **Ring cite:** `dev_portal/credentials.md`, `access_tokens.md`, `refresh_tokens.md`, `architecture/app-deployment.md §5.3`.

### LA2. Users/me (live)

- **Files:** `RingApiClient.cs` (account-id lookup), `RingDtos.cs`, fixture `users_me_ok.json`.
- **Acceptance:** `GET https://api.amazonvision.com/v1/users/me` with `Authorization: Bearer <access_token>`; parse the Ring Account ID used for unclaimed-token keying and nonce matching.
- **Test:** `RingApiClientUsersMeContractTests` (Bearer header present; account id parsed).
- **Deps:** LA1. **Ring cite:** `access_tokens.md` (Account ID via `/v1/users/me`).

### LA3. Claim POST + PATCH (live)

- **Files:** `RingApiClient.cs` (claim POST/PATCH), fixtures `claim_post_awaiting.json`, `claim_patch_completed.json`, `claim_post_400_invalid_nonce.json`.
- **Acceptance:** POST `/v1/accounts/me/app-integrations` JSON `{account_identifier, nonce}` → `{status:"awaiting"}`; PATCH JSON `{status:"completed"}` → `{account_identifier,status,updated_at}`; Bearer auth; 400/404 mapped to typed errors; DELETE not implemented for one-way (would be 403).
- **Test:** `RingApiClientClaimContractTests` (request bodies/headers; awaiting→completed; error mapping).
- **Deps:** LA1. **Ring cite:** `app_integrations.md` (POST/PATCH request+response, status lifecycle, DELETE 403).

### LA4. Device discovery (live)

- **Files:** `RingApiClient.cs` (`DiscoverDevicesAsync`), `RingDtos.cs`, fixtures `devices_include_status_capabilities.json`.
- **Acceptance:** `GET /v1/devices?include=status,capabilities` Bearer; parse JSON:API `data[]`+`included`; map `id`/`attributes.name`/`device-status.online`/`device-capabilities.battery_status`; 429 → `RingRateLimitedException` honoring `Retry-After`.
- **Test:** `RingApiClientDiscoveryContractTests` (compound-document parse; power-type derivation; 429 path).
- **Deps:** LA1. **Ring cite:** `device_discovery.md`, `device_discovery/capabilities.md`, `api_reference.md` (100 TPS). OH#19.

### LA5. Device status (live)

- **Files:** `RingApiClient.cs` (`GetDeviceHealthAsync`), `RingDtos.cs`, fixtures `device_status_camera.json`, `device_status_sensor.json`, `device_status_255_sentinel.json`, `device_status_never_reported.json`.
- **Acceptance:** `GET /v1/devices/{id}/status` Bearer; parse `online`, `battery_status.percentage`, `signal_strength.value`, `reported_at`; `255`/absent battery → null; epoch `reported_at` handled; `signal_strength` stored as text (Spec §7).
- **Test:** `RingApiClientStatusContractTests` (each fixture: correct normalization).
- **Deps:** LA1. **Ring cite:** `device_discovery/status.md`. OH#24, OH#25 (signal vocabulary).

---

## Phase R — React screens

### R1. Link screen · R2. Devices screen · R3. Health screen

- **Files:** `client/` (function components + Hooks, TypeScript).
- **Acceptance:** R1 starts/finishes linking and shows link state; R2 lists devices with derived power type + online state; R3 charts battery/online/signal per device; footer shows "independent, not endorsed by Ring"; client authenticates to Watchdog only, never sees Ring tokens.
- **Test:** `cd client && npm test` (and `npm run build`).
- **Deps:** H1 (sessions), L6 (link state), D1 (devices), Hh2 (charts). **Ring cite:** none (client calls Watchdog API only).

---

## Phase S — Schema, security, deploy

### S1. Migration policy — small migration per phase (not one big late migration)

Each schema-changing task owns its **own small migration**, added and applied in the same phase as its entity change, so the schema stays runnable at every step and a migration maps to one coherent change. No single catch-all migration at the end. Applied migrations (`InitialSchema`, `AddRingLinkStates`) are never edited; `WatchdogDbContextModelSnapshot` updates with each add.

Per-phase migrations (named, owned by the task that changes the entity):

| Migration                   | Added in task | Change                                                                                      |
| --------------------------- | ------------- | ------------------------------------------------------------------------------------------- |
| `AddWebhookOutbox`          | W2            | `webhook_outbox` table; confirm `webhook_events.provider_event_id` unique index.            |
| `AddUnclaimedTokenFields`   | L2            | `ring_account_links`: `nonce`, `nonce_time_ms`, `claim_status`, `unclaimed_created_at`.     |
| `AddTokenConcurrencyColumn` | L7            | `ring_account_links` row-version/concurrency column.                                        |
| `AddDeviceRemovedAt`        | D2            | `devices.removed_at`; confirm `(household_id, ring_device_id)` unique index.                |
| `AddHealthSignalStrength`   | Hh1           | `health_samples.signal_strength` (text, nullable); confirm `(device_id, sampled_at)` index. |
| `AddSubscriptionFields`     | W5            | `subscriptions`: `source_id`, `sub_type`, `plan_id`, `expires_at`.                          |

- **Per-migration acceptance:** `dotnet ef migrations add <Name> --project Watchdog.Infrastructure --startup-project Watchdog.Api` then `dotnet ef database update` apply cleanly on local Postgres; snapshot updated; prior migrations untouched; `WatchdogDbContextTests` green.
- **Test (each):** `dotnet ef database update ...` → `dotnet test Watchdog.Tests --filter FullyQualifiedName~WatchdogDbContextTests`
- **Deps:** B2, plus the owning task's entity change. **This task is the policy; the migrations themselves live with W2/L2/L7/D2/Hh1/W5.**
- **Ring cite:** `subscription_activated.md` (subscription fields), `device_discovery/status.md` (signal_strength).

### S2. Security + health endpoints

- **Files:** `Program.cs`, `HealthController.cs`, `.env.example`.
- **Acceptance:** per-household authorization on every data endpoint; rate-limit webhook + auth endpoints; problem-details, no stack traces in prod; `/health/live` + `/health/ready` (DB + migrations) unauthenticated with no secrets; `.env.example` names-only (already clean per `audit.md` §2).
- **Test:** new `SecurityAndHealthEndpointTests`.
- **Deps:** H1, W3. **Ring cite:** `credentials.md` (HTTPS, account isolation), `notifications.md` (HTTPS/TLS1.2+ webhook endpoint).

### S3-DECISION. Choose the staging host (blocker before S3)

- **Type:** decision task — no deploy. Produces a short note in `docs/ring/`.
- **Decide, with each dimension addressed explicitly:**
  - **Cost** — monthly ceiling for staging; free-tier vs paid.
  - **PostgreSQL** — managed Postgres vs self-hosted container; version 16.
  - **HTTPS domain** — a stable public HTTPS hostname for `APP_BASE_URL` (Account Link, Token Exchange, Webhook URLs derive from it; the webhook URL can't be changed via API — OH#23 — so pick a durable host).
  - **Backups** — automated DB backup cadence and retention before any migration.
  - **Rollback** — how to revert a bad deploy (previous image/release) and a bad migration (down-migration or restore).
  - **Logs** — where structured logs go; confirm tokens/secrets/payloads are never logged.
  - **Secret storage** — host secret store for `RING_CLIENT_ID`, `RING_CLIENT_SECRET`, `RING_HMAC_SIGNATURE_KEY`, `DATABASE_URL`, `TOKEN_ENCRYPTION_KEY`, `APP_BASE_URL` (env/secret manager, never in repo).
- **Acceptance:** one host chosen with each dimension answered in a few lines; confirms Section 20 encryption audit (L8) must pass before any real Ring credential is stored there.
- **Deps:** none (decide early). **Blocks:** S3. **Ring cite:** `credentials.md` (secret handling, HTTPS; credentials shared staging/prod), `notifications.md` (webhook URL immutable via API — OH#23).

### S3. Staging deploy

- **Files:** deploy config (host-specific), migrations-on-deploy step.
- **Acceptance:** one API + one Postgres on staging; migrations applied; health endpoints green; Account Link/Token Exchange/Webhook URLs public HTTPS from `APP_BASE_URL`. Staging only; no production; no Ring credentials created until L8 passes. (Spec §21.)
- **Test:** post-deploy `curl /health/ready`; manual L1–L3 live gates.
- **Deps:** S3-DECISION; all feature tasks; L8 (encryption audit) before real credentials.
- **Ring cite:** `notifications.md` (webhook URL immutable via API — OH#23), `credentials.md` (credentials shared across staging/prod).

---

## Phase G — Exit gates

### G-mock. Mock/local gates (no live Ring)

- **M1** discovery idempotency incl. remove/rename (D2). **M2** webhook stored-once + bad-sig 401 + unknown→audit+200 (W2–W5). **M3** health charting incl. null/255/epoch + signal (Hh1–Hh2).
- **Test:** `dotnet test Watchdog.sln -c Debug` green; `cd client && npm test`.
- **Deps:** Phases B/W/L/D/Hh/R/S1–S2.

### G-live. Live staging gates (real account + kit)

- **L1** real OAuth + discovery of Indoor Cam 2nd Gen, Outside Door Sensor 3rd Gen, Battery Doorbell Plus 2nd Gen with correct power type. **L2** real signed webhooks (incl. contact sensor if scope active) stored once. **L3** real battery + online/offline + signal history charts.
- **Test:** manual against staging with the physical kit after S3; record results in `audit.md`.
- **Deps:** S3; live Ring credentials (not created until L8); office-hours confirmations (OH#6, OH#7, OH#20, OH#21, OH#22, OH#23).

---

## Dependency order (summary)

H0 ∥ B1(done) → B2 → (W1 → W2 → {W3,W4,W5}) ∥ (H1-DECISION → H1 → L1 → L2 → {L3,L4} → L5 → L6 → L7; L8 any time after B1) → LA1 → {LA2,LA3,LA4,LA5} → D1 → D2 → Hh1 → Hh2 → R1/R2/R3. Migrations land per-phase (S1 policy) with their owning tasks. S2 after H1/W3. S3-DECISION early → S3 after all feature tasks + L8. Then G-mock → G-live.

Migration order (per S1 policy): `AddWebhookOutbox` (W2) → `AddUnclaimedTokenFields` (L2) → `AddTokenConcurrencyColumn` (L7) → `AddSubscriptionFields` (W5) → `AddDeviceRemovedAt` (D2) → `AddHealthSignalStrength` (Hh1).

## Office-hours follow-through (Dec 15)

- Blocking-with-defaults: OH#6 (scopes), OH#7 (poll interval), OH#20 (request_id presence/stability — gates the §6 fallback), OH#24 (battery sentinels).
- Behind-mock until answered: OH#19 (device power-type field), OH#21 (deletion vs `device_removed`), OH#22 (subscription payloads), OH#23 (webhook URL staging/prod), **OH#25 (new: `signal_strength` value vocabulary — confirm it is categorical, not numeric)**.
- After answers: update `spec.md`, replace affected mocks with live adapter calls (Phase LA), remove matching `TODO(ring-docs)`.

> Note: OH#25 is newly added by this revision. Add it to `docs/ring/office-hours-questions.md` when Task H0 renames/edits that file: _"`device_discovery/status.md` gives `signal_strength.value` as a string example (`good`) with no documented unit or range. Confirm the full value vocabulary and that it is categorical (no dBm/RSSI numeric scale), so Watchdog stores and charts it as text."_
