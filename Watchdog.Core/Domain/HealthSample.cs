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

    public HealthSampleSource Source { get; set; }

    // Navigation
    public Device? Device { get; set; }
}
