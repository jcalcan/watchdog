namespace Watchdog.Core.Domain;

/// <summary>
/// A Watchdog user, identified by email. Authentication is passwordless (email
/// magic link), so there is no password hash here — the email inbox is the
/// factor and also the recovery path. Created on first verified sign-in.
/// </summary>
public class User
{
    public Guid Id { get; set; }

    /// <summary>Normalized (lowercased, trimmed) email. UNIQUE across users.</summary>
    public string Email { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Last successful sign-in (UTC), or null before the first.</summary>
    public DateTimeOffset? LastSignInAt { get; set; }

    // Navigation
    public ICollection<HouseholdMember> Memberships { get; set; } = new List<HouseholdMember>();
}
