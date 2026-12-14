namespace Watchdog.Core.Domain;

/// <summary>
/// A single-use email magic-link token. The raw token is emailed to the user and
/// never stored; only its SHA-256 hash is persisted, so a database leak does not
/// hand an attacker usable links. Expires 15 minutes after issue and can be
/// consumed exactly once.
/// </summary>
public class MagicLinkToken
{
    public Guid Id { get; set; }

    /// <summary>Normalized email the link was issued for.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>
    /// Lowercase hex SHA-256 of the raw token. UNIQUE. The raw token is never
    /// stored; verification hashes the presented token and looks it up here.
    /// </summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set when the token is redeemed. A non-null value means single-use spent.</summary>
    public DateTimeOffset? ConsumedAt { get; set; }
}
