# Render staging deployment — Watchdog for Ring

Independent project, not endorsed by Ring. This is the **staging** runbook. Do
not create the account, add payment, or deploy until explicitly approved. Nothing
here creates Ring credentials or makes live Ring calls.

## What gets deployed

- **One Docker web service** (`watchdog-staging`): the .NET 8 API that also serves
  the built React client from `wwwroot` (one origin, no CORS hop).
- **One Render PostgreSQL** (`watchdog-staging-db`, `basic-256mb`, 1 GB disk).
- Blueprint: `render.yaml` at the repo root. Image: `Dockerfile` at the repo root.

## Exact setup steps

1. **Push the branch** (already done): `week1-watchdog` with `render.yaml` + `Dockerfile`.
2. In Render: **New → Blueprint**, point it at this repo, select branch
   `week1-watchdog`. Render reads `render.yaml` and proposes the web service +
   database. Review and create.
3. Render provisions the Postgres and injects `DATABASE_URL` into the web service
   automatically (via `fromDatabase`).
4. **Set the secret env vars** (declared `sync: false`, so Render prompts for them).
   Set values only in the dashboard — never in git:
   - `TOKEN_ENCRYPTION_KEY` — 32-byte key, Base64 or 64-hex. Generate:
     `openssl rand -base64 32`.
   - `RING_CLIENT_ID`, `RING_CLIENT_SECRET`, `RING_HMAC_SIGNATURE_KEY` — from the
     Ring Developer Portal (do NOT create these as part of this task).
   - `RING_API_BASE_URL`, `RING_AUTH_BASE_URL` — the Ring API / OAuth bases.
   - `RING_USER_AGENT`, `RING_HARDWARE_ID` — **required by Ring's WAF on every
     request** (a missing `User-Agent`/`Hardware_Id` returns 406 Not Acceptable;
     see `error_handling.md`). Optional in config (the app falls back to safe
     defaults), but set them to your `AppName/version` and a stable UUID so the
     WAF sees stable, identifiable traffic. If 406 persists even with these set,
     the cause is a datacenter/cloud egress IP block — open a Ring support ticket
     with the static egress IP (not fixable in code).
   - `APP_BASE_URL` — the public `https://watchdog-staging-….onrender.com` URL
     (set after the service gets its URL; redeploy to apply).
   - Email (Amazon SES): `EMAIL_PROVIDER=ses`, `AWS_REGION=us-east-1`,
     `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`,
     `EMAIL_FROM_ADDRESS=login@watchdogforring.com` (covered by the verified
     `watchdogforring.com` domain identity; DKIM must finish publishing),
     `EMAIL_FROM_NAME` (e.g. `Watchdog`). **Production refuses to start if
     `EMAIL_PROVIDER` is set but required SES config is missing**, and refuses to
     start with no provider at all. Do NOT create the AWS account/keys as part of
     this task. See the IAM policy below.
5. **First boot runs migrations.** `WATCHDOG_APPLY_MIGRATIONS=true` is set in the
   blueprint, so the first start applies EF migrations (logged; the process exits
   non-zero if they fail). After the first successful boot, **set it to `false`**
   in the dashboard so later boots don't re-run migrations.
6. **Verify** `GET /health/live` → 200 and `GET /health/ready` → 200 (ready means
   DB reachable + migrations current).
7. Leave **autoDeploy off** (`render.yaml` sets `autoDeploy: false`) until staging
   is verified; deploy manually from the dashboard.

## Required env var names (values set in the dashboard, never in git)

