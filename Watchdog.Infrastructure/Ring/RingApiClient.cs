using System.Net.Http;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Ring;

namespace Watchdog.Infrastructure.Ring;

/// <summary>
/// Real <see cref="IRingApiClient"/> skeleton for the live Ring Partner API.
/// Base URL and credentials are read from configuration/environment ONLY
/// (never hardcoded). Every method that needs an undocumented Ring detail
/// throws <see cref="NotImplementedException"/> with a message naming the exact
/// Ring Partner API doc page required. Nothing here fabricates a real endpoint,
/// field, scope, or header. The MOCK is registered by default; this is wired in
/// once the official Ring docs are available.
/// </summary>
public sealed class RingApiClient : IRingApiClient
{
    private readonly HttpClient _httpClient;
    private readonly RingApiOptions _options;
    private readonly ILogger<RingApiClient> _logger;

    public RingApiClient(HttpClient httpClient, RingApiOptions options, ILogger<RingApiClient> logger)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger;

        // Base URL and credentials come from config/env only. Fail loudly if the
        // real client is used without them, rather than guessing a Ring URL.
        if (string.IsNullOrWhiteSpace(_options.BaseUrl))
        {
            throw new InvalidOperationException(
                "RING_API_BASE_URL is not configured. The real Ring API base URL must come from configuration; it is never hardcoded.");
        }
        if (string.IsNullOrWhiteSpace(_options.ClientId) || string.IsNullOrWhiteSpace(_options.ClientSecret))
        {
            throw new InvalidOperationException(
                "RING_CLIENT_ID / RING_CLIENT_SECRET are not configured.");
        }
    }

    public Task<RingTokenResult> ExchangeAuthorizationCodeAsync(
        string code, string redirectUri, CancellationToken cancellationToken = default)
    {
        // TODO(ring-docs): Implement against the Ring Partner API OAuth 2.0 token
        // endpoint. Needed: the token URL (relative to _options.BaseUrl), the
        // authorization-code request parameter names, and the token response
        // field names (access_token / refresh_token / expires_in / scope or
        // Ring's equivalents). Doc: "OAuth 2.0 / Account Linking".
        throw new NotImplementedException(
            "RingApiClient.ExchangeAuthorizationCodeAsync requires the Ring Partner API 'OAuth 2.0 / Account Linking' token-endpoint doc (URL, request params, response fields). Use MockRingApiClient until available.");
    }

    public Task<RingTokenResult> RefreshTokenAsync(
        string refreshToken, CancellationToken cancellationToken = default)
    {
        // TODO(ring-docs): Implement the refresh grant against the same token
        // endpoint. Needed: refresh request params and response fields. Doc:
        // "OAuth 2.0 / Refreshing tokens".
        throw new NotImplementedException(
            "RingApiClient.RefreshTokenAsync requires the Ring Partner API 'OAuth 2.0 / Refreshing tokens' doc. Use MockRingApiClient until available.");
    }

    public Task<IReadOnlyList<RingDeviceDto>> DiscoverDevicesAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        // TODO(ring-docs): Call the device-list endpoint. Needed: the endpoint URL
        // (relative to _options.BaseUrl), the Authorization header scheme for the
        // access token, and the response field names mapping to RingDeviceId /
        // Name / Kind / PowerType. Doc: "Devices / List devices".
        throw new NotImplementedException(
            "RingApiClient.DiscoverDevicesAsync requires the Ring Partner API 'Devices / List devices' doc (endpoint URL, auth header, response fields). Use MockRingApiClient until available.");
    }

    public Task<RingDeviceHealthDto> GetDeviceHealthAsync(
        string accessToken, string ringDeviceId, CancellationToken cancellationToken = default)
    {
        // TODO(ring-docs): Call the device health/status endpoint. Needed: the
        // endpoint URL and the response fields for online state and battery level
        // (there is no battery webhook, so this is polled). Doc:
        // "Devices / Device health or status".
        throw new NotImplementedException(
            "RingApiClient.GetDeviceHealthAsync requires the Ring Partner API 'Devices / Device health or status' doc (endpoint URL, online/battery fields). Use MockRingApiClient until available.");
    }
}

/// <summary>
/// Options for the real Ring client. All values come from configuration/env:
/// RING_API_BASE_URL, RING_CLIENT_ID, RING_CLIENT_SECRET. No defaults are baked
/// in so the real client cannot run against an invented URL.
/// </summary>
public sealed class RingApiOptions
{
    public string? BaseUrl { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
}
