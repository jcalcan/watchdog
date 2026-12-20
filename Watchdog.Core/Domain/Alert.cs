namespace Watchdog.Core.Domain;

/// <summary>
/// A ranked alert derived from a webhook event (Verified Alerts pillar).
/// </summary>
public class Alert
{
    public Guid Id { get; set; }

    public Guid HouseholdId { get; set; }

    public Guid DeviceId { get; set; }

    /// <summary>The webhook event that produced this alert (one alert per event).</summary>
    public Guid WebhookEventId { get; set; }

    /// <summary>Rank/score used to order alerts so users stop muting everything.</summary>
    public double Score { get; set; }

    /// <summary>Machine-readable reason codes explaining the rank.</summary>
    public string? ReasonCodes { get; set; }

    /// <summary>
    /// Incident grouping key. Alerts in the same household whose <see cref="CreatedAt"/>
    /// fall within a 60-second window share one group id, so the UI can show one
    /// incident card spanning multiple devices and event types while the
    /// individual alerts are preserved. Assigned at insert time from the already
    /// persisted alerts, so it is idempotent under duplicate delivery / retry.
    /// </summary>
    public Guid GroupId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? AcknowledgedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
    public Device? Device { get; set; }
    public WebhookEvent? WebhookEvent { get; set; }
}
