namespace Watchdog.Core.Domain;

/// <summary>
/// A Ring device belonging to a household. Unique on
/// (household_id, ring_device_id) so discovery upserts are idempotent.
/// </summary>
public class Device
{
    public Guid Id { get; set; }

    public Guid HouseholdId { get; set; }

    /// <summary>
    /// Opaque Ring device identifier. Neutral placeholder: the exact field
    /// name comes from the official Ring Partner API docs (see IRingApiClient).
    /// </summary>
    public string RingDeviceId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Device category as reported by Ring (e.g. doorbell, camera).</summary>
    public string? Kind { get; set; }

    /// <summary>Power source proven by Ring data; Unknown when Ring reports none.</summary>
    public PowerType PowerType { get; set; } = PowerType.Unknown;

    /// <summary>
    /// Owner-set power source (Battery or LinePowered), or null for Auto.
    /// Stored separately so discovery/health polling can never overwrite it:
    /// Ring does not report power for cameras/doorbells, so the owner is the
    /// only honest source for those devices.
    /// </summary>
    public PowerType? ManualPowerType { get; set; }

    /// <summary>Manual choice wins, else Ring-proven, else Unknown. Never invented.</summary>
    public PowerType EffectivePowerType => ManualPowerType ?? PowerType;

    /// <summary>Last time the device was seen online (UTC), if known.</summary>
    public DateTimeOffset? LastSeenAt { get; set; }

    /// <summary>Current online state as last observed (true = online).</summary>
    public bool? LastOnlineState { get; set; }
    /// <summary>
    /// Set when a successful full discovery no longer lists this device (removed
    /// from the Ring account). Not deleted, so health history is kept; cleared if
    /// the device returns. Removed devices are skipped by polling.
    /// </summary>
    public DateTimeOffset? RemovedAt { get; set; }

    // Navigation
    public Household? Household { get; set; }
    public ICollection<HealthSample> HealthSamples { get; set; } = new List<HealthSample>();
}
