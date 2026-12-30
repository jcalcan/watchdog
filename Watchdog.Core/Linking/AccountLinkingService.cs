using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Ring;
using Watchdog.Core.Security;

namespace Watchdog.Core.Linking;

/// <summary>Outcome of attempting to claim an unclaimed token via the Account Link nonce.</summary>
public enum ClaimResult
{
    /// <summary>The nonce matched an unclaimed token and the integration was completed.</summary>
    Claimed,

    /// <summary>The time was stale (outside the 10-minute window).</summary>
    StaleTime,

    /// <summary>No unclaimed token matched the nonce for the derived account.</summary>
    NoMatch,

    /// <summary>A concurrent completion already claimed the token; this caller lost.</summary>
    AlreadyClaimed,
}

/// <summary>
/// One-way (Ring-driven) account linking. Ring POSTs the authorization code to
/// our Token Exchange URL; we exchange it, resolve the Ring Account ID via
/// /v1/users/me, and store the tokens ENCRYPTED and UNCLAIMED. Ring then
/// redirects the user to our Account Link URL with a nonce + time, which we
/// verify (HMAC-SHA256 over "{time_ms}:{account_id}", URL-safe Base64 no padding,
/// constant-time) to match an unclaimed token, then claim it via POST + PATCH.
///
/// Tokens are server-to-server only and never leave this process in plaintext.
/// </summary>
public sealed class AccountLinkingService
{
    public static readonly TimeSpan NonceWindow = TimeSpan.FromMinutes(10);   // Ring 600s window
    public static readonly TimeSpan UnclaimedTtl = TimeSpan.FromMinutes(15);  // cleanup horizon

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
    /// L1–L2. Handles the authorization code Ring POSTed to the Token Exchange
    /// URL. Ring sends ONLY the code (no household — the household is unknown until
    /// a signed-in user claims the link later via the Account Link nonce). We
    /// exchange the code (within the ~60s window), resolve the Ring Account ID, and
    /// store the pair ENCRYPTED and UNCLAIMED with no household assigned yet.
    ///
    /// Idempotent per Ring account: a repeat exchange for an account that already
    /// has an UNCLAIMED link replaces that link's tokens in place rather than
    /// piling up rows; it never touches a CLAIMED link (that stays owned by its
    /// household). The code is never logged.
    /// </summary>
    public async Task HandleTokenExchangeAsync(string code, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Authorization code is required.", nameof(code));
        }

        var now = _clock.UtcNow;
        // Exchange promptly (Ring's auth code lives ~60s). Do not log the code.
        var tokens = await _ring.ExchangeAuthorizationCodeAsync(code, cancellationToken);
        var accountId = await _ring.GetAccountIdAsync(tokens.AccessToken, cancellationToken);

        // Idempotency: reuse an existing UNCLAIMED link for this account instead of
        // creating a duplicate. A CLAIMED link is left alone (already owned).
        var existingUnclaimed = (await _store.FindUnclaimedByAccountAsync(accountId, cancellationToken))
            .FirstOrDefault();
        if (existingUnclaimed is not null)
        {
            ApplyTokens(existingUnclaimed, tokens);
            existingUnclaimed.UnclaimedCreatedAt = now;
            existingUnclaimed.TokenVersion += 1;
            await _store.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Refreshed unclaimed Ring token for an account (no new row).");
            return;
        }

