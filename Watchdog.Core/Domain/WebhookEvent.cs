namespace Watchdog.Core.Domain;

/// <summary>
/// A received Ring webhook event, stored exactly once. The UNIQUE index on
/// <see cref="ProviderEventId"/> is the idempotency guarantee: a duplicate
/// delivery hits the unique violation and is treated as success (200), creating
/// no second row and no second alert. If Ring supplies no stable event id, the
/// dedupe key is derived from documented payload fields and the derivation is
/// documented in code (see FEAT-004 webhook handling).
/// </summary>
public class WebhookEvent
{
    public Guid Id { get; set; }

    /// <summary>Stable dedupe key. UNIQUE across the table.</summary>
    public string ProviderEventId { get; set; } = string.Empty;

    /// <summary>
    /// One of the four accepted types: motion_detected, button_press,
    /// device_online, device_offline. Validated before storage.
    /// </summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>The device this event is about, once resolved. Nullable until mapped.</summary>
    public Guid? DeviceId { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }
    /// <summary>
    /// The event's own timestamp (from the payload) when present, used by the
    /// outbox processor for out-of-order-safe device-state updates.
    /// </summary>
    public DateTimeOffset? EventTimeUtc { get; set; }

    /// <summary>
    /// Hash of the raw payload (not the payload itself) so we can detect
    /// tampering/debug without warehousing personal data.
    /// </summary>
    public string? RawPayloadHash { get; set; }

    /// <summary>When side effects (alert/health update) finished processing.</summary>
    public DateTimeOffset? ProcessedAt { get; set; }

    // Navigation
    public Device? Device { get; set; }
}
