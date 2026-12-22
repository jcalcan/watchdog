# Vault media object storage (S3 / Cloudflare R2)

Status: implemented, **disabled by default**. Staging keeps storing
snapshot/clip bytes in PostgreSQL `incident_media.data` (bytea) until Juan
configures a private bucket and sets the env vars below. No cloud account,
bucket, or spending is created by the code or this document.

## How it works

- `VAULT_STORAGE_PROVIDER=database` (or unset): current behavior, bytea.
- `VAULT_STORAGE_PROVIDER=s3`: new Vault media uploads to a private
  S3-compatible bucket (AWS S3 or Cloudflare R2). PostgreSQL keeps
  metadata, status, SHA-256, size, retention, and the private object key
  (`incident_media.storage_backend='s3'`, `object_key` set, `data` null).
- Keys are deterministic:
  `<prefix>/<household-id>/<group-id>/<media-id>-snapshot.jpg|clip.mp4`.
  Retries and backfill overwrite the same key; no duplicates.
- Reads are server-side only through the authenticated household endpoint
  (`GET /api/vault/incidents/{groupId}/media/{mediaId}`), with single
  byte-range support for video seeking. **No public URLs and no pre-signed
  URLs are generated**, so household isolation is checked before any
  object read. Report ZIP and account export stream one item at a time.
- Backfill: each media-fetcher run migrates up to 10 ready bytea rows
  (SHA-256 verified against the stored hash; mismatches are left in
  place). Idempotent and resumable; progress is visible as rows flip to
  `storage_backend='s3'` and `data` becomes null. Watch DB disk shrink
  only after a VACUUM/backup cycle; PostgreSQL does not instantly return
  space to the OS.
- Retention (default 90 days): the object is deleted first; only then is
  the row marked `retention_expired`. A failed delete leaves the row
  Ready and retries next run.
- Account deletion: objects are deleted before the DB transaction. If a
  delete fails, deletion aborts with a 502 and the emailed code stays
  valid for retry; objects are never silently orphaned.
- Failure honesty: upload failure keeps the media row Pending/retrying
  until its deadline, then Unavailable with a safe reason. A deploy with
  object rows but no bucket configured reads as unavailable, never as a
  fabricated URL. Partial/unknown storage config fails startup.

## Environment variables

| Name | Value |
| --- | --- |
| `VAULT_STORAGE_PROVIDER` | `database` (default) or `s3` |
| `VAULT_S3_BUCKET` | private bucket name, e.g. `watchdog-vault-media` |
| `VAULT_S3_ENDPOINT` | R2 only: `https://<account-id>.r2.cloudflarestorage.com`; leave unset for AWS S3 |
| `VAULT_S3_REGION` | AWS region (e.g. `us-east-1`), or `auto` for R2 |
| `VAULT_S3_ACCESS_KEY_ID` | secret, bucket-scoped key only |
| `VAULT_S3_SECRET_ACCESS_KEY` | secret |
| `VAULT_S3_PREFIX` | optional, default `vault` |
| `VAULT_S3_FORCE_PATH_STYLE` | optional `true` only if the provider requires path-style URLs |

These are separate from the SES `AWS_ACCESS_KEY_ID` /
`AWS_SECRET_ACCESS_KEY` pair on purpose: the Vault key must be scoped to
one bucket and must not be able to send mail, and vice versa.

## Juan setup steps (when ready, not before)

### Option A: Cloudflare R2 (recommended for cost)

1. Cloudflare dashboard → R2 → create bucket `watchdog-vault-media`
   (private; do not enable public access or an r2.dev subdomain).
2. R2 → Manage API tokens → create token scoped to **that bucket only**
   with Object Read & Write. Copy Access Key ID + Secret Access Key once.
3. In Render (staging first): set `VAULT_STORAGE_PROVIDER=s3`,
   `VAULT_S3_BUCKET=watchdog-vault-media`,
   `VAULT_S3_ENDPOINT=https://<account-id>.r2.cloudflarestorage.com`,
   `VAULT_S3_REGION=auto`, `VAULT_S3_ACCESS_KEY_ID`,
   `VAULT_S3_SECRET_ACCESS_KEY`. Keep
   `WATCHDOG_APPLY_MIGRATIONS=true` for the deploy that adds
   `storage_backend`/`object_key`, then deploy.
4. Trigger Indoor Cam motion; wait for Vault media Ready; confirm the
   clip plays, report ZIP downloads, and a new object exists in R2.
   Confirm old bytea rows gradually flip to `s3` (10 per fetcher run).
5. Only after live verification, repeat for production with a separate
   production bucket and token. Never share staging/production buckets.

### Option B: AWS S3

1. Create a private bucket (Block Public Access on, default SSE-S3
   encryption, versioning off unless Juan wants it; versioning multiplies
   retention cost).
2. IAM user/policy scoped to that bucket prefix only, for example:

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Sid": "WatchdogVaultMediaObjectsOnly",
      "Effect": "Allow",
      "Action": ["s3:PutObject", "s3:GetObject", "s3:DeleteObject"],
      "Resource": "arn:aws:s3:::watchdog-vault-media/vault/*"
    }
  ]
}
```

   No `s3:ListBucket` is required by the app. Do not reuse the SES user.
3. Render env: `VAULT_STORAGE_PROVIDER=s3`,
   `VAULT_S3_BUCKET=watchdog-vault-media`, `VAULT_S3_REGION=us-east-1`,
   key pair; leave `VAULT_S3_ENDPOINT` unset. Deploy as above.

## Bucket policy, CORS, lifecycle

- Bucket stays **private**: no public policy, no website hosting, no
  public ACLs. The app never sets ACLs.
- **CORS: none needed.** Browsers never talk to the bucket; the API
  streams bytes after session auth. Do not add a CORS rule.
- Lifecycle: the app owns retention (90 days) and account deletion, so a
  bucket lifecycle rule is only a safety net. Optional: expire objects
  under `vault/` after 120 days to catch orphans from crashes between
  upload and DB write. Do not set it shorter than app retention, or live
  Vault reports will lose media early.
- Abort incomplete multipart uploads after 1 day if the provider offers
  it (the app uses single-part PutObject under the 50 MiB clip cap).

## Cost notes (verify current pricing before committing)

- R2: roughly $0.015/GB-month storage, no egress fees, generous free
  tier (10 GB-month). At several MB per 30-second clip and 90-day
  retention, a household generating 20 clips/day holds roughly
  20 × 90 × ~3 MB ≈ 5.4 GB ≈ $0.08/month at list price.
- S3 Standard: roughly $0.023/GB-month plus request and egress charges;
  egress is the variable cost because every clip view/ZIP leaves AWS.
  R2's zero egress is why it is recommended here.
- Either way this is far cheaper than growing the Render PostgreSQL disk,
  and it removes clip bytes from DB backups.

## Rollback

Set `VAULT_STORAGE_PROVIDER=database` and redeploy: new media returns to
bytea. Rows already in object storage keep reading only while the bucket
env vars remain configured; do not remove the bucket/keys until those
rows expire or are backfilled in reverse (no reverse tool; retention
clears them within 90 days).
