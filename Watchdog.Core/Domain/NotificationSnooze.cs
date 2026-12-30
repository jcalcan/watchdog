namespace Watchdog.Core.Domain;

/// <summary>
/// A time-boxed silence window for notification DELIVERY. A null
/// <see cref="DeviceId"/> silences the whole household; otherwise only that
/// device. Alerts and health conditions still record while snoozed — only
/// push/email delivery is suppressed, with a recorded reason. Times are UTC
/// instants, so expiry is timezone-safe and auto-resumes with no job: a snooze
/// is active exactly when StartsAt &lt;= t &lt; EndsAt and it was not cancelled
/// at or before t. Cancelled/expired rows are kept as history.
/// </summary>
public class NotificationSnooze
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }

    /// <summary>Null = silence all devices in the household.</summary>
    public Guid? DeviceId { get; set; }

    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Set when the user resumes early. Null while never cancelled.</summary>
    public DateTimeOffset? CancelledAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
    public Device? Device { get; set; }

    /// <summary>True when this snooze was silencing delivery at <paramref name="instant"/>.</summary>
    public bool IsActiveAt(DateTimeOffset instant) =>
        StartsAt <= instant && instant < EndsAt
        && (CancelledAt is null || CancelledAt.Value > instant);
}

/// <summary>Snooze duration bounds (custom durations are clamped by validation).</summary>
public static class SnoozeLimits
{
    public const int MinMinutes = 1;
    public const int MaxMinutes = 24 * 60;
}
