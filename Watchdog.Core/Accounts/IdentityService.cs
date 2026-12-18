using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Accounts;

/// <summary>Result of verifying a magic-link token.</summary>
public sealed record SignInResult(
    bool Success,
    Guid UserId,
    Guid HouseholdId,
    string? SessionToken,
    DateTimeOffset SessionExpiresAt,
    string? ReturnPath = null)
{
    public static SignInResult Fail() => new(false, Guid.Empty, Guid.Empty, null, default);
}

/// <summary>Outcome of a magic-link request. Always neutral to the caller.</summary>
public enum MagicLinkRequestOutcome
{
    /// <summary>A link was issued and an email send was attempted.</summary>
    Issued,

    /// <summary>The per-email request rate limit was hit; no new link issued.</summary>
    RateLimited,
}

/// <summary>
/// Passwordless (email magic link) identity. Requesting a link reveals nothing
/// about whether an account exists; the caller always gets a neutral response.
/// Tokens are high-entropy, stored only as a SHA-256 hash, expire in 15 minutes,
/// and are single use. First verified sign-in creates the user, their household,
/// and the owner membership; a returning sign-in reuses them. Sessions are
/// server-side and revocable; the raw session token is returned once to be set
/// as a cookie and is stored only as a hash.
/// </summary>
public sealed class IdentityService
{
    public static readonly TimeSpan MagicLinkLifetime = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(14);

    /// <summary>Max magic-link requests per email within the rate window.</summary>
    public const int MaxLinksPerEmailWindow = 5;
    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(15);

    private readonly IIdentityStore _store;
    private readonly IEmailSender _email;
    private readonly IClock _clock;
    private readonly ILogger<IdentityService> _logger;

    public IdentityService(
        IIdentityStore store, IEmailSender email, IClock clock, ILogger<IdentityService> logger)
    {
        _store = store;
        _email = email;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Issues a magic link for <paramref name="rawEmail"/> and emails it, unless
    /// the per-email rate limit is hit. The outcome is for internal use only; the
    /// HTTP layer always returns the same neutral response regardless.
    /// <paramref name="buildUrl"/> turns the raw token into the link the user clicks.
    /// </summary>
    public async Task<MagicLinkRequestOutcome> RequestMagicLinkAsync(
        string rawEmail, Func<string, string> buildUrl, CancellationToken cancellationToken = default,
        string? returnPath = null)
    {
        var email = Normalize(rawEmail);
        var now = _clock.UtcNow;

        var recent = await _store.CountRecentMagicLinksAsync(email, now - RateWindow, cancellationToken);
        if (recent >= MaxLinksPerEmailWindow)
        {
            _logger.LogWarning("Magic-link request rate limited for an email.");
            return MagicLinkRequestOutcome.RateLimited;
        }

        var rawToken = GenerateToken();
        var token = new MagicLinkToken
        {
            Id = Guid.NewGuid(),
            Email = email,
            TokenHash = Sha256Hex(rawToken),
            CreatedAt = now,
            ExpiresAt = now + MagicLinkLifetime,
            ConsumedAt = null,
            // Bind the pending return path (e.g. /ring/link?nonce&time) to the
            // token so it survives opening the email in another tab/device.
            // Sanitized to a safe app-local path; never stored raw.
            ReturnPath = SanitizeReturnPath(returnPath),
        };
        await _store.AddMagicLinkAsync(token, cancellationToken);

        await _email.SendMagicLinkAsync(email, buildUrl(rawToken), cancellationToken);
        return MagicLinkRequestOutcome.Issued;
    }

    /// <summary>
    /// Verifies a presented raw token. Rejects malformed, unknown, expired, or
    /// already-consumed tokens. On success: consumes the token (single use),
    /// finds-or-creates the user + household + owner membership, and mints a new
    /// server-side session, returning its raw token once.
    /// </summary>
    public async Task<SignInResult> VerifyMagicLinkAsync(
        string? rawToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return SignInResult.Fail();
        }

        var now = _clock.UtcNow;
        var hash = Sha256Hex(rawToken.Trim());

        var token = await _store.FindMagicLinkByHashAsync(hash, cancellationToken);
        if (token is null || token.ConsumedAt is not null || token.ExpiresAt <= now)
        {
            // Unknown, reused, or expired — all indistinguishable to the caller.
            return SignInResult.Fail();
        }

        // Single use: consume before issuing the session.
        await _store.ConsumeMagicLinkAsync(token, now, cancellationToken);

        var user = await _store.FindUserByEmailAsync(token.Email, cancellationToken);
        Household household;
        if (user is null)
        {
            (user, household) = await _store.CreateUserWithHouseholdAsync(token.Email, now, cancellationToken);
        }
        else
        {
            var existing = await _store.FindOwnedHouseholdAsync(user.Id, cancellationToken);
            household = existing
                ?? (await _store.CreateUserWithHouseholdAsync(token.Email, now, cancellationToken)).Household;
        }

        await _store.TouchLastSignInAsync(user.Id, now, cancellationToken);

        var (sessionToken, session) = await CreateSessionAsync(user.Id, household.Id, now, cancellationToken);
        // Re-sanitize on the way out as defense in depth: the stored value is
        // already validated, but never trust persisted data to be a safe path.
        return new SignInResult(
            true, user.Id, household.Id, sessionToken, session.ExpiresAt,
            SanitizeReturnPath(token.ReturnPath));
    }

