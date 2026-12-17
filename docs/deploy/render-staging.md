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
   - `APP_BASE_URL` — the public `https://watchdog-staging-….onrender.com` URL
     (set after the service gets its URL; redeploy to apply).
   - `EMAIL_PROVIDER`, `EMAIL_API_KEY`, `EMAIL_FROM_ADDRESS`, `EMAIL_FROM_NAME` —
     the transactional email provider (none chosen yet; a real `IEmailSender`
     that reads these is added in a later task). **Production refuses to start
     without a real email sender configured.**
5. **First boot runs migrations.** `WATCHDOG_APPLY_MIGRATIONS=true` is set in the
   blueprint, so the first start applies EF migrations (logged; the process exits
   non-zero if they fail). After the first successful boot, **set it to `false`**
   in the dashboard so later boots don't re-run migrations.
6. **Verify** `GET /health/live` → 200 and `GET /health/ready` → 200 (ready means
   DB reachable + migrations current).
7. Leave **autoDeploy off** (`render.yaml` sets `autoDeploy: false`) until staging
   is verified; deploy manually from the dashboard.

## Required env var names (values set in the dashboard, never in git)

| Name | Purpose | Secret |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` | no (in blueprint) |
| `DATABASE_URL` | Postgres connection (wired from the DB) | managed |
| `WATCHDOG_APPLY_MIGRATIONS` | `true` first boot, then `false` | no |
| `Ring__UseLive` | `true` (mock refused in Production) | no (in blueprint) |
| `TOKEN_ENCRYPTION_KEY` | at-rest token encryption key | **yes** |
| `RING_CLIENT_ID` / `RING_CLIENT_SECRET` | Ring OAuth client creds | **yes** |
| `RING_HMAC_SIGNATURE_KEY` | webhook + nonce HMAC key | **yes** |
| `RING_API_BASE_URL` / `RING_AUTH_BASE_URL` | Ring API / OAuth bases | yes |
| `APP_BASE_URL` | public HTTPS URL of this service | yes |
| `EMAIL_PROVIDER` / `EMAIL_API_KEY` / `EMAIL_FROM_ADDRESS` / `EMAIL_FROM_NAME` | email provider | **yes** |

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

- **Token encryption key** (`TOKEN_ENCRYPTION_KEY`): the protector supports key
  versioning. To rotate, add the new key as the active key while keeping the old
  one for decryption (see `AesTokenProtector.FromConfiguredKeys`); a future task
  wires multiple keys from config. Until then, rotating the single key would
  invalidate stored ciphertext, so rotate only with a re-link or a migration plan.
- **Ring client secret / HMAC key**: rotate in the Ring Developer Portal, then
  update `RING_CLIENT_SECRET` / `RING_HMAC_SIGNATURE_KEY` in the dashboard and
  redeploy. Old webhooks/links may need re-verification after an HMAC rotation.
- **Email API key**: rotate at the provider, update `EMAIL_API_KEY`, redeploy.
- After any rotation, confirm `/health/ready` is 200 and a sign-in magic link
  still sends.

## Guardrails (enforced in code)

- Production **refuses to start** with the mock Ring client (`Ring__UseLive` must
  be `true` outside Development).
- Production **refuses to start** if no real `IEmailSender` is configured.
- `/health/ready` returns 503 if the DB is unreachable or migrations are pending.
- Secret env vars are `sync: false` in the blueprint — never committed.