        var link = new RingAccountLink
        {
            Id = Guid.NewGuid(),
            HouseholdId = null,                 // unassigned until claim
            RingAccountId = accountId,
            ClaimStatus = ClaimStatus.Unclaimed,
            UnclaimedCreatedAt = now,
        };
        ApplyTokens(link, tokens);
        await _store.AddLinkAsync(link, cancellationToken);
        _logger.LogInformation("Stored unclaimed Ring token for a Ring account.");
    }

    /// <summary>
    /// L3–L6. Verifies the Account Link redirect (nonce + time), matches an
    /// unclaimed token, and claims it (POST confirm, then PATCH completed).
    /// <paramref name="accountIdentifier"/> MUST come from the signed-in Watchdog
    /// account (masked/opaque), never from the browser.
    /// </summary>
    public async Task<ClaimResult> CompleteLinkAsync(
        Guid householdId, string nonce, long timeMs, string accountIdentifier,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(nonce) || string.IsNullOrWhiteSpace(accountIdentifier))
        {
            return ClaimResult.NoMatch;
        }

        var now = _clock.UtcNow;
        var nonceInstant = DateTimeOffset.FromUnixTimeMilliseconds(timeMs);
        // Reject stale time (outside the 10-minute window, in either direction).
        if (now - nonceInstant > NonceWindow || nonceInstant - now > NonceWindow)
        {
            _logger.LogWarning("Account link rejected: stale time outside the nonce window.");
            return ClaimResult.StaleTime;
        }

        // Derive the account id the nonce cryptographically binds to by trying each
        // unclaimed token for every candidate account. The nonce is
        // HMAC-SHA256(key, "{time_ms}:{account_id}") so only the right account_id
        // reproduces it; we therefore check each unclaimed link's account.
        var matched = await FindUnclaimedByNonceAsync(nonce, timeMs, cancellationToken);
        if (matched is null)
        {
            _logger.LogWarning("Account link rejected: no unclaimed token matched the nonce.");
            return ClaimResult.NoMatch;
        }

        // Concurrent-claim guard: flip UNCLAIMED -> CLAIMED under optimistic
        // concurrency and assign the signed-in household. The loser of two
        // concurrent completions gets a conflict and makes NO second Ring POST.
        matched.HouseholdId = householdId;   // household assigned only on claim
        matched.ClaimStatus = ClaimStatus.Claimed;
        matched.ClaimNonce = nonce;
        matched.ClaimNonceTimeMs = timeMs;
        matched.LinkedAt = now;
        matched.UnclaimedCreatedAt = null;
        matched.TokenVersion += 1;
        try
        {
            await _store.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            _logger.LogInformation("Account link claim lost a concurrent race; no Ring call made.");
            return ClaimResult.AlreadyClaimed;
        }

        // Claim with Ring: POST confirm (nonce) then PATCH completed. BOTH mandatory.
        var accessToken = _protector.Unprotect(matched.EncryptedAccessToken);
        await _ring.ConfirmAccountLinkAsync(accessToken, accountIdentifier, nonce, cancellationToken);
        await _ring.CompleteAppIntegrationAsync(accessToken, accountIdentifier, cancellationToken);

        _logger.LogInformation("Completed one-way account link for household {HouseholdId}", matched.HouseholdId);
        return ClaimResult.Claimed;
    }

    /// <summary>Deletes expired unclaimed tokens (~15 min). Returns the count removed.</summary>
    public Task<int> CleanupExpiredUnclaimedAsync(CancellationToken cancellationToken = default) =>
        _store.DeleteExpiredUnclaimedAsync(_clock.UtcNow - UnclaimedTtl, cancellationToken);

    /// <summary>
    /// L7. Returns a valid decrypted access token for the link, refreshing it when
    /// near expiry. Rotation is persisted atomically under optimistic concurrency:
    /// if a concurrent refresh won, this caller re-reads and uses the stored
    /// (newest) token instead of refreshing again. Refresh failure marks
    /// needs_relink and throws so polling stops.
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

        string refreshToken;
        try
        {
            refreshToken = _protector.Unprotect(link.EncryptedRefreshToken);
        }
        catch (Exception ex)
        {
            await MarkNeedsRelinkAsync(link, "refresh_token_undecryptable", cancellationToken);
            throw new NeedsRelinkException(link.Id, ex);
        }

        RingTokenResult tokens;
        try
        {
            tokens = await _ring.RefreshTokenAsync(refreshToken, cancellationToken);
        }
        catch (Exception ex) when (ex is not NeedsRelinkException)
        {
            // Only a DEFINITIVE refresh rejection (the refresh token itself is
            // invalid/revoked) marks needs_relink. A transient Ring/network error
            // leaves the link healthy so a later attempt can recover.
            throw await HandleRefreshFailureAsync(link, ex, cancellationToken);
        }

        ApplyTokens(link, tokens);
        link.TokenVersion += 1;
        try
        {
            await _store.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Ring access token refreshed (proactive, pre-expiry).");
            return tokens.AccessToken;
        }
        catch (ConcurrencyConflictException)
        {
            // A concurrent refresh won. Re-read and use the stored newest token.
            var fresh = await _store.FindLinkByIdAsync(linkId, cancellationToken);
            if (fresh is not null && !fresh.NeedsRelink && fresh.UnlinkedAt is null)
            {
                _logger.LogInformation("Refresh race lost for link {LinkId}; using stored token.", linkId);
                return _protector.Unprotect(fresh.EncryptedAccessToken);
            }
            throw new NeedsRelinkException(linkId);
        }
    }

    /// <summary>
    /// Reactive refresh (on a Ring 401): refreshes the token regardless of expiry,
    /// using the same serialized/optimistic-concurrency path as the proactive
    /// refresh. Returns the resulting access token. Refresh failure marks
    /// needs_relink and throws.
    /// </summary>
    public async Task<string> ForceRefreshAccessTokenAsync(Guid linkId, CancellationToken cancellationToken = default)
    {
        var link = await _store.FindLinkByIdAsync(linkId, cancellationToken)
            ?? throw new InvalidOperationException($"No account link {linkId}.");
        if (link.NeedsRelink || link.UnlinkedAt is not null)
        {
            throw new NeedsRelinkException(link.Id);
        }

        string refreshToken;
        try
        {
            refreshToken = _protector.Unprotect(link.EncryptedRefreshToken);
        }
        catch (Exception ex)
        {
            await MarkNeedsRelinkAsync(link, "refresh_token_undecryptable", cancellationToken);
            throw new NeedsRelinkException(link.Id, ex);
        }

        RingTokenResult tokens;
        try
        {
            tokens = await _ring.RefreshTokenAsync(refreshToken, cancellationToken);
        }
        catch (Exception ex) when (ex is not NeedsRelinkException)
        {
            throw await HandleRefreshFailureAsync(link, ex, cancellationToken);
        }

        ApplyTokens(link, tokens);
        link.TokenVersion += 1;
        try
        {
            await _store.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Ring access token refreshed (reactive, after 401).");
            return tokens.AccessToken;
        }
        catch (ConcurrencyConflictException)
        {
            var fresh = await _store.FindLinkByIdAsync(linkId, cancellationToken);
            if (fresh is not null && !fresh.NeedsRelink && fresh.UnlinkedAt is null)
            {
                return _protector.Unprotect(fresh.EncryptedAccessToken);
            }
            throw new NeedsRelinkException(linkId);
        }
    }

    /// <summary>
    /// Recovery path for a link that was marked needs_relink (e.g. by an earlier
    /// transient failure, before the definitive/transient distinction existed, or
    /// a single bad blip). On an EXPLICIT user action, attempt a refresh with the
    /// stored refresh token even though needs_relink is set:
    ///   - success: the refresh token is still usable, so clear needs_relink,
    ///     rotate + persist the tokens, and return the new access token;
    ///   - definitive rejection (400/401): keep needs_relink and throw
    ///     NeedsRelinkException (the user really must re-link);
    ///   - transient failure: leave needs_relink untouched and throw
    ///     TransientLinkException so the caller can retry.
    /// Unlinked links cannot recover.
    /// </summary>
    public async Task<string> RecoverAndRefreshAsync(Guid linkId, CancellationToken cancellationToken = default)
    {
        var link = await _store.FindLinkByIdAsync(linkId, cancellationToken)
            ?? throw new InvalidOperationException($"No account link {linkId}.");
        if (link.UnlinkedAt is not null)
        {
            throw new InvalidOperationException("Account link has been unlinked.");
        }

        string refreshToken;
        try
        {
            refreshToken = _protector.Unprotect(link.EncryptedRefreshToken);
        }
        catch (Exception ex)
        {
            // Stored refresh token is unusable: this is genuinely unrecoverable.
            await MarkNeedsRelinkAsync(link, "refresh_token_undecryptable", cancellationToken);
            throw new NeedsRelinkException(link.Id, ex);
        }

        RingTokenResult tokens;
        try
        {
            tokens = await _ring.RefreshTokenAsync(refreshToken, cancellationToken);
        }
        catch (Exception ex) when (ex is not NeedsRelinkException)
        {
            throw await HandleRefreshFailureAsync(link, ex, cancellationToken);
        }

        ApplyTokens(link, tokens);
        var wasNeedsRelink = link.NeedsRelink;
        link.NeedsRelink = false; // the refresh token worked -> link is healthy again
        link.TokenVersion += 1;
        try
        {
            await _store.SaveChangesAsync(cancellationToken);
            if (wasNeedsRelink)
            {
                _logger.LogInformation("Ring link recovered on explicit refresh; needs_relink cleared.");
            }
            return tokens.AccessToken;
        }
        catch (ConcurrencyConflictException)
        {
            var fresh = await _store.FindLinkByIdAsync(linkId, cancellationToken);
            if (fresh is not null && !fresh.NeedsRelink && fresh.UnlinkedAt is null)
            {
                return _protector.Unprotect(fresh.EncryptedAccessToken);
            }
            throw new NeedsRelinkException(linkId);
        }
    }

    /// <summary>Unlinks the household: clears tokens and sets unlinked_at so polling stops.</summary>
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

    private async Task<RingAccountLink?> FindUnclaimedByNonceAsync(
        string nonce, long timeMs, CancellationToken cancellationToken)
    {
        // The redirect carries only nonce + time; the account id is recovered by
        // recomputing HMAC-SHA256(key, "{time_ms}:{account_id}") per unclaimed
        // candidate (status = UNCLAIMED only). The pool stays small via cleanup.
        var candidates = await _store.FindAllUnclaimedAsync(cancellationToken);
        return candidates.FirstOrDefault(l => NonceMatches(nonce, timeMs, l.RingAccountId));
    }

    /// <summary>
    /// Recomputes the nonce for a candidate account and compares it constant-time.
    /// nonce = URLSafeBase64NoPad( HMAC-SHA256(hmac_key, "{time_ms}:{account_id}") ).
    /// </summary>
    public bool NonceMatches(string presentedNonce, long timeMs, string accountId)
    {
        if (string.IsNullOrEmpty(_options.HmacSigningKey))
        {
            // No key configured -> cannot verify; fail closed.
            return false;
        }
        var expected = ComputeNonce(_options.HmacSigningKey!, timeMs, accountId);
        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(presentedNonce);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>HMAC-SHA256 over "{time_ms}:{account_id}", URL-safe Base64, no padding.</summary>
    public static string ComputeNonce(string hmacKey, long timeMs, string accountId)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(hmacKey));
        var mac = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{timeMs}:{accountId}"));
        return Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>
    /// Decides how a refresh failure is handled, and returns the exception to
    /// throw. A DEFINITIVE rejection (the refresh token itself is invalid/revoked:
    /// OAuth 400 invalid_grant or 401) marks needs_relink. A TRANSIENT failure
    /// (Ring 5xx, 429, network error, timeout) leaves the link healthy and surfaces
    /// a <see cref="TransientLinkException"/> so the caller can retry later. Logs a
    /// safe status CATEGORY only — never tokens, payloads, account/device ids.
    /// </summary>
    private async Task<Exception> HandleRefreshFailureAsync(
        RingAccountLink link, Exception ex, CancellationToken cancellationToken)
    {
        if (IsDefinitiveRefreshRejection(ex))
        {
            await MarkNeedsRelinkAsync(link, "definitive_rejection", cancellationToken);
            return new NeedsRelinkException(link.Id, ex);
        }

        // Configuration/request error (e.g. 406 Not Acceptable, 415 Unsupported
        // Media Type): our request is malformed/misconfigured. Blind retries will
        // not help (NOT transient) and the refresh token is not rejected (NOT
        // needs_relink). Leave the link untouched and surface a LOUD, distinct
        // diagnostic — with the safe OAuth error fields — so staging triage is
        // immediate. The link is NOT downgraded.
        if (ex is RingApiException { StatusCode: { } code } rae && IsConfigurationError(code))
        {
            _logger.LogError(
                "Ring token refresh CONFIG error (category=config_{Status}, oauth_error={OAuthError}, oauth_error_description={OAuthErrorDescription}); link left healthy, request needs fixing.",
                code, rae.OAuthError ?? "none", rae.OAuthErrorDescription ?? "none");
            return new ConfigurationLinkException(link.Id, code, rae.OAuthError, rae.OAuthErrorDescription, ex);
        }

        _logger.LogWarning(
            "Ring token refresh failed (category={Category}); link left healthy for retry.",
            CategoryOf(ex));
        return new TransientLinkException(link.Id, "Ring token refresh failed transiently.", ex);
    }

    /// <summary>
    /// True only when the exception is a definitive refresh-token rejection:
    /// OAuth returns 400 (invalid_grant) or 401 for a revoked/invalid refresh
    /// token. Everything else is classified as configuration or transient so a
    /// healthy link is never downgraded on a blip or a request bug.
    /// </summary>
    private static bool IsDefinitiveRefreshRejection(Exception ex) =>
        ex is RingApiException { StatusCode: 400 or 401 };

    /// <summary>
    /// A client-side request/configuration error at the token endpoint: content
    /// negotiation or media-type problems that a retry cannot fix. 406 is the
    /// staging symptom; 415 is the sibling. These are NOT transient and NOT a
    /// refresh-token rejection.
    /// </summary>
    private static bool IsConfigurationError(int statusCode) =>
        statusCode is 406 or 415;

    /// <summary>A safe, non-identifying status category for logs.</summary>
    private static string CategoryOf(Exception ex) => ex switch
    {
        RingApiException { StatusCode: 429 } => "rate_limited",
        RingApiException { StatusCode: >= 500 } => "ring_5xx",
        RingApiException { StatusCode: { } s } => $"ring_{s}",
        TaskCanceledException or OperationCanceledException => "timeout",
        HttpRequestException => "network",
        _ => "unexpected",
    };

    private async Task MarkNeedsRelinkAsync(
        RingAccountLink link, string reason, CancellationToken cancellationToken)
    {
        link.NeedsRelink = true;
        try
        {
            await _store.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            // Another writer touched the row; needs_relink intent still recorded by them or retried later.
        }
        _logger.LogWarning("Ring token refresh rejected (reason={Reason}); marked needs_relink.", reason);
    }

    private void ApplyTokens(RingAccountLink link, RingTokenResult tokens)
    {
        link.EncryptedAccessToken = _protector.Protect(tokens.AccessToken);
        link.EncryptedRefreshToken = _protector.Protect(tokens.RefreshToken);
        link.TokenExpiresAt = tokens.ExpiresAt;
        link.Scopes = tokens.Scopes;
    }
}
