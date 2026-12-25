namespace Watchdog.Core.Ring;

/// <summary>
/// Adapter over the Ring Partner API. ALL Ring calls go through this interface
/// so the rest of Watchdog never depends on undocumented Ring details.
///
/// IMPORTANT (see SKILL.md "Unknown Ring details - never invent them"): the
/// exact Ring endpoint URLs, OAuth token endpoint, request/response field
/// names, OAuth scopes, device-list response shape, and battery/status fields
/// are NOT documented in this workspace. They must come from the official Ring
/// Partner API documentation. Every implementation detail that needs a specific
/// doc page is marked with a TODO on the concrete adapter (RingApiClient).
/// Base URLs and credentials are read from configuration/environment only.
/// </summary>
public interface IRingApiClient
{
    // Ring cite: access_tokens.md, architecture/app-deployment.md §5.3 — one-way
    // token exchange is POST https://oauth.ring.com/oauth/token, form-urlencoded,
    // grant_type=authorization_code&code&client_id&client_secret (client auth in
    // the BODY). Response: access_token, refresh_token, expires_in, scope.
    /// <summary>
    /// Exchanges the authorization code Ring POSTed to our Token Exchange URL for
    /// access/refresh tokens (server-to-server, one-way flow).
    /// </summary>
    Task<RingTokenResult> ExchangeAuthorizationCodeAsync(
        string code,
        CancellationToken cancellationToken = default);

    // Ring cite: access_tokens.md "Account ID Retrieval" — GET /v1/users/me with
    // the access token returns the Ring Account ID used for nonce matching and
    // event correlation.
    /// <summary>Resolves the Ring Account ID for an access token (GET /v1/users/me).</summary>
    Task<string> GetAccountIdAsync(
        string accessToken,
        CancellationToken cancellationToken = default);

    // Ring cite: app_integrations.md — POST /v1/accounts/me/app-integrations with
    // {account_identifier, nonce} (status -> awaiting), then PATCH {status:
    // "completed"}. Both are mandatory for one-way. DELETE is NOT used (one-way
    // returns 403).
    /// <summary>POST the account-link confirmation (nonce verify). Status -> awaiting.</summary>
    Task ConfirmAccountLinkAsync(
        string accessToken,
        string accountIdentifier,
        string nonce,
        CancellationToken cancellationToken = default);

    /// <summary>PATCH the integration status to completed. Mandatory after POST.</summary>
    Task CompleteAppIntegrationAsync(
        string accessToken,
        string accountIdentifier,
        CancellationToken cancellationToken = default);

    // TODO(ring-docs): OAuth 2.0 refresh grant - same token endpoint, the
    // refresh request parameter names, and how the new expiry/scope are
    // returned. Needed doc: Ring Partner API "OAuth 2.0 / Refreshing tokens".
    /// <summary>Exchanges a refresh token for a fresh access token.</summary>
    Task<RingTokenResult> RefreshTokenAsync(
        string refreshToken,
        CancellationToken cancellationToken = default);

    // TODO(ring-docs): Device list endpoint - exact URL, how the access token is
    // presented (Authorization header scheme), and the response field names that
    // map to RingDeviceId/Name/Kind/PowerType. Needed doc: Ring Partner API
    // "Devices / List devices".
    /// <summary>Discovers the devices visible to the linked account.</summary>
    Task<IReadOnlyList<RingDeviceDto>> DiscoverDevicesAsync(
        string accessToken,
        CancellationToken cancellationToken = default);

    // TODO(ring-docs): Device health/status endpoint - exact URL and the
    // response fields for online state and battery level (there is NO battery
    // webhook, so this is polled). Needed doc: Ring Partner API
    // "Devices / Device health or status".
    /// <summary>Reads a single device's current online/battery health.</summary>
    Task<RingDeviceHealthDto> GetDeviceHealthAsync(
        string accessToken,
        string ringDeviceId,
        CancellationToken cancellationToken = default);

    // Ring cite: Media Clips / Image Snapshots (developer.amazon.com/docs/ring/
    // api-documentation.html) — POST /v1/devices/{id}/media/video/download
    // {timestamp epoch ms, duration ms}; POST .../media/image/download
    // {type:"at_timestamp", timestamp epoch ms, image_options:{format:"jpeg"}}.
    // Downloads may return a 303 to a time-limited pre-signed URL; the adapter
    // follows it server-side WITHOUT the Ring Authorization header and returns
    // only bytes/metadata. 416 MEDIA_NOT_FOUND / 425 RECORDING_NOT_READY are
    // surfaced as RingApiException status codes for the caller's bounded,
    // unchanged-request retry schedule. Server-side only.
    /// <summary>Downloads a JPEG snapshot frame at an event timestamp.</summary>
    Task<RingMediaResult> DownloadSnapshotAsync(
        string accessToken,
        string ringDeviceId,
        DateTimeOffset eventAt,
        long maxBytes,
        CancellationToken cancellationToken = default);

    /// <summary>Downloads an MP4 clip starting at an event timestamp.</summary>
    Task<RingMediaResult> DownloadClipAsync(
        string accessToken,
        string ringDeviceId,
        DateTimeOffset startAt,
        TimeSpan duration,
        long maxBytes,
        CancellationToken cancellationToken = default);
}
