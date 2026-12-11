namespace Watchdog.Core.Domain;

/// <summary>
/// A pending OAuth CSRF state token issued by BeginLink and consumed exactly
/// once by CompleteLink. Stored server-side so the callback can validate that
/// the <c>state</c> it receives was one Watchdog actually issued, and for which
/// household. Single-use and time-limited.
/// </summary>
public class RingLinkState
{
    public Guid Id { get; set; }

    /// <summary>The household that began the link.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>The opaque, high-entropy state value echoed back on the callback.</summary>
    public string State { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When this state stops being valid (UTC).</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set when the state has been consumed so it cannot be replayed.</summary>
    public DateTimeOffset? ConsumedAt { get; set; }
}
