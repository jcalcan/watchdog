namespace Watchdog.Core.Domain;

/// <summary>
/// A Ring household: the tenancy boundary for all user data. Every user-data
/// table carries a <c>household_id</c> and every query filters by it;
/// cross-household access is a security bug, not a feature.
/// </summary>
public class Household
{
    public Guid Id { get; set; }

    /// <summary>When the household record was created (UTC).</summary>
    public DateTimeOffset CreatedAt { get; set; }

    // Navigation
    public ICollection<Device> Devices { get; set; } = new List<Device>();
    public ICollection<RingAccountLink> RingAccountLinks { get; set; } = new List<RingAccountLink>();
}