| Name                                          | Purpose                                 | Secret            |
| --------------------------------------------- | --------------------------------------- | ----------------- |
| `ASPNETCORE_ENVIRONMENT`                      | `Production`                            | no (in blueprint) |
| `DATABASE_URL`                                | Postgres connection (wired from the DB) | managed           |
| `WATCHDOG_APPLY_MIGRATIONS`                   | `true` first boot, then `false`         | no                |
| `Ring__UseLive`                               | `true` (mock refused in Production)     | no (in blueprint) |
| `TOKEN_ENCRYPTION_KEY`                        | at-rest token encryption key            | **yes**           |
| `RING_CLIENT_ID` / `RING_CLIENT_SECRET`       | Ring OAuth client creds                 | **yes**           |
| `RING_HMAC_SIGNATURE_KEY`                     | webhook + nonce HMAC key                | **yes**           |
| `RING_API_BASE_URL` / `RING_AUTH_BASE_URL`    | Ring API / OAuth bases                  | yes               |
| `RING_USER_AGENT` / `RING_HARDWARE_ID`        | WAF-required headers (406 if missing)   | no (safe default) |
| `APP_BASE_URL`                                | public HTTPS URL of this service        | yes               |
| `EMAIL_PROVIDER`                              | `ses`                                   | no                |
| `AWS_REGION`                                  | SES region (read by the AWS SDK)        | no                |
| `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` | least-privilege SES IAM user            | **yes**           |
| `EMAIL_FROM_ADDRESS` / `EMAIL_FROM_NAME`      | verified SES From identity + name       | yes               |
| `VAPID_PUBLIC_KEY` / `VAPID_PRIVATE_KEY`      | Web Push VAPID key pair (optional)      | private: **yes**  |
| `VAPID_SUBJECT`                               | `mailto:`/`https:` contact (optional)   | no                |
| `VAULT_MEDIA_ENABLED`                         | Vault media capture on/off (optional)   | no                |
| `VAULT_CLIP_DURATION_SECONDS`                 | clip seconds from event (default 30)    | no                |
| `VAULT_MAX_SNAPSHOT_BYTES`                    | snapshot cap (default 5 MiB)            | no                |
| `VAULT_MAX_CLIP_BYTES`                        | clip cap (default 50 MiB)               | no                |
| `VAULT_MEDIA_RETENTION_DAYS`                  | stored-byte retention (default 90)      | no                |
| `VAULT_STORAGE_PROVIDER`                      | `database` (default) or `s3`            | no                |
| `VAULT_S3_BUCKET` / `VAULT_S3_ENDPOINT` / `VAULT_S3_REGION` | private bucket (R2 endpoint / AWS region) | no |
| `VAULT_S3_ACCESS_KEY_ID` / `VAULT_S3_SECRET_ACCESS_KEY` | bucket-scoped Vault key pair | **yes** |

### Least-privilege SES IAM policy (watchdogforring.com — no account/keys created here)

Concrete values for this deployment:

- Region: **us-east-1**
- Verified identity: the **domain** `watchdogforring.com` (DKIM being published)
- From address: **login@watchdogforring.com** (covered by the domain identity)

