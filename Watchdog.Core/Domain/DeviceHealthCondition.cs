namespace Watchdog.Core.Domain;

/// <summary>The kind of health condition tracked per device.</summary>
public enum HealthConditionKind
{
    Offline = 0,
    LowBattery = 1,
    PoorSignal = 2,
}

/// <summary>
/// The CURRENT state of one health condition for one device (one row per
/// (device, kind)). It is the dedupe + reminder anchor: a condition becomes
/// active on the entering transition and is cleared on the recovering
/// transition, so repeated polling / duplicate webhooks produce no extra
/// notifications. <see cref="LastNotifiedAt"/> drives the reminder interval.
/// </summary>
public class DeviceHealthCondition
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid DeviceId { get; set; }
    public HealthConditionKind Kind { get; set; }

    /// <summary>True while the condition is currently in effect.</summary>
    public bool Active { get; set; }

    /// <summary>When the active condition began (UTC).</summary>
    public DateTimeOffset Since { get; set; }

    /// <summary>The sample time that last updated this row (honest sample time).</summary>
    public DateTimeOffset LastSampleAt { get; set; }

    /// <summary>When a notification for this active condition was last sent (reminder anchor).</summary>
    public DateTimeOffset? LastNotifiedAt { get; set; }

    /// <summary>When the condition last cleared (UTC); null while active.</summary>
    public DateTimeOffset? ResolvedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
    public Device? Device { get; set; }
}
