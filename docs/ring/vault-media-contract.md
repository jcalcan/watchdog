# Incident Vault media contract

Verified Dec 21, 2026 against the official Ring Partner API documentation:
https://developer.amazon.com/docs/ring/api-documentation.html

- Server-side only. Requests to `api.amazonvision.com` require Bearer auth plus
  `User-Agent` and `Hardware_Id`; missing required headers may return 406.
- Clip: `POST /v1/devices/{device_id}/media/video/download` with JSON
  `timestamp` (epoch milliseconds), `duration` (milliseconds, max 15 minutes),
  optional `audio_options.audio_enabled`, optional one-entry `components`.
  Success is MP4 (`200` full or `206` partial), with `X-Media-Timestamp` and
  `X-Media-Length`/`X-Media-Duration` metadata when present. The endpoint only
  retrieves existing footage; it does not trigger recording.
- Snapshot: `POST /v1/devices/{device_id}/media/image/download` with JSON
  `type: "at_timestamp"`, `timestamp` (epoch milliseconds), and
  `image_options.format: "jpeg"`. Success flow is `303 See Other` to a
  time-limited pre-signed `Location`, then GET returns JPEG/PNG with
  `X-Media-Timestamp` and `X-Media-Origin`.
- Redirect handling: follow manually server-side and never forward the Ring
  Authorization header to the pre-signed host. Never store, log, or expose the
  pre-signed URL or Ring token to clients.
- Webhook timing: `motion_detected` and `button_press` are the recording
  events. Wait until the requested clip range ends plus processing time. On
  `416 MEDIA_NOT_FOUND` or `425 RECORDING_NOT_READY`, retry the unchanged
  request with capped backoff/jitter until about two minutes after the range
  ends; do not shift or expand the range to chase availability.
- Sensors have no camera. Contact-sensor and glass-break incidents are
  timeline-only. Mixed incidents attach media from their camera/doorbell alerts.
- Multi-camera `components` selection is not implemented yet because Watchdog
  does not currently persist component ids from discovery/webhooks. Single-camera
  devices do not need it; Ring Elite support needs component capture first.
