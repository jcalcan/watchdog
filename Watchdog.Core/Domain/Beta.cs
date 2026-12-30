namespace Watchdog.Core.Domain;

/// <summary>
/// A single-use, email-bound beta invite. Only the SHA-256 hash of the raw
/// invite code is stored; the raw code is shown to the admin exactly once at
/// creation (inside the invite link) and never persisted or logged.
/// </summary>
public class BetaInvite
{
    public Guid Id { get; set; }

    /// <summary>Normalized email this invite may be redeemed by, and only by.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Lowercase hex SHA-256 of the raw invite code. UNIQUE.</summary>
    public string CodeHash { get; set; } = string.Empty;

    /// <summary>Normalized admin email that created the invite.</summary>
    public string CreatedByEmail { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set when redeemed at first sign-in. Non-null means spent.</summary>
    public DateTimeOffset? RedeemedAt { get; set; }
    public Guid? RedeemedUserId { get; set; }
    public Guid? RedeemedHouseholdId { get; set; }

    /// <summary>Set when an admin revokes the invite before redemption.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    public bool IsActiveAt(DateTimeOffset now) =>
        RedeemedAt is null && RevokedAt is null && ExpiresAt > now;

    public string StatusAt(DateTimeOffset now) =>
        RedeemedAt is not null ? "redeemed"
        : RevokedAt is not null ? "revoked"
        : ExpiresAt <= now ? "expired"
        : "pending";
}

/// <summary>
/// In-app beta feedback from a signed-in household. Household-scoped like all
/// user data; deleted with the account. Never contains Ring payloads.
/// </summary>
public class BetaFeedback
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid UserId { get; set; }

    /// <summary>1 (poor) to 5 (great).</summary>
    public int Rating { get; set; }

    /// <summary>bug | confusing | missing | praise | other</summary>
    public string Category { get; set; } = "other";

    public string Message { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}
