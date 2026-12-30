namespace Watchdog.Core.Domain;

/// <summary>
/// A server-side, revocable session. The cookie carries only an opaque session
/// id's hash lookup key (the raw session secret is never stored); revoking is a
/// row update, so sign-out and rotation take effect immediately. Bound to a user
/// and the household they are acting in.
/// </summary>
public class UserSession
{
    public Guid Id { get; set; }

    /// <summary>
    /// Lowercase hex SHA-256 of the raw session token held in the cookie. UNIQUE.
    /// The raw token is never stored.
    /// </summary>
    public string TokenHash { get; set; } = string.Empty;

    public Guid UserId { get; set; }

    /// <summary>The household this session acts in (the user's owned household).</summary>
    public Guid HouseholdId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set on sign-out or rotation. A non-null value means the session is dead.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>True when the session is neither revoked nor expired at <paramref name="now"/>.</summary>
    public bool IsActiveAt(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;

    // Navigation
    public User? User { get; set; }
}
