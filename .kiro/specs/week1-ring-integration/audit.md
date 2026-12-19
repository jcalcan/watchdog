# Week 1 Audit Gate Report

Date: 2026-12-13. Read-only audit. No code changed, no credentials created, no deploy.

## 1. Git state

- **Branch:** `week1-watchdog`
- **Remote:** `origin` → `https://github.com/jcalcan/watchdog.git` (fetch and push)
- **HEAD:** `7d7a862` (even with `origin/week1-watchdog`)
- **Working tree:** clean except untracked `.DS_Store` and untracked `.kiro/specs/` (this spec). Nothing staged, no modified tracked files.
- **Recent history:** FEAT-002 domain+EF, FEAT-003 Ring adapter+mock+OAuth+discovery, FEAT-004 webhook+health, FEAT-005 React dashboard, then the Ring MCP docs commit.

## 2. Secrets — confirmed none tracked

- `git ls-files` secret scan matched only: `.env.example`, `Watchdog.Api/appsettings.json`, `Watchdog.Api/appsettings.Development.json`.
- `appsettings.json` / `appsettings.Development.json` contain only `Logging` and `AllowedHosts` — **no secrets**.
- `.env.example` is **names-only** (`RING_CLIENT_ID`, `RING_CLIENT_SECRET`, `RING_HMAC_SIGNATURE_KEY` (renamed from `RING_WEBHOOK_SECRET` in H0), `DATABASE_URL`, `TOKEN_ENCRYPTION_KEY`, `APP_BASE_URL`, plus optional live-adapter vars) with no values.
- `.gitignore` ignores `.kiro/settings/` (so `mcp.json` with the server URL is not tracked), `bin/`, `obj/`, local toolchain dirs.
- **Verdict: no secrets in source control.**

## 3. Build and test — Gate B1 PASSED (2026-12-13, .NET 8.0.428 installed)

The .NET 8.0.428 SDK was installed and Gate B1 ran clean:

- `dotnet --list-sdks`: `8.0.428`, `10.0.201`, `10.0.203` (all `/usr/local/share/dotnet/sdk`).
- `dotnet --version`: **8.0.428** (selected per `global.json`).
- `dotnet restore Watchdog.sln`: exit 0, all 4 projects restored. One benign advisory: "An issue was encountered verifying workloads" (workload-manifest check, unrelated to the build).
- `dotnet build Watchdog.sln -c Debug --nologo`: **Build succeeded, 0 Warning(s), 0 Error(s)**, exit 0.
- `dotnet test Watchdog.sln -c Debug --nologo`: **Passed 24, Failed 0, Skipped 0, Total 24**, ~4s, exit 0.

No code, `global.json`, target frameworks, or tests were edited. The Section 4 statuses (source inspection) are now corroborated by a green build and a fully passing test run.

## 4. Implemented / partial / stub status for every spec Section 2 file

Evidence basis: line counts, control-flow reading, and `TODO(ring-docs)`/`placeholder`/`NotImplementedException` markers. Legend: **Implemented** = real logic present and unit-tested or testable; **Partial** = real logic but a named Week-1 gap; **Stub** = intentionally throws/returns placeholder pending Ring docs.

### Domain entities (`Watchdog.Core/Domain/`)

