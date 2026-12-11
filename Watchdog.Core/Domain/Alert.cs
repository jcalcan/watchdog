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

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? AcknowledgedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
    public Device? Device { get; set; }
    public WebhookEvent? WebhookEvent { get; set; }
}
