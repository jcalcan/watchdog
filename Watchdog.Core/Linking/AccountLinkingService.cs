using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Ring;
using Watchdog.Core.Security;

namespace Watchdog.Core.Linking;

/// <summary>Information the caller needs to redirect the user to Ring to authorize.</summary>
public sealed record BeginLinkResult(string AuthorizationUrl, string State);

/// <summary>
/// Server-side OAuth 2.0 account-linking flow. Validates CSRF state, exchanges
/// the authorization code through <see cref="IRingApiClient"/>, encrypts tokens
/// at rest, and manages refresh / needs_relink. Tokens are server-to-server
/// only and never leave this process in plaintext.
/// </summary>
public sealed class AccountLinkingService
{
    private readonly IAccountLinkStore _store;
    private readonly IRingApiClient _ring;
    private readonly ITokenProtector _protector;
    private readonly IClock _clock;
    private readonly RingOAuthOptions _options;
    private readonly ILogger<AccountLinkingService> _logger;

    public AccountLinkingService(
        IAccountLinkStore store,
        IRingApiClient ring,
        ITokenProtector protector,
        IClock clock,
        IOptions<RingOAuthOptions> options,
        ILogger<AccountLinkingService> logger)
    {
        _store = store;
        _ring = ring;
        _protector = protector;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Begins linking: generates a high-entropy single-use CSRF state, stores it,
    /// and returns the authorization URL to redirect the user to.
    /// </summary>
    public async Task<BeginLinkResult> BeginLinkAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var state = GenerateState();
        await _store.SaveLinkStateAsync(householdId, state, now, now + _options.StateLifetime, cancellationToken);

        var authorizationUrl = BuildAuthorizationUrl(state);
        _logger.LogInformation("Began Ring account link for household {HouseholdId}", householdId);
        return new BeginLinkResult(authorizationUrl, state);
    }

    /// <summary>
    /// Completes linking: validates and consumes the state, exchanges the code,
    /// encrypts and stores the tokens, and sets linked_at. Returns the household
    /// id so the caller can trigger device discovery.
    /// </summary>
    public async Task<Guid> CompleteLinkAsync(string code, string state, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Authorization code is required.", nameof(code));
        }

        var now = _clock.UtcNow;
        var householdId = await _store.ConsumeLinkStateAsync(state ?? string.Empty, now, cancellationToken);
        if (householdId is null)
        {
            // Unknown, expired, or already-used state -> reject (CSRF protection).
            throw new InvalidOperationException("Invalid or expired OAuth state.");
        }

        var tokens = await _ring.ExchangeAuthorizationCodeAsync(code, _options.RedirectUri, cancellationToken);

        var existing = await _store.FindLinkByHouseholdAsync(householdId.Value, cancellationToken);
        var link = existing ?? new RingAccountLink
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId.Value,
        };

        // ring_account_id is an opaque identifier; its real source field is
        // undocumented here (see IRingApiClient). Reuse the existing value when
        // re-linking so we do not fabricate one.
        if (string.IsNullOrEmpty(link.RingAccountId))
        {
            link.RingAccountId = householdId.Value.ToString("N");
        }

        ApplyTokens(link, tokens);
        link.LinkedAt = now;
        link.UnlinkedAt = null;
        link.NeedsRelink = false;

        await _store.UpsertLinkAsync(link, cancellationToken);
        _logger.LogInformation("Completed Ring account link for household {HouseholdId}", householdId.Value);
        return householdId.Value;
    }

    /// <summary>
    /// Returns a valid decrypted access token for the link, refreshing it when it
    /// is near expiry. On refresh failure the link is marked needs_relink and the
    /// failure is surfaced (not swallowed).
    /// </summary>
    public async Task<string> EnsureValidAccessTokenAsync(Guid linkId, CancellationToken cancellationToken = default)
    {
        var link = await _store.FindLinkByIdAsync(linkId, cancellationToken)
            ?? throw new InvalidOperationException($"No account link {linkId}.");

        if (link.UnlinkedAt is not null)
        {
            throw new InvalidOperationException("Account link has been unlinked.");
        }
        if (link.NeedsRelink)
        {
            throw new NeedsRelinkException(link.Id);
        }

        var now = _clock.UtcNow;
        if (link.TokenExpiresAt - now > _options.RefreshSkew)
        {
            return _protector.Unprotect(link.EncryptedAccessToken);
        }

        try
        {
            var refreshToken = _protector.Unprotect(link.EncryptedRefreshToken);
            var tokens = await _ring.RefreshTokenAsync(refreshToken, cancellationToken);
            ApplyTokens(link, tokens);
            await _store.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Refreshed Ring access token for link {LinkId}", link.Id);
            return tokens.AccessToken;
        }
        catch (Exception ex) when (ex is not NeedsRelinkException)
        {
            // Surface the failure as needs_relink instead of failing silently.
            link.NeedsRelink = true;
            await _store.SaveChangesAsync(cancellationToken);
            _logger.LogWarning(ex, "Token refresh failed for link {LinkId}; marked needs_relink", link.Id);
            throw new NeedsRelinkException(link.Id, ex);
        }
    }

    /// <summary>
    /// Unlinks the household: clears tokens and sets unlinked_at so polling stops.
    /// </summary>
    public async Task UnlinkAsync(Guid linkId, CancellationToken cancellationToken = default)
    {
        var link = await _store.FindLinkByIdAsync(linkId, cancellationToken);
        if (link is null)
        {
            return;
        }

        link.EncryptedAccessToken = string.Empty;
        link.EncryptedRefreshToken = string.Empty;
        link.Scopes = null;
        link.NeedsRelink = false;
        link.UnlinkedAt = _clock.UtcNow;
        await _store.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Unlinked Ring account for link {LinkId}", link.Id);
    }

    private void ApplyTokens(RingAccountLink link, RingTokenResult tokens)
    {
        link.EncryptedAccessToken = _protector.Protect(tokens.AccessToken);
        link.EncryptedRefreshToken = _protector.Protect(tokens.RefreshToken);
        link.TokenExpiresAt = tokens.ExpiresAt;
        link.Scopes = tokens.Scopes;
    }

    private string BuildAuthorizationUrl(string state)
    {
        // TODO(ring-docs): Authorization endpoint - the exact authorize URL and
        // its query parameter names (response_type, client_id, redirect_uri,
        // scope, state or Ring's equivalents) come from the Ring Partner API
        // "OAuth 2.0 / Account Linking" doc. The base and client id are read from
        // config/env; the parameter names below follow the OAuth 2.0 spec as a
        // placeholder and MUST be confirmed against Ring's docs before go-live.
        var baseUrl = (_options.AuthorizationBaseUrl ?? string.Empty).TrimEnd('/');
        var query = new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = _options.ClientId,
            ["redirect_uri"] = _options.RedirectUri,
            ["state"] = state,
            // ["scope"] = TODO(ring-docs): required OAuth scopes are undocumented here.
        };

        var encoded = string.Join("&", query
            .Where(kv => !string.IsNullOrEmpty(kv.Value))
            .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value!)}"));
        return string.IsNullOrEmpty(baseUrl) ? $"?{encoded}" : $"{baseUrl}?{encoded}";
    }

    private static string GenerateState()
    {
        // 256 bits of entropy, URL-safe.
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }
}
