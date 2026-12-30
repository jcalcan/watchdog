# Production configuration checklist — Watchdog

Independent project, not endorsed by Ring. Nothing in this checklist has
been executed: no DNS, Ring portal, Render, or spending change is made by
this document. Juan approves each step before it happens.

## 1. Domain decision (decided Dec 25, 2026)

**Juan decided Dec 25, 2026: root domain app.** Production runs at
`https://watchdogalerts.app` (bought by Juan Dec 25, 2026). Public
Appstore name is **Watchdog**. Old `watchdogforring.com` is staging/email
only, never listing, website, support, privacy, or terms URL. No Shay
exception will be requested. SES identity for `watchdogalerts.app` still
must be created and verified before production sending from
`login@watchdogalerts.app`. The root serves
the landing page signed-out, the dashboard/PWA signed-in, and
`/privacy`, `/terms`, `/support`, `/signin`, the API, and webhooks from
one origin and one Render service. The `app.` subdomain option was
considered and rejected for launch: it would split PWA origin, cookies,
and Ring URLs across hosts for no launch benefit. Revisit only if
marketing later needs a separate host. Add `www.watchdogalerts.app`
as a redirect to the root.

Setup steps once Juan approves production spend (none executed yet):
create SES identity plus DKIM/SPF/DMARC for `watchdogalerts.app`,
create `support@watchdogalerts.app` mailbox/alias, create the separate
production Render service and database (section 2),
add `watchdogalerts.app` and `www.watchdogalerts.app` as custom
domains there, publish the DNS records Render specifies at the
registrar, verify TLS, set `APP_BASE_URL=https://watchdogalerts.app`,
then enter the Ring production URLs below and validate.

Ring production URLs (root domain):

- Account Link: `https://watchdogalerts.app/ring/link`
- App Homepage: `https://watchdogalerts.app/`
- Token Exchange: `https://watchdogalerts.app/auth/ring/token-exchange`
- Webhook: `https://watchdogalerts.app/webhooks/ring`
- Website: `https://watchdogalerts.app/`
- Support: `https://watchdogalerts.app/support`
- Privacy: `https://watchdogalerts.app/privacy`
- Terms: `https://watchdogalerts.app/terms`

Changing Account Link, App Homepage, or Token Exchange URL in the Ring
portal requires re-validation of that environment. Webhook URL changes do
not. Validate production settings before certification submission.

## 2. Render production service

Create a **separate** production service and database. Do not promote
staging in place: staging keeps its own Ring staging settings, test users,
and data.

- Web service: Docker, same `Dockerfile`, branch to be decided (release
  branch or `week1-watchdog`), `healthCheckPath: /health/live`,
  autoDeploy **off** until first production deploy is verified by hand.
- Sizing: staging Starter (512 MB) OOMed once from a media query bug, fixed
  in `3662408`/`f0706c6`, memory then ~25-30%. Production start: one size
  up from Starter for headroom under real webhook/media load, or Starter
  with memory alerting and a same-day upgrade path. Juan decides with
  current Render pricing in front of him. No price is quoted here because
  pricing must be rechecked at purchase time.
- Database: separate Render PostgreSQL. Object storage is implemented
  and live on staging (section 7), so production disk holds metadata,
  alerts, and health history only; start small (staging DB was raised
  1 GB to 5 GB on Dec 22, 2026 after bytea clips filled it, and Render
  storage cannot shrink). Keep media in S3 from day one in production.
- Custom domain + TLS in Render, then DNS records at the registrar.
  Verify HTTPS, HSTS header, and that `APP_BASE_URL` matches the public
  origin exactly.
- Keep staging running for Ring staging validation and pre-release tests.

## 3. Environment variables (names only)

Same names as staging (`render.yaml`, `.env.example`). Production values
are **new** secrets, never copies of staging values where separation is
possible.

