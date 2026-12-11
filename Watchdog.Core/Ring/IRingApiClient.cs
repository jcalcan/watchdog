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
    // TODO(ring-docs): OAuth 2.0 token endpoint - exact token URL, the request
    // parameter names (grant_type/code/redirect_uri/client_id/client_secret or
    // Ring's equivalents), and the response field names (access_token,
    // refresh_token, expires_in, scope or Ring's equivalents). Needed doc:
    // Ring Partner API "OAuth 2.0 / Account Linking" (authorization-code grant).
    /// <summary>
    /// Exchanges an authorization code for access/refresh tokens (server-side).
    /// </summary>
    Task<RingTokenResult> ExchangeAuthorizationCodeAsync(
        string code,
        string redirectUri,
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
}