Attach this policy to a dedicated IAM user whose keys become
`AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY`. It allows SESv2 `SendEmail` only,
restricted to the `watchdogforring.com` identity, and the `FromAddress`
condition pins the exact sender to `login@watchdogforring.com`. Replace
`<account-id>` with the AWS account number.

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Sid": "WatchdogSesSendFromLoginIdentityOnly",
      "Effect": "Allow",
      "Action": "ses:SendEmail",
      "Resource": "arn:aws:ses:us-east-1:<account-id>:identity/watchdogforring.com",
      "Condition": {
        "StringEquals": {
          "ses:FromAddress": "login@watchdogforring.com"
        }
      }
    }
  ]
}
```

Notes: `ses:SendEmail` is the SESv2 send action. Scoping `Resource` to the
`identity/watchdogforring.com` ARN limits the key to the verified domain, and the
`ses:FromAddress` condition narrows it to the one login address. Do not broaden
to `ses:SendRawEmail` or `*`. The domain must finish DKIM verification, and the
account must be out of the SES sandbox to email arbitrary recipients (in the
sandbox, each recipient must also be verified). `EMAIL_FROM_ADDRESS` must be set
to `login@watchdogforring.com` and `AWS_REGION` to `us-east-1`.

### Web Push (VAPID) setup

Optional. Without these vars the dashboard shows push unavailable and email
alerts keep working. Generate ONE key pair once (rotating invalidates existing
subscriptions), e.g. `npx web-push generate-vapid-keys`, then set in Render:
`VAPID_PUBLIC_KEY`, `VAPID_PRIVATE_KEY` (secret, never commit), and
`VAPID_SUBJECT=mailto:you@example.com`. Redeploy, then enable phone alerts in
dashboard Notification settings. iOS Safari requires adding Watchdog to the
Home Screen first.

### Incident Vault media

Camera/doorbell `motion_detected` (except `glass_break`) and `button_press`
incidents enqueue one JPEG snapshot and one MP4 clip per incident group/device.
Sensor-only incidents remain timeline-only. The background fetcher uses the
official Ring media download endpoints server-side, follows the pre-signed
redirect without forwarding the Ring Authorization header, retries the unchanged
request on `416`/`425` with capped backoff until about two minutes after the
requested clip range ends, and records only a safe unavailable-reason category.
Ring tokens and pre-signed URLs are never stored, logged, or sent to clients.

Staging stores bytes in PostgreSQL `incident_media.data` (`bytea`) with the caps
and retention above until object storage is configured. Watch the 1 GB staging
database: a 30-second clip can be several MB. S3-compatible object storage
(AWS S3 / Cloudflare R2) is implemented behind `IVaultMediaObjectStore` and
turns on with `VAULT_STORAGE_PROVIDER=s3` + `VAULT_S3_*` env vars; existing
bytea rows backfill gradually with SHA-256 verification. Reads stay on the
authenticated household endpoint with no public/pre-signed URLs. Setup steps:
`docs/production/vault-object-storage.md`. Report ZIPs and media downloads
require the signed-in household session; there is no public share link.

## Expected monthly cost (staging, approximate — confirm current Render pricing)

- Web service, **Starter** plan: ~$7/month.
- PostgreSQL, **basic-256mb** with 1 GB storage: ~$6/month (plus any storage
  overage; 1 GB is within the base for staging).
- **Rough total: ~$13/month.** These are estimates; verify against Render's
  current price list before committing spend.

## Rollback

- **Bad deploy:** in the Render dashboard, open the service → **Deploys** → pick
  the last known-good deploy → **Rollback**. Because `autoDeploy: false`, a bad
  push does not auto-release; you promote deploys manually.
- **Bad migration:** migrations run only when `WATCHDOG_APPLY_MIGRATIONS=true`.
  If a migration is bad, set it back to `false`, roll the service back to the
  previous image, and restore the database from a backup (below) if the schema
  change was destructive. Prefer additive migrations; back up before any
  destructive change.

## Logs

- Render dashboard → the service → **Logs** (live tail). Structured logs from the
  app include the migration log line (`WATCHDOG_APPLY_MIGRATIONS=true: applying…`)
  and health/poll activity. The app never logs tokens, secrets, or full webhook
  payloads.

## Database backup and restore check

- Render Postgres takes **automated daily backups** (retention depends on plan;
  verify in the dashboard → the database → **Backups**).
- **Manual backup before a risky change:**
  `pg_dump "$DATABASE_URL" > watchdog-staging-$(date +%F).sql`
  (run from a machine with network access to the DB; use the external connection
  string Render provides).
- **Restore check (do this once on staging to prove backups work):**
  1. Create a scratch database (or a second Render DB).
  2. `psql "$SCRATCH_URL" < watchdog-staging-YYYY-MM-DD.sql`.
  3. Point a throwaway app instance at `$SCRATCH_URL`, confirm `/health/ready` is
     200 and the data is present. Tear the scratch DB down afterward.

## Secret rotation

- **Token encryption key** (`TOKEN_ENCRYPTION_KEY`): versioned rotation is wired.
  To rotate: set the new key as `TOKEN_ENCRYPTION_KEY`, bump
  `TOKEN_ENCRYPTION_KEY_ACTIVE_ID` to the new id, and keep the previous key as
  `TOKEN_ENCRYPTION_KEY_<old-id>` so existing ciphertext still decrypts. New
  tokens use the active key; old tokens re-encrypt to the active key on their
  next refresh. Remove the old key only after all tokens have rotated.
- **Ring client secret / HMAC key**: rotate in the Ring Developer Portal, then
  update `RING_CLIENT_SECRET` / `RING_HMAC_SIGNATURE_KEY` in the dashboard and
  redeploy. Old webhooks/links may need re-verification after an HMAC rotation.
- **SES IAM keys**: rotate the IAM access key in AWS, update `AWS_ACCESS_KEY_ID` /
  `AWS_SECRET_ACCESS_KEY` in the dashboard, redeploy; delete the old key after.
- After any rotation, confirm `/health/ready` is 200 and a sign-in magic link
  still sends.

## Guardrails (enforced in code)

- Production **refuses to start** with the mock Ring client (`Ring__UseLive` must
  be `true` outside Development).
- Production **refuses to start** if no real `IEmailSender` is configured.
- `/health/ready` returns 503 if the DB is unreachable or migrations are pending.
- Secret env vars are `sync: false` in the blueprint — never committed.
