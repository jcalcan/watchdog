namespace Watchdog.Core.Domain;

/// <summary>
/// A household's notification preferences (one row per household). Controls
/// whether incident emails are sent, a daily quiet-hours window (in the
/// household's IANA timezone), and an optional allow-list of event types that
/// are worth a notification. Per-device mutes live in <see cref="DeviceMute"/>.
/// </summary>
public class NotificationPreference
{
    public Guid HouseholdId { get; set; }

    /// <summary>Master switch: when false, no incident emails are sent.</summary>
    public bool EmailAlertsEnabled { get; set; } = true;

    /// <summary>Quiet-hours start (local time-of-day). Null disables quiet hours.</summary>
    public TimeOnly? QuietHoursStart { get; set; }

    /// <summary>Quiet-hours end (local time-of-day). Null disables quiet hours.</summary>
    public TimeOnly? QuietHoursEnd { get; set; }

    /// <summary>
    /// IANA timezone id (e.g. "America/Chicago") the quiet-hours window is
    /// evaluated in. Defaults to UTC when unset/invalid.
    /// </summary>
    public string? QuietHoursTimeZone { get; set; }

    /// <summary>
    /// Comma-separated allow-list of event types that warrant a notification
    /// (e.g. "motion_detected,button_press"). Empty/null means notify on ANY
    /// accepted event type. Unknown entries are simply never matched.
    /// </summary>
    public string? MinEventTypesCsv { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
}

/// <summary>
/// A per-device mute: incidents whose events are ALL on muted devices are
/// suppressed. One row per (household, device). Removing the row un-mutes.
/// </summary>
public class DeviceMute
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid DeviceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
    public Device? Device { get; set; }
}
