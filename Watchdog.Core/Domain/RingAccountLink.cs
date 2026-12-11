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

    public Guid HouseholdId { get; set; }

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

    // Navigation
    public Household? Household { get; set; }
}
