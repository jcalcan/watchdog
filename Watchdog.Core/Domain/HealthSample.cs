namespace Watchdog.Core.Domain;

/// <summary>
/// A point-in-time health reading for a device. Because Ring has no battery
/// webhook, battery level is polled on a schedule and stored here; online/offline
/// webhooks also write samples. Indexed on (device_id, sampled_at) for charting.
/// </summary>
public class HealthSample
{
    public Guid Id { get; set; }

    public Guid DeviceId { get; set; }

    public DateTimeOffset SampledAt { get; set; }

    /// <summary>Online state at sample time (true = online).</summary>
    public bool OnlineState { get; set; }

    /// <summary>Battery percentage 0-100, or null for line-powered/unknown.</summary>
    public int? BatteryPercent { get; set; }

    /// <summary>
    /// Signal strength as Ring reports it, kept as free TEXT (e.g. "good") until
    /// office hours confirms the value vocabulary (OH#25). Null when absent.
    /// </summary>
    public string? SignalStrength { get; set; }
    /// <summary>
    /// The device's own reported time when present and real. A never-reported
    /// epoch (1970-01-01) is treated as "no real time" and stored as null.
    /// </summary>
    public DateTimeOffset? EventTimeUtc { get; set; }
    public HealthSampleSource Source { get; set; }

    // Navigation
    public Device? Device { get; set; }
}
