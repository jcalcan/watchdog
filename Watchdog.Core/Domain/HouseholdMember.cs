namespace Watchdog.Core.Domain;

/// <summary>Role of a user within a household.</summary>
public enum HouseholdRole
{
    /// <summary>Full control of the household. Week-1 households have exactly one owner.</summary>
    Owner = 0,
}

/// <summary>
/// Links a <see cref="User"/> to a <see cref="Household"/> with a role. Week 1
/// uses a single owner per household, but this table (rather than a column on
/// households) leaves room for additional members later without a reshape.
/// </summary>
public class HouseholdMember
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid UserId { get; set; }
    public HouseholdRole Role { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
    public User? User { get; set; }
}