| Name | Production note |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `DATABASE_URL` | Wired from production DB |
| `WATCHDOG_APPLY_MIGRATIONS` | `true` first boot only, then `false` |
| `Ring__UseLive` | `true` (mock refused in Production) |
| `TOKEN_ENCRYPTION_KEY` (+ `_ACTIVE_ID`, prior keys) | New production key, versioned rotation wired |
| `RING_CLIENT_ID` / `RING_CLIENT_SECRET` / `RING_HMAC_SIGNATURE_KEY` | Same Ring app credentials; staging/production differ by portal endpoint settings, not credentials |
| `RING_API_BASE_URL` / `RING_AUTH_BASE_URL` | Ring API / OAuth bases |
| `RING_USER_AGENT` / `RING_HARDWARE_ID` | WAF-required, stable values, 406 if missing |
| `APP_BASE_URL` | `https://watchdogalerts.app` (root domain, decided Dec 25, 2026) |
| `EMAIL_PROVIDER` | `ses` |
| `AWS_REGION` / `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` | Least-privilege SES send-only IAM user, separate key from staging |
| `EMAIL_FROM_ADDRESS` / `EMAIL_FROM_NAME` | `login@watchdogalerts.app`, display name decided by Juan |
| `VAPID_PUBLIC_KEY` / `VAPID_PRIVATE_KEY` / `VAPID_SUBJECT` | **New** production key pair; rotating later invalidates subscriptions, generate once |
| `VAULT_MEDIA_ENABLED` / `VAULT_CLIP_DURATION_SECONDS` / `VAULT_MAX_SNAPSHOT_BYTES` / `VAULT_MAX_CLIP_BYTES` / `VAULT_MEDIA_RETENTION_DAYS` | Defaults 30s, 5 MiB, 50 MiB, 90 days unless Juan changes retention |
| `VAULT_STORAGE_PROVIDER` / `VAULT_S3_BUCKET` / `VAULT_S3_REGION` / `VAULT_S3_ACCESS_KEY_ID` / `VAULT_S3_SECRET_ACCESS_KEY` | `s3` with a NEW private production bucket and bucket-scoped IAM user, separate from staging and from SES keys. Optional `VAULT_S3_ENDPOINT` (R2), `VAULT_S3_PREFIX`, `VAULT_S3_FORCE_PATH_STYLE` |
| `BETA_INVITE_ONLY` / `BETA_ADMIN_EMAILS` / `BETA_MAX_INVITES` / `BETA_INVITE_LIFETIME_DAYS` | Beta gate. Production launch decision: invite-only off for public signup, or keep on for a staged rollout. Admin emails are Juan's only |
| `HealthPolling__IntervalHours` | Optional, default 6. Immediate poll after discovery/refresh already covers new devices |
| `Webhook__SignatureHeader` / `Webhook__HmacAlgorithm` / `Webhook__SignatureEncoding` | Optional overrides, confirmed defaults `X-Signature` / HMACSHA256 / hex. Leave unset unless Ring changes them |
| `TOKEN_ENCRYPTION_KEY_ACTIVE_ID` / `TOKEN_ENCRYPTION_KEY_<id>` | Rotation: active key id plus prior keys kept for decrypt only |
| `Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command` | `Warning` |

Fail-closed startup already enforced: no mock Ring in Production, no
missing Ring vars, no missing email provider, migrations failure exits.

## 4. Backups and restore

- [ ] Confirm Render automated daily backups on the production DB and
      their retention for the chosen plan.
- [ ] Manual `pg_dump` before first production migration and before any
      destructive migration.
- [ ] Restore drill on a scratch DB before launch: restore, boot a
      throwaway instance, `/health/ready` 200, spot-check a household,
      alerts, and one Vault media row. Record date and result here.
- [ ] Decide backup retention vs the 90-day media retention promise:
      backups containing media bytes must age out on a stated schedule or
      the privacy policy must say so.

## 5. Migrations and deploys

