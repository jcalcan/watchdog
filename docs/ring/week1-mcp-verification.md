# Watchdog Week 1 Ring MCP Verification

Date: December 13, 2026
Source: Juan ran the Week 1 plan verification in Kiro IDE using the connected Ring Appstore Knowledge MCP server. Kiro cited Ring documents including access_tokens.md, app-deployment.md, account_linking.md, develop-faq-best-practices.md, app_integrations.md, device_discovery.md, notifications.md, status.md, and configure.md.

## Confirmed

- One-way account linking: Ring POSTs the auth code to the Token Exchange URL as application/x-www-form-urlencoded. The code lives 60 seconds. Exchange at https://oauth.ring.com/oauth/token, call GET /v1/users/me, and store the token as unclaimed. Unclaimed-token query uses status = UNCLAIMED only.
- Account Link redirect carries nonce and time. Time is milliseconds and the validity window is 10 minutes. Nonce is HMAC-SHA256 over "{time}:{account_id}", URL-safe Base64 with no padding, compared constant-time.
- Claim requires POST /v1/accounts/me/app-integrations with account_identifier and nonce, then PATCH status completed. Both are mandatory.
- Device discovery uses GET /v1/devices with include=status,capabilities,location,configurations. Device IDs are opaque directed IDs.
- No battery webhook. Battery comes from polling status.
- Documented limit reported by Kiro: 100 TPS, with 429 backoff.

## Corrections folded into the Kiro skill

- Webhook signature header is X-Signature with sha256=<lowercase hex>. The HMAC key is used as UTF-8 bytes, not Base64-decoded.
- Webhook idempotency key is meta.request_id, stored as webhook_events.provider_event_id.
- Ring retries 5xx/timeouts up to 6 times and dead-letters for 72 hours. Return 5xx for transient failures, 4xx only for genuinely invalid requests, and 200 for duplicates.
- Event names include device_added, device_removed, contact_sensor_faulted, and contact_sensor_cleared.
- Motion subtype is data.attributes.sub_type. Check subtype before requesting media because glass_break may have no video. Pass unknown subtypes through.
- Device kind, model, and power_type are not reliable Ring fields. They are Watchdog-derived fields defaulting to unknown. Do not infer device type from capability keys.
- Battery percentage absent or 255 is stored as null. Reported_at epoch is a never-reported sentinel.
- One-way scopes are portal-selected groups, not ava.v1:read. Planned selection: Cameras and Doorbells, plus Sensors contact sensor only if committing to contact events. Scopes can be added after certification; removal requires Ring Support.
- Juan now has a Battery Doorbell Plus 2nd Gen, so real battery testing is available. Mock series remain useful for fast decline and edge cases.

## Office-hours unknowns

- Exact third configurable scope group and always-granted fourth group.
- Whether any sanctioned device kind/model/power-type field exists.
- Whether retried webhooks always reuse meta.request_id.
- Current device_removed behavior when a device is deleted.
- Exact subscription webhook payload fields.
- Staging and production webhook URL handling.
- Confirmation of battery 255, absent battery, and reported_at epoch handling.

## Next step

Replace the skill in the Watchdog repo with the updated watchdog-for-ring-SKILL.md, invoke /watchdog-for-ring, and have Kiro produce the Week 1 implementation spec and task list before scaffolding. Do not create Ring credentials until secure storage is ready.