| File                                    | Lines | Status                    | Evidence                                                                                                                                                                                                                  |
| --------------------------------------- | ----- | ------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Household.cs`                          | 18    | Implemented               | id + created_at only.                                                                                                                                                                                                     |
| `RingAccountLink.cs`                    | 46    | **Partial**               | Has encrypted tokens, expiry, state. Missing unclaimed-token lifecycle fields (nonce/time/created_at/claim status) called out in revised tasks. `account_identifier` field comment notes it's a neutral placeholder name. |
| `Device.cs`                             | 35    | **Partial**               | Has `ring_device_id`, name, last_online_state, last_seen_at. `kind`/`power_type` present as Watchdog-derived; no reconciliation for removed/renamed devices.                                                              |
| `WebhookEvent.cs`                       | 40    | Implemented               | provider_event_id, event_type, device_id, received_at, raw_payload_hash, processed_at.                                                                                                                                    |
| `HealthSample.cs`                       | 26    | **Partial**               | online_state, battery_percent (nullable), source. **No `signal_strength` field** (required task below).                                                                                                                   |
| `Alert.cs`                              | 31    | Implemented               | household/device/webhook_event refs, score, reason_codes.                                                                                                                                                                 |
| `IncidentPacket.cs` / `IncidentItem.cs` | 26/28 | Implemented (schema only) | No Week-1 behavior; media ref is a neutral placeholder name.                                                                                                                                                              |
| `Subscription.cs`                       | 30    | **Partial**               | plan/status/price_cents/current_period_end/founding_offer present. Missing fields from verified `subscription_activated` payload (`source_id`, `sub_type`, `plan_id`, `expires_at`, covered device list).                 |
| `RingLinkState.cs`                      | 26    | Implemented               | includes `needs_relink`.                                                                                                                                                                                                  |
| `Enums.cs`                              | 26    | Implemented               | incl. `HealthSampleSource { Webhook, Poll }`.                                                                                                                                                                             |

### Core services

| File                                   | Lines | Status                  | Evidence                                                                                                                                                                                                                                                                                                                                                                                                                                                                                               |
| -------------------------------------- | ----- | ----------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `Ring/IRingApiClient.cs`               | 56    | Implemented (interface) | 4 methods; each carries a `TODO(ring-docs)` for the live detail.                                                                                                                                                                                                                                                                                                                                                                                                                                       |
| `Linking/AccountLinkingService.cs`     | 210   | **Partial**             | Nonce compute/match and POST→PATCH orchestration present. Authorize/token URL + required scopes are `TODO(ring-docs)` placeholders (lines ~181–194). No unclaimed-token expiry/cleanup, no nonce-replay guard, no concurrent-claim guard.                                                                                                                                                                                                                                                              |
| `Discovery/DeviceDiscoveryService.cs`  | 85    | **Partial**             | Upsert by `(household_id, ring_device_id)`; power-type derivation present. No reconciliation of devices removed from or renamed in Ring.                                                                                                                                                                                                                                                                                                                                                               |
| `Webhooks/WebhookProcessingService.cs` | 233   | **Partial**             | Strong: idempotent insert on provider_event_id, side effects only on first insert, out-of-order online/offline guard, one-alert-per-event. Gaps: **side effects share the same store call, no transactional outbox**; `DeriveProviderEventId` is a documented fallback pending `meta.request_id` confirmation; unknown device → stores event but this is not yet a defined "minimal audit row + no downstream action" contract; no account/device ownership validation against the delivering account. |
| `Webhooks/WebhookSignatureVerifier.cs` | 120   | Implemented             | Raw-body HMAC, UTF-8 key, constant-time compare, `sha256=` prefix tolerance, fails closed. Algorithm/header/encoding are config placeholders pending docs.                                                                                                                                                                                                                                                                                                                                             |
| `Health/HealthPollingService.cs`       | 105   | **Partial**             | Polls status, writes samples. Needs 255/absent→null and epoch-sentinel handling verified; **signal_strength not captured**.                                                                                                                                                                                                                                                                                                                                                                            |

### Infrastructure

| File                                   | Lines  | Status               | Evidence                                                                                            |
| -------------------------------------- | ------ | -------------------- | --------------------------------------------------------------------------------------------------- |
| `Persistence/WatchdogDbContext.cs`     | 49     | Implemented          | DbSets + conventions. Index/field changes below need a new migration.                               |
| `Security/AesTokenProtector.cs`        | ~230   | **Implemented (L8)** | AES-256-GCM authenticated encryption, now versioned for rotation. See §7 for the full L8 finding.   |
| `Health/HealthPollingHostedService.cs` | 68     | Implemented          | Interval-driven background poll.                                                                    |
| `SystemClock.cs`                       | 9      | Implemented          | `IClock` → UtcNow.                                                                                  |
| `Ring/RingApiClient.cs`                | (live) | **Stub**             | All 4 methods throw `NotImplementedException` naming the needed doc. Mock is registered by default. |
| `Ring/MockRingApiClient.cs`            | (mock) | Implemented (mock)   | Default adapter so app runs/tests pass without live Ring.                                           |

### API controllers (`Watchdog.Api/Controllers/`)

| File                       | Lines | Status      | Evidence                                                                                                                                                                                                                                                                                                              |
| -------------------------- | ----- | ----------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `RingAuthController.cs`    | 127   | **Partial** | Token-exchange + link endpoints present. No CSRF/state protection, no session, no real household creation (demo shim).                                                                                                                                                                                                |
| `RingWebhookController.cs` | 103   | **Partial** | Correct raw-body-first → verify → 401-on-mismatch → process order. Gaps: **synchronous processing inside the request** (not "200 fast, process async" via outbox); attributes every delivery to one **configured demo household** (`DemoHouseholdOptions`) — no per-delivery account routing or ownership validation. |
| `DevicesController.cs`     | 84    | Implemented | Returns household devices.                                                                                                                                                                                                                                                                                            |
| `HealthController.cs`      | 59    | **Partial** | Health endpoints present; confirm `/health/ready` checks DB + migrations and is unauthenticated with no secrets.                                                                                                                                                                                                      |

### Tests (`Watchdog.Tests/`) — executed, 24 passed (Gate B1)

`RingWebhookEndpointTests` (179), `AccountLinkingServiceTests` (121), `WatchdogDbContextTests` (100), `HealthPollingAndChartTests` (109), `WebhookSignatureVerifierTests` (64), `DeviceDiscoveryServiceTests` (82), `AesTokenProtectorTests` (54), plus support fakes (`FakeClock`, `FakeRingApiClient`, `TestTokenProtector`, `WebhookTestFactory`, `SqliteDbContextFixture`) and `SmokeTests`. Note: DB tests use a **SQLite** fixture, not PostgreSQL — a local-PostgreSQL test task is added so Npgsql-specific behavior (unique-index violation mapping, `timestamptz`) is exercised on the real provider.

### Migrations

`20261211045001_InitialSchema`, `20261211045704_AddRingLinkStates`. Schema changes required by the new tasks (signal_strength, subscription fields, unclaimed-token fields, outbox table, any index changes) need a **new migration**; do not edit applied ones.

## 5. Document path rename (approved housekeeping)

The Ring docs will move to the shorter paths referenced throughout the plan:

- `.kiro/docs/ring/watchdog-office-hours-questions-dec15.md` → `docs/ring/office-hours-questions.md`
- `.kiro/docs/ring/watchdog-week1-ring-mcp-verification-dec13.md` → `docs/ring/week1-mcp-verification.md`

This is approved as housekeeping and is scheduled in tasks.md Task H0 (with the other repo-hygiene changes: track `.kiro/settings/mcp.json`, ignore `.DS_Store`, track `.kiro/specs`, rename `RING_WEBHOOK_SECRET` → `RING_HMAC_SIGNATURE_KEY`). spec.md and tasks.md now reference the new `docs/ring/...` paths; the rename executes in H0.

## 6. Gate conclusion

- Secrets: clean. ✓
- Git/branch/remote: captured. ✓
- Build: **succeeded, 0 warnings, 0 errors** (Gate B1). ✓
- Tests: **24 passed, 0 failed, 0 skipped** (Gate B1). ✓
- Per-file status: captured with evidence above, corroborated by the green build+test. ✓

Gate B1 is satisfied. No exit gate (M1–M3 / L1–L3) is claimed yet — those require the feature work and, for live gates, the physical kit and staging.

## 7. L8 — Token encryption audit (2026-12-15)

### Finding (as inspected, before changes)
`AesTokenProtector` already used **authenticated encryption**: AES-256-GCM via `System.Security.Cryptography.AesGcm`.
- **Mode:** AES-256-GCM (AEAD). Not CBC, not ECB.
- **IV/nonce:** a fresh 12-byte (96-bit) nonce from `RandomNumberGenerator.GetBytes` per encryption; stored alongside the ciphertext. Non-deterministic output (verified by test).
- **Authentication:** 128-bit GCM tag; `AesGcm.Decrypt` throws `AuthenticationTagMismatchException` (a `CryptographicException`) on any tampering. Confirmed.
- **Key derivation:** none — the key is used directly. The 32-byte key comes from `TOKEN_ENCRYPTION_KEY` (Base64 or 64-hex), validated to exactly 32 bytes, fail-fast if absent. No hardcoded fallback.
- **Layout (old):** `nonce(12) | tag(16) | ciphertext`, Base64.

So the "replace if unauthenticated" branch of L8 was **not needed** — it was already AEAD.

### Gap and change made
The only missing L8 requirement was **key versioning for rotation**. Implemented:
- New self-describing layout: `version(1) | keyId(4, big-endian) | nonce(12) | tag(16) | ciphertext`, Base64. Version byte = 2.
- Multiple keys supported, each with an integer id; encryption uses the ACTIVE (newest) key; decryption selects the key by the embedded id, so after rotating in a new active key, tokens written under older keys still decrypt.
- `FromConfiguredKey` (single active key, id 1) retained for the common case; `FromConfiguredKeys(map, activeKeyId)` added for rotation. A ciphertext whose key id is not configured fails closed (`CryptographicException`), never a silent wrong-plaintext.
- Safe to introduce now: no real Ring token ciphertext exists yet, so there is nothing to migrate.

### Tests (all pass)
Round trip; tampered ciphertext body rejected; tampered tag rejected; wrong key rejected; unique nonce across 200 encryptions; missing key fails fast; rotated key still decrypts old ciphertext and new writes use the new key id; a retired key id cannot be decrypted.

### Verdict
Authenticated encryption confirmed and hardened with versioned rotation. Real Ring tokens may be stored once credentials exist (still gated on no-credentials-this-run).
