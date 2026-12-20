using Watchdog.Core.Domain;

namespace Watchdog.Core.Notifications;

/// <summary>A household alert as needed by the notification pipeline (safe fields).</summary>
public sealed record NotificationAlert(
    Guid Id,
    Guid GroupId,
    Guid DeviceId,
    string DeviceName,
    string EventType,
    string? SubType,
    DateTimeOffset CreatedAt);

/// <summary>
/// Persistence for notification preferences, per-device mutes, and the
/// per-incident notification records. Core defines the contract; Infrastructure
/// implements it over EF Core. Every method is household-scoped.
/// </summary>
public interface INotificationStore
{
    /// <summary>Returns the household's preferences, or null when none are stored yet.</summary>
    Task<NotificationPreference?> GetPreferenceAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Inserts or updates the household's preferences.</summary>
    Task UpsertPreferenceAsync(NotificationPreference preference, CancellationToken cancellationToken = default);

    /// <summary>Returns the device ids currently muted for a household.</summary>
    Task<IReadOnlyList<Guid>> GetMutedDeviceIdsAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Replaces the household's muted-device set with <paramref name="deviceIds"/>.</summary>
    Task SetMutedDevicesAsync(
        Guid householdId, IReadOnlyList<Guid> deviceIds, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ensures an <see cref="IncidentNotification"/> exists for <paramref name="groupId"/>.
    /// Returns true if it created the row, false if one already existed. Relies on
    /// the UNIQUE group_id index so concurrent callers / retries never duplicate.
    /// </summary>
    Task<bool> TryCreatePendingNotificationAsync(
        IncidentNotification notification, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns Pending notifications whose collection window has elapsed and whose
    /// next-attempt time (if any) has passed, oldest first, up to <paramref name="batchSize"/>.
    /// </summary>
    Task<IReadOnlyList<IncidentNotification>> GetDueNotificationsAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default);

    /// <summary>Returns the alerts belonging to an incident group (newest first).</summary>
    Task<IReadOnlyList<NotificationAlert>> GetGroupAlertsAsync(
        Guid householdId, Guid groupId, CancellationToken cancellationToken = default);

    /// <summary>Persists changes to a tracked notification row.</summary>
    Task SaveNotificationAsync(IncidentNotification notification, CancellationToken cancellationToken = default);

    /// <summary>Resolves the owner email for a household, or null if none.</summary>
    Task<string?> GetOwnerEmailAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Lists recent notifications for a household (for the settings/history view).</summary>
    Task<IReadOnlyList<IncidentNotification>> GetRecentNotificationsAsync(
        Guid householdId, int limit, CancellationToken cancellationToken = default);
}