    /// <summary>
    /// Returns a SAFE app-local return path, or null. Accepts only a single
    /// leading slash followed by a non-slash (so "//evil.example" and absolute
    /// URLs are rejected), with no backslashes or control characters, and caps
    /// the length. This blocks open-redirect attempts through the return path.
    /// </summary>
    public static string? SanitizeReturnPath(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }
        var value = candidate.Trim();
        if (value.Length > 512)
        {
            return null;
        }
        // Must be a relative, app-local path: starts with "/", not "//", and has
        // no scheme, backslashes, or control characters.
        if (value[0] != '/' || value.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }
        foreach (var ch in value)
        {
            if (ch == '\\' || char.IsControl(ch))
            {
                return null;
            }
        }
        return value;
    }

    /// <summary>
    /// Mints a server-side session and returns its raw token (stored only hashed).
    /// Used at sign-in and for rotation.
    /// </summary>
    public async Task<(string RawToken, UserSession Session)> CreateSessionAsync(
        Guid userId, Guid householdId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var raw = GenerateToken();
        var session = new UserSession
        {
            Id = Guid.NewGuid(),
            TokenHash = Sha256Hex(raw),
            UserId = userId,
            HouseholdId = householdId,
            CreatedAt = now,
            ExpiresAt = now + SessionLifetime,
            RevokedAt = null,
        };
        await _store.AddSessionAsync(session, cancellationToken);
        return (raw, session);
    }

    /// <summary>Resolves the active session for a raw cookie token, or null.</summary>
    public async Task<UserSession?> ResolveSessionAsync(
        string? rawToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return null;
        }
        var session = await _store.FindSessionByHashAsync(Sha256Hex(rawToken.Trim()), cancellationToken);
        return session is not null && session.IsActiveAt(_clock.UtcNow) ? session : null;
    }

    /// <summary>Revokes a session (sign-out).</summary>
    public async Task SignOutAsync(UserSession session, CancellationToken cancellationToken = default) =>
        await _store.RevokeSessionAsync(session, _clock.UtcNow, cancellationToken);

    /// <summary>Normalizes an email for comparison and storage (trim + lowercase).</summary>
    public static string Normalize(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>256 bits of CSPRNG entropy, URL-safe Base64 (no padding).</summary>
    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Lowercase hex SHA-256 of a UTF-8 string.</summary>
    public static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
