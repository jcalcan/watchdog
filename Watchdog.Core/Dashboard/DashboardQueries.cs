using Watchdog.Core.Domain;

namespace Watchdog.Core.Dashboard;

/// <summary>A device as shown in the dashboard list, with its latest battery reading.</summary>
public sealed record DeviceView(
    Guid Id,
    string RingDeviceId,
    string Name,
    string? Kind,
    PowerType PowerType,
    PowerType RingPowerType,
    PowerType? ManualPowerType,
    bool? LastOnlineState,
    DateTimeOffset? LastSeenAt,
    int? LatestBatteryPercent,
    DateTimeOffset? RemovedAt,
    string? LatestSignalStrength,
    DateTimeOffset? LatestSampledAt,
    IReadOnlyList<DeviceAttentionView> Attention);

/// <summary>One active health condition on a device card (safe fields only).</summary>
public sealed record DeviceAttentionView(
    string Kind,
    string Reason,
    DateTimeOffset Since,
    DateTimeOffset LastSampleAt);

/// <summary>
/// A single alert for the UI feed. Carries ONLY safe fields: the Watchdog alert
/// id (our own GUID, not a Ring id), the device NAME (not the Ring device id),
/// the event type and sub_type (Ring category strings, not payloads), the event
/// and created timestamps, and the incident group id (our own GUID). No Ring
/// account/device ids, payloads, tokens, or secrets.
/// </summary>
public sealed record AlertView(
    Guid Id,
    string DeviceName,
    string EventType,
    string? SubType,
    DateTimeOffset? EventTimeUtc,
    DateTimeOffset CreatedAt,
    Guid GroupId);

/// <summary>A page of alerts plus an optional cursor for the next page.</summary>
public sealed record AlertPage(
    IReadOnlyList<AlertView> Alerts,
    string? NextCursor);

/// <summary>
/// One device currently needing attention: the device NAME (not Ring id), the
/// condition reason label, since when, and the last honest sample time. Safe
/// fields only.
/// </summary>
public sealed record HealthAttentionView(
    Guid DeviceId,
    string DeviceName,
    string Reason,
    DateTimeOffset Since,
    DateTimeOffset LastSampleAt);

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
    /// Sets (Battery/LinePowered) or clears (null = Auto) the owner power
    /// source for one household device. Returns false when the device is not
    /// in the household. Discovery/health never touch this value.
    /// </summary>
    Task<bool> SetManualPowerTypeAsync(
        Guid householdId, Guid deviceId, PowerType? manualPowerType,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a household's alerts newest-first, bounded by <paramref name="limit"/>
    /// (clamped to <see cref="DashboardLimits.MaxAlerts"/>). <paramref name="cursor"/>
    /// is an opaque token from a prior page's NextCursor; pass null for the first
    /// page. Scoped to the household; returns only safe <see cref="AlertView"/>
    /// fields. Never exposes Ring ids, payloads, tokens, or secrets.
    /// </summary>
    Task<AlertPage> GetAlertsAsync(
        Guid householdId, int limit, string? cursor, CancellationToken cancellationToken = default);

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

    /// <summary>
    /// Derived onboarding progress for the household: Ring link state, active
    /// device count, push subscription count, and when a test push last sent.
    /// No separate progress table; every step reflects real rows, so it can
    /// never claim a step the household has not actually completed.
    /// </summary>
    Task<OnboardingStatusView> GetOnboardingStatusAsync(
        Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Incident Vault list: incidents newest-first, filtered by device, event
    /// type, date range, and free-text search over device name / event type /
    /// sub-type. Household-scoped, safe fields only.
    /// </summary>
    Task<IReadOnlyList<IncidentSummaryView>> GetIncidentsAsync(
        Guid householdId, IncidentFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Incident Vault detail for one group, or null when the group does not
    /// belong to the household. Legacy empty-group alerts resolve by alert id.
    /// </summary>
    Task<IncidentDetailView?> GetIncidentDetailAsync(
        Guid householdId, Guid groupId, CancellationToken cancellationToken = default);
}

// --- Incident Vault -------------------------------------------------------

/// <summary>Vault list filter. All fields optional; dates bound incident start.</summary>
public sealed record IncidentFilter(
    Guid? DeviceId, string? EventType, DateTimeOffset? From, DateTimeOffset? To,
    string? Search, int Limit);

/// <summary>One incident in the vault list (safe fields only).</summary>
public sealed record IncidentSummaryView(
    Guid GroupId,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    int EventCount,
    IReadOnlyList<string> DeviceNames,
    IReadOnlyList<string> EventTypes,
    string? NotificationStatus,
    string? SuppressedReason);

/// <summary>One entry on an incident timeline (alert, health, or delivery).</summary>
public sealed record IncidentTimelineEntry(
    DateTimeOffset At,
    string Kind,
    string Title,
    string? Detail,
    string? DeviceName);

/// <summary>One Vault snapshot/clip status. Bytes are served separately, authenticated.</summary>
public sealed record IncidentMediaView(
    Guid Id,
    string Kind,
    string Status,
    string? UnavailableReason,
    string DeviceName,
    DateTimeOffset EventAt,
    string? ContentType,
    string? FileName,
    long? SizeBytes,
    string? Sha256,
    DateTimeOffset? MediaTimestampAt,
    long? MediaDurationMs,
    int AttemptCount,
    DateTimeOffset? NextAttemptAt,
    DateTimeOffset? FetchedAt,
    DateTimeOffset? ExpiresAt);

/// <summary>
/// Durable incident detail: grouped alerts, overlapping health conditions,
/// notification delivery/suppression history, and Vault media status.
/// Sensor-only incidents are timeline-only because sensors have no camera.
/// </summary>
public sealed record IncidentDetailView(
    Guid GroupId,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    IReadOnlyList<AlertView> Alerts,
    IReadOnlyList<IncidentTimelineEntry> Timeline,
    string? NotificationStatus,
    string? SuppressedReason,
    DateTimeOffset? NotificationSentAt,
    string MediaNote,
    IReadOnlyList<IncidentMediaView> Media);

/// <summary>Limits for dashboard chart queries.</summary>
public static class DashboardLimits
{
    /// <summary>Max sample points returned per series, to bound payload size.</summary>
    public const int MaxPoints = 5000;

    /// <summary>Default alerts page size when the caller does not specify one.</summary>
    public const int DefaultAlerts = 50;

    /// <summary>Hard upper bound on an alerts page, so a caller cannot ask for everything.</summary>
    public const int MaxAlerts = 200;

    /// <summary>Hard upper bound on vault incidents returned per query.</summary>
    public const int MaxIncidents = 100;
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

/// <summary>
/// Guided onboarding progress, derived honestly from real household rows.
/// Carries counts and safe timestamps only; never Ring ids or endpoints.
/// </summary>
public sealed record OnboardingStatusView(
    string LinkState,
    int DeviceCount,
    int PushSubscriptionCount,
    DateTimeOffset? TestPushSentAt)
{
    public bool RingLinked => LinkState == LinkStatus.Claimed;
    public bool DevicesDiscovered => DeviceCount > 0;
    public bool PhoneAlertsEnabled => PushSubscriptionCount > 0;
    public bool TestAlertSent => TestPushSentAt is not null;
    public bool Complete => RingLinked && DevicesDiscovered && PhoneAlertsEnabled && TestAlertSent;
}
