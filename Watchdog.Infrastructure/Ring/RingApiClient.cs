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
        string code, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Implemented in LA1 (contract tests).");

    public Task<string> GetAccountIdAsync(string accessToken, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Implemented in LA2 (contract tests).");

    public Task ConfirmAccountLinkAsync(
        string accessToken, string accountIdentifier, string nonce, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Implemented in LA3 (contract tests).");

    public Task CompleteAppIntegrationAsync(
        string accessToken, string accountIdentifier, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Implemented in LA3 (contract tests).");

    public Task<RingTokenResult> RefreshTokenAsync(
        string refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Implemented in LA1 (contract tests).");

    public Task<IReadOnlyList<RingDeviceDto>> DiscoverDevicesAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Implemented in LA4 (contract tests).");

    public Task<RingDeviceHealthDto> GetDeviceHealthAsync(
        string accessToken, string ringDeviceId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("Implemented in LA5 (contract tests).");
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
