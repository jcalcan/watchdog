using Watchdog.Core.Domain;

namespace Watchdog.Core.Dashboard;

/// <summary>A device as shown in the dashboard list, with its latest battery reading.</summary>
public sealed record DeviceView(
    Guid Id,
    string RingDeviceId,
    string Name,
    string? Kind,
    PowerType PowerType,
    bool? LastOnlineState,
    DateTimeOffset? LastSeenAt,
    int? LatestBatteryPercent);

/// <summary>A single health sample point for charting.</summary>
public sealed record HealthSampleView(
    DateTimeOffset SampledAt,
    bool OnlineState,
    int? BatteryPercent,
    string Source);

/// <summary>
/// Read model for the dashboard. EVERY query is scoped by household_id;
/// cross-household access is a security bug, not a feature.
/// </summary>
public interface IDashboardQueries
{
    /// <summary>Lists a household's devices with their latest battery reading.</summary>
    Task<IReadOnlyList<DeviceView>> GetDevicesAsync(
        Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a device's health samples ordered by sampled_at (ascending) for
    /// charting, optionally bounded by <paramref name="from"/>/<paramref name="to"/>.
    /// Returns null if the device does not belong to the household.
    /// </summary>
    Task<IReadOnlyList<HealthSampleView>?> GetDeviceHealthAsync(
        Guid householdId,
        Guid deviceId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken = default);
}
