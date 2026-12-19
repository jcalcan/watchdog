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
    int? LatestBatteryPercent,
    DateTimeOffset? RemovedAt,
    string? LatestSignalStrength,
    DateTimeOffset? LatestSampledAt);

/// <summary>A single health sample point for charting.</summary>
public sealed record HealthSampleView(
    DateTimeOffset SampledAt,
    bool OnlineState,
    int? BatteryPercent,
    string? SignalStrength,
    string Source);

/// <summary>One point on the battery series (never null battery).</summary>
public sealed record BatteryPoint(DateTimeOffset SampledAt, int BatteryPercent);

/// <summary>One point on the online/offline series.</summary>
public sealed record OnlinePoint(DateTimeOffset SampledAt, bool Online);

/// <summary>One point on the signal-strength series (text value).</summary>
public sealed record SignalPoint(DateTimeOffset SampledAt, string Value);

/// <summary>
/// Per-device health history split into the three chartable series. Battery
/// excludes null points so the battery line is not broken by line-powered or
/// unreported readings.
/// </summary>
public sealed record DeviceHealthHistory(
    IReadOnlyList<BatteryPoint> Battery,
    IReadOnlyList<OnlinePoint> Online,
    IReadOnlyList<SignalPoint> Signal);

/// <summary>Thrown when a chart query's time range is invalid (from after to).</summary>
public sealed class InvalidTimeRangeException : Exception
{
    public InvalidTimeRangeException(string message) : base(message) { }
}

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
    /// Returns null if the device does not belong to the household. Throws
    /// <see cref="InvalidTimeRangeException"/> if from is after to.
    /// </summary>
    Task<IReadOnlyList<HealthSampleView>?> GetDeviceHealthAsync(
        Guid householdId,
        Guid deviceId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a device's health history split into battery / online / signal
    /// series (battery excludes null points), oldest first. Returns null if the
    /// device is not in the household. Throws on an invalid time range.
    /// </summary>
    Task<DeviceHealthHistory?> GetDeviceHistoryAsync(
        Guid householdId,
        Guid deviceId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the household's Ring link state (state + safe timestamps only).
    /// Scoped to the household; never exposes the Ring account id, tokens, nonce,
    /// scopes, or any secret.
    /// </summary>
    Task<LinkStatusView> GetLinkStatusAsync(
        Guid householdId, CancellationToken cancellationToken = default);
}

/// <summary>Limits for dashboard chart queries.</summary>
public static class DashboardLimits
{
    /// <summary>Max sample points returned per series, to bound payload size.</summary>
    public const int MaxPoints = 5000;
}

/// <summary>
/// The household's Ring link state for the UI. Carries ONLY the state and safe
/// timestamps — never the Ring account id, tokens, nonce, scopes, or any secret.
/// </summary>
public sealed record LinkStatusView(
    string State,
    DateTimeOffset? LinkedAt,
    DateTimeOffset? UnlinkedAt);

/// <summary>The four UI-facing link states.</summary>
public static class LinkStatus
{
    public const string Unlinked = "unlinked";
    public const string Awaiting = "awaiting";
    public const string Claimed = "claimed";
    public const string NeedsRelink = "needs_relink";
}
