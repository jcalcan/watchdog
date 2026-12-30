using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Beta;
using Watchdog.Core.Caregivers;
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

    /// <summary>
    /// Invite-only mode is on, the email has no account, and no valid
    /// email-bound beta invite was presented. No link issued. The HTTP layer
    /// still answers neutrally, so this reveals nothing to the caller.
    /// </summary>
    InviteRequired,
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

    /// <summary>
    /// Max failed sign-in-code attempts per issued token before its code is
    /// dead. A 6-digit code has only 10^6 values, so this cap (plus the
    /// per-email issue rate limit and 15-minute expiry) is what makes it safe.
    /// </summary>
    public const int MaxCodeAttempts = 5;
    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(15);

    private readonly IIdentityStore _store;
    private readonly IEmailSender _email;
    private readonly IClock _clock;
    private readonly ILogger<IdentityService> _logger;
    private readonly IBetaStore? _betaStore;
    private readonly BetaOptions _betaOptions;
    private readonly ICaregiverStore? _caregiverStore;

    public IdentityService(
        IIdentityStore store, IEmailSender email, IClock clock, ILogger<IdentityService> logger,
        IBetaStore? betaStore = null, BetaOptions? betaOptions = null,
        ICaregiverStore? caregiverStore = null)
    {
        _store = store;
        _email = email;
        _clock = clock;
        _logger = logger;
        _betaStore = betaStore;
        _betaOptions = (betaOptions ?? new BetaOptions()).Normalized();
        _caregiverStore = caregiverStore;
    }

    /// <summary>
    /// Issues a magic link for <paramref name="rawEmail"/> and emails it, unless
    /// the per-email rate limit is hit. The outcome is for internal use only; the
    /// HTTP layer always returns the same neutral response regardless.
    /// <paramref name="buildUrl"/> turns the raw token into the link the user clicks.
    /// </summary>
    public async Task<MagicLinkRequestOutcome> RequestMagicLinkAsync(
        string rawEmail, Func<string, string> buildUrl, CancellationToken cancellationToken = default,
        string? returnPath = null, string? inviteCode = null)
    {
        var email = Normalize(rawEmail);
        var now = _clock.UtcNow;

        // Invite-only gate: existing accounts and admins always sign in as
        // before. A NEW email needs a valid invite bound to that exact email;
        // anything else gets no link (and the caller still sees neutral 202).
        Guid? betaInviteId = null;
        // A valid caregiver invite is explicit owner consent for this exact
        // email, so it also satisfies invite-only signup. Bound to the token
        // and spent only when sign-in completes.
        Guid? caregiverInviteId = null;
        if (_caregiverStore is not null && !string.IsNullOrWhiteSpace(inviteCode))
        {
            var careInvite = await new CaregiverService(_caregiverStore, _clock)
                .ValidateInviteAsync(email, inviteCode, cancellationToken);
            caregiverInviteId = careInvite?.Id;
        }
        if (caregiverInviteId is null && _betaOptions.InviteOnly && !_betaOptions.BypassesInviteGate(email)
            && await _store.FindUserByEmailAsync(email, cancellationToken) is null)
        {
            var invite = _betaStore is null
                ? null
                : await new BetaService(_betaStore, _betaOptions, _clock)
                    .ValidateInviteAsync(email, inviteCode, cancellationToken);
            if (invite is null)
            {
                _logger.LogWarning("Magic-link request blocked: invite required for a new email.");
                return MagicLinkRequestOutcome.InviteRequired;
            }
            betaInviteId = invite.Id;
        }

        var recent = await _store.CountRecentMagicLinksAsync(email, now - RateWindow, cancellationToken);
        if (recent >= MaxLinksPerEmailWindow)
        {
            _logger.LogWarning("Magic-link request rate limited for an email.");
            return MagicLinkRequestOutcome.RateLimited;
        }

        var rawToken = GenerateToken();
        var tokenId = Guid.NewGuid();
        var signInCode = GenerateSignInCode();
        var token = new MagicLinkToken
        {
            Id = tokenId,
            Email = email,
            TokenHash = Sha256Hex(rawToken),
            CodeHash = CodeHashFor(tokenId, email, signInCode),
            CodeAttempts = 0,
            CreatedAt = now,
            ExpiresAt = now + MagicLinkLifetime,
            ConsumedAt = null,
            // Bind the pending return path (e.g. /ring/link?nonce&time) to the
            // token so it survives opening the email in another tab/device.
            // Sanitized to a safe app-local path; never stored raw.
            ReturnPath = SanitizeReturnPath(returnPath),
            BetaInviteId = betaInviteId,
            CaregiverInviteId = caregiverInviteId,
        };
        await _store.AddMagicLinkAsync(token, cancellationToken);

        await _email.SendMagicLinkAsync(email, buildUrl(rawToken), signInCode, cancellationToken);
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

        return await CompleteSignInAsync(token, now, cancellationToken);
    }

    /// <summary>
    /// Verifies a 6-digit sign-in code for an email (the PWA path: the code is
    /// typed into the installed app, so the session lands in the app instead of
    /// the system browser a magic link would open). The code shares the token
    /// row, 15-minute expiry, and single use with its link: redeeming either
    /// consumes both. A wrong code counts an attempt against every live token
    /// for the email, and a token's code dies after
    /// <see cref="MaxCodeAttempts"/> failures. Unknown email, wrong, expired,
    /// reused, and locked-out codes are indistinguishable to the caller.
    /// </summary>
    public async Task<SignInResult> VerifySignInCodeAsync(
        string? rawEmail, string? rawCode, CancellationToken cancellationToken = default)
    {
        var email = Normalize(rawEmail);
        var code = (rawCode ?? string.Empty).Trim();
        if (email.Length == 0 || code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            return SignInResult.Fail();
        }

        var now = _clock.UtcNow;
        var candidates = (await _store.FindUnconsumedMagicLinksByEmailAsync(email, cancellationToken))
            .Where(t => t.ExpiresAt > now && t.CodeHash is not null && t.CodeAttempts < MaxCodeAttempts)
            .ToList();
        if (candidates.Count == 0)
        {
            return SignInResult.Fail();
        }

        var match = candidates.FirstOrDefault(t =>
            CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(t.CodeHash!),
                Encoding.UTF8.GetBytes(CodeHashFor(t.Id, email, code))));
        if (match is null)
        {
            // Count the failure against every live code for this email so
            // guessing cannot rotate across simultaneously issued codes.
            foreach (var candidate in candidates)
            {
                candidate.CodeAttempts++;
            }
            await _store.RecordCodeAttemptsAsync(candidates, cancellationToken);
            _logger.LogWarning("Sign-in code verification failed for an email.");
            return SignInResult.Fail();
        }

        return await CompleteSignInAsync(match, now, cancellationToken);
    }

    /// <summary>
    /// Consumes the token (single use for link and code alike), finds-or-creates
    /// the user + household, and mints the session. Shared by both verify paths.
    /// </summary>
    private async Task<SignInResult> CompleteSignInAsync(
        MagicLinkToken token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var user = await _store.FindUserByEmailAsync(token.Email, cancellationToken);

        // Invite-only: a first sign-in must spend the invite bound at request
        // time. Checked before consuming anything, so a revoked/expired invite
        // fails neutrally and creates no account. Existing users unaffected.
        var spendInvite = user is null && _betaOptions.InviteOnly
            && !_betaOptions.BypassesInviteGate(token.Email)
            && token.CaregiverInviteId is null;
        if (spendInvite)
        {
            if (_betaStore is null || token.BetaInviteId is null
                || !await _betaStore.TryRedeemInviteAsync(
                    token.BetaInviteId.Value, token.Email, now, cancellationToken))
            {
                _logger.LogWarning("First sign-in blocked: beta invite missing or spent.");
                return SignInResult.Fail();
            }
        }

        // Single use: consume before issuing the session.
        await _store.ConsumeMagicLinkAsync(token, now, cancellationToken);

        Household household;
        if (user is null)
        {
            (user, household) = await _store.CreateUserWithHouseholdAsync(token.Email, now, cancellationToken);
            if (spendInvite && _betaStore is not null && token.BetaInviteId is not null)
            {
                await _betaStore.AttachRedemptionAsync(
                    token.BetaInviteId.Value, user.Id, household.Id, cancellationToken);
            }
        }
        else
        {
            var existing = await _store.FindOwnedHouseholdAsync(user.Id, cancellationToken);
            household = existing
                ?? (await _store.CreateUserWithHouseholdAsync(token.Email, now, cancellationToken)).Household;
        }

        // Caregiver invite: accept atomically, land session in the shared
        // household (view-only). Caregiver needs no Ring account. If the
        // invite was revoked/expired/spent since the link was requested, fail
        // neutrally; the magic-link token is already consumed either way.
        var sessionHouseholdId = household.Id;
        if (token.CaregiverInviteId is not null)
        {
            var accepted = _caregiverStore is null ? null
                : await _caregiverStore.TryAcceptInviteAsync(
                    token.CaregiverInviteId.Value, token.Email, user.Id, now, cancellationToken);
            if (accepted is null)
            {
                _logger.LogWarning("Caregiver invite acceptance failed at sign-in.");
                return SignInResult.Fail();
            }
            sessionHouseholdId = accepted.HouseholdId;
        }

        await _store.TouchLastSignInAsync(user.Id, now, cancellationToken);

        var (sessionToken, session) = await CreateSessionAsync(user.Id, sessionHouseholdId, now, cancellationToken);
        // Re-sanitize on the way out as defense in depth: the stored value is
        // already validated, but never trust persisted data to be a safe path.
        return new SignInResult(
            true, user.Id, sessionHouseholdId, sessionToken, session.ExpiresAt,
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

    /// <summary>Uniform 6-digit code (000000-999999) from the CSPRNG.</summary>
    private static string GenerateSignInCode() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    /// <summary>
    /// Hash of a sign-in code salted with the token id and email, so the stored
    /// value cannot be rainbow-tabled across tokens and a code only ever
    /// matches the token (and email) it was issued for.
    /// </summary>
    private static string CodeHashFor(Guid tokenId, string email, string code) =>
        Sha256Hex($"{tokenId:N}:{email}:{code}");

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
