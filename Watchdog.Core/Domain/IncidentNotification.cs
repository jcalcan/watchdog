namespace Watchdog.Core.Domain;

/// <summary>Lifecycle state of a per-incident notification.</summary>
public enum IncidentNotificationStatus
{
    /// <summary>Created; waiting out the collection window, then to be sent.</summary>
    Pending = 0,

    /// <summary>A single summary email was sent for this incident group.</summary>
    Sent = 1,

    /// <summary>Not sent on purpose (email off / quiet hours / muted / filtered).</summary>
    Suppressed = 2,

    /// <summary>Giving up after repeated transient send failures.</summary>
    Failed = 3,
}

/// <summary>
/// Exactly one notification record per incident group (UNIQUE group_id). Created
/// when the group's first alert lands; sent as a single summary email once the
/// 60-second collection window elapses, so grouped events produce one email, not
/// many. Idempotent: duplicate webhook delivery and outbox retries find the
/// existing row and never create a second one or send twice.
/// </summary>
public class IncidentNotification
{
    public Guid Id { get; set; }

    /// <summary>The incident group this notification covers. UNIQUE.</summary>
    public Guid GroupId { get; set; }

    public Guid HouseholdId { get; set; }

    /// <summary>When the group's first alert was recorded; the collection window starts here.</summary>
    public DateTimeOffset FirstEventAt { get; set; }

    public IncidentNotificationStatus Status { get; set; } = IncidentNotificationStatus.Pending;

    /// <summary>
    /// Safe category explaining a suppression (e.g. "email_disabled",
    /// "quiet_hours", "device_muted", "no_notifiable_event"). Null unless suppressed.
    /// </summary>
    public string? SuppressedReason { get; set; }

    /// <summary>When the summary email was sent (Sent status only).</summary>
    public DateTimeOffset? SentAt { get; set; }

    /// <summary>Transient send attempts so far; backs retry + give-up.</summary>
    public int AttemptCount { get; set; }

    /// <summary>Earliest time the next send may be attempted (backoff). Null = asap.</summary>
    public DateTimeOffset? NextAttemptAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
}