- [ ] Additive migrations only where possible; destructive changes get a
      backup plus a rollback note in the PR/commit.
- [ ] Deploy order: push, manual Render deploy, watch logs for migration
      line, `/health/live`, `/health/ready`, sign-in code email, one test
      webhook/alert, Vault detail.
- [ ] Rollback: Render Deploys, last known-good. Schema rollback is a DB
      restore, not an image rollback; say so in the incident note.
- [ ] Never deploy during Ring certification review without telling the
      reviewer if behavior changes.

## 6. Email, push, Ring endpoints

- SES: domain identity verified, DKIM/SPF/DMARC published, production
  access granted, send-only IAM policy pinned to
  `login@watchdogalerts.app`. Create `support@watchdogalerts.app`
  mailbox or alias before the support page goes public; the page already
  publishes that address. Decide who reads it and response-time promise.
- VAPID: generate production pair once, store private key only in Render.
  Test iOS Home Screen install, Android install, desktop push.
- Ring portal production tab: enter the root-domain production URLs from section 1, save,
  run Validate account linking, link a real account end to end, trigger
  motion/sensor/doorbell, confirm webhook, alert, push, Vault media.
- Scopes stay minimal: Cameras and Doorbells on, Contact Sensors on,
  two-way talk and everything else off. After certification scopes can be
  added but not removed without Ring Support.

## 7. Media object storage migration (before scale)

Implemented and **live on staging since Dec 23, 2026** (bucket
`watchdog-vault-staging`, us-east-1, private, bucket-scoped IAM policy
`watchdog-vault-staging-access`, motion snapshot/clip and bytea backfill
proven, no S3 errors). Private S3/R2 bucket behind
`IVaultMediaObjectStore`, metadata/hash/status stays in PostgreSQL,
served only through the authenticated household endpoint (no public or
pre-signed URLs), resumable SHA-256-verified bytea backfill, retention
and account deletion remove objects. Production still needs its **own**
bucket + scoped IAM user + `VAULT_STORAGE_PROVIDER=s3` + `VAULT_S3_*`
env vars and a 90-day lifecycle rule as a backstop; exact steps, bucket
policy, CORS (none), and cost notes are in
`docs/production/vault-object-storage.md`. Privacy policy now names
Amazon S3 as a service provider.

## 8. Monitoring and alerts

- [ ] External uptime check on `/health/live` and `/health/ready` with
      alert to Juan (email at minimum).
- [ ] Render memory/CPU alerts; OOM email was the first signal last time.
- [ ] Log review habit: webhook receipt failures, token refresh failures,
      push failures, SES bounces/complaints, media unavailable rate.
- [ ] Weekly check: DB disk growth vs media retention, backup success,
      certificate/domain expiry, SES quota.
- [ ] Status communication: support page note template for outages.

## 9. Security review status

Already in code: HMAC webhook verification, encrypted Ring tokens
(AES-256-GCM, versioned keys), hashed sign-in/session tokens, CSRF on
state-changing endpoints, rate limits on auth and webhook, household
scoping on data endpoints, security headers (CSP, frame denial, nosniff,
referrer, permissions, HSTS outside Development), no CORS (single
origin), problem-details errors without stack traces, secrets names-only
in blueprint.

Open before launch:

- [x] Self-service account deletion and full data export, live since
      Dec 22, 2026. Throwaway-account live test still owed.
- [ ] Dependency and container image vulnerability scan in CI.
- [ ] Penetration sanity pass: IDOR on Vault/media/devices, auth rate
      limits, webhook replay, session fixation.
- [ ] Incident response note: who rotates which secret, in what order
      (staging runbook already documents rotation).
- [ ] Legal review of privacy/terms and the effective date placeholder.
      Terms now state the same 90-day media retention as Privacy, and
      Health Guardian copy states the Ring camera battery/signal limit
      (both fixed Dec 25, 2026).
