namespace Watchdog.Core.Domain;

/// <summary>
/// An OAuth account link between a household and a Ring account. Access and
/// refresh tokens are stored encrypted at rest; the encryption key comes from
/// the environment (TOKEN_ENCRYPTION_KEY), never from code. The React client
/// never sees these tokens (server-to-server only).
/// </summary>
public class RingAccountLink
{
    public Guid Id { get; set; }

    /// <summary>
    /// The household that owns this link. NULL while the token is still unclaimed
    /// (stored right after the Ring token exchange, before a signed-in Watchdog
    /// user claims it via the Account Link nonce). Assigned on a successful claim.
    /// </summary>
    public Guid? HouseholdId { get; set; }

    /// <summary>
    /// Opaque Ring account identifier. Neutral placeholder: the exact field
    /// name comes from the official Ring Partner API docs (see IRingApiClient).
    /// </summary>
    public string RingAccountId { get; set; } = string.Empty;

    /// <summary>Access token ciphertext. Never store or log plaintext tokens.</summary>
    public string EncryptedAccessToken { get; set; } = string.Empty;

    /// <summary>Refresh token ciphertext. Never store or log plaintext tokens.</summary>
    public string EncryptedRefreshToken { get; set; } = string.Empty;

    /// <summary>When the access token expires (UTC). Refresh before this.</summary>
    public DateTimeOffset TokenExpiresAt { get; set; }

    /// <summary>Granted OAuth scopes as reported by Ring (space/comma separated).</summary>
    public string? Scopes { get; set; }

    public DateTimeOffset LinkedAt { get; set; }

    /// <summary>Set when the user unlinks; tokens are deleted and polling stops.</summary>
    public DateTimeOffset? UnlinkedAt { get; set; }

    /// <summary>
    /// True when a token refresh has failed and the user must re-link. Surfaced
    /// in the UI instead of failing silently.
    /// </summary>
    public bool NeedsRelink { get; set; }

    // --- One-way account-linking lifecycle (L2-L6) ---

    /// <summary>
    /// Claim status in the one-way flow: a token is UNCLAIMED after exchange and
    /// becomes CLAIMED once the nonce is matched and the integration completed.
    /// Only UNCLAIMED tokens are candidates for nonce matching.
    /// </summary>
    public ClaimStatus ClaimStatus { get; set; } = ClaimStatus.Unclaimed;

    /// <summary>When the unclaimed token was created (UTC); drives the cleanup job.</summary>
    public DateTimeOffset? UnclaimedCreatedAt { get; set; }

    /// <summary>The nonce that claimed this link (recorded to reject replay).</summary>
    public string? ClaimNonce { get; set; }

    /// <summary>The nonce's millisecond timestamp when claimed (audit/replay).</summary>
    public long? ClaimNonceTimeMs { get; set; }

    // --- L7 refresh concurrency ---

    /// <summary>
    /// Optimistic-concurrency version. Incremented on each token update so two
    /// concurrent refreshes cannot both persist; the loser retries with the
    /// stored (newest) pair instead of re-refreshing.
    /// </summary>
    public int TokenVersion { get; set; }

    // Navigation
    public Household? Household { get; set; }
}

/// <summary>Claim state of a one-way account link.</summary>
public enum ClaimStatus
{
    Unclaimed = 0,
    Claimed = 1,
}
