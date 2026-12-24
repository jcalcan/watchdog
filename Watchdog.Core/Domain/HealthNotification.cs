namespace Watchdog.Core.Domain;

/// <summary>What happened for a health notification (the transition or a reminder).</summary>
public enum HealthTransition
{
    WentOffline = 0,
    Recovered = 1,
    LowBattery = 2,
    BatteryRecovered = 3,
    PoorSignal = 4,
    SignalImproved = 5,
    /// <summary>A repeat reminder that an active condition still persists.</summary>
    Reminder = 6,
}

/// <summary>Lifecycle of a health notification send.</summary>
public enum HealthNotificationStatus
{
    Pending = 0,
    Sent = 1,
    Suppressed = 2,
    Failed = 3,
}

/// <summary>
/// One queued health notification per transition (or reminder). A UNIQUE
/// <see cref="DedupeKey"/> makes creation idempotent under duplicate webhook,
/// repeated polling, and dispatcher retry: the same transition at the same
/// sample instant never enqueues twice. Sent with respect to quiet hours and
/// per-device mute; suppression records a safe reason category.
/// </summary>
public class HealthNotification
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid DeviceId { get; set; }

    public HealthConditionKind Kind { get; set; }
    public HealthTransition Transition { get; set; }

    /// <summary>
    /// Stable idempotency key: "{deviceId}:{kind}:{transition}:{occurredAtTicks}".
    /// UNIQUE across the table.
    /// </summary>
    public string DedupeKey { get; set; } = string.Empty;

    /// <summary>The honest sample time the transition was observed at.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>
    /// When the condition being recovered from began (recovery transitions
    /// only), so "back online" can state how long the device was offline.
    /// Captured at enqueue time: a later flap overwrites the condition row.
    /// </summary>
    public DateTimeOffset? ConditionSince { get; set; }

    public HealthNotificationStatus Status { get; set; } = HealthNotificationStatus.Pending;

    /// <summary>Safe suppression category (quiet_hours / device_muted / alert_disabled / no_recipient).</summary>
    public string? SuppressedReason { get; set; }

    public DateTimeOffset? SentAt { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
    public Device? Device { get; set; }
}
