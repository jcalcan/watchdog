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

    /// <summary>Owner plus active caregivers the owner enabled alert delivery for.</summary>
    Task<IReadOnlyList<string>> GetAlertRecipientEmailsAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Lists recent notifications for a household (for the settings/history view).</summary>
    Task<IReadOnlyList<IncidentNotification>> GetRecentNotificationsAsync(
        Guid householdId, int limit, CancellationToken cancellationToken = default);

    // --- Snooze controls ---

    /// <summary>Snoozes silencing delivery at <paramref name="instant"/> (household scoped).</summary>
    Task<IReadOnlyList<NotificationSnooze>> GetSnoozesActiveAtAsync(
        Guid householdId, DateTimeOffset instant, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a snooze, replacing any currently-active snooze for the same scope
    /// (household-wide or same device). Returns false when a device-scoped snooze
    /// names a device the household does not own.
    /// </summary>
    Task<bool> SetSnoozeAsync(NotificationSnooze snooze, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels the active snooze for a scope (null device = household-wide).
    /// Returns true when an active snooze was cancelled (resume now).
    /// </summary>
    Task<bool> CancelSnoozeAsync(
        Guid householdId, Guid? deviceId, DateTimeOffset now, CancellationToken cancellationToken = default);

    // --- Health Guardian ---

    /// <summary>Returns the device's current health-condition rows (all kinds).</summary>
    Task<IReadOnlyList<DeviceHealthCondition>> GetDeviceConditionsAsync(
        Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>Inserts or updates a device health-condition row.</summary>
    Task UpsertConditionAsync(DeviceHealthCondition condition, CancellationToken cancellationToken = default);

    /// <summary>
    /// Enqueues a health notification. Returns true if inserted, false if a row
    /// with the same dedupe key already existed (UNIQUE), so duplicate webhook,
    /// repeated polling, and retries never enqueue twice.
    /// </summary>
    Task<bool> TryEnqueueHealthNotificationAsync(
        HealthNotification notification, CancellationToken cancellationToken = default);

    /// <summary>Returns Pending health notifications whose backoff has elapsed, oldest first.</summary>
    Task<IReadOnlyList<HealthNotification>> GetDueHealthNotificationsAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default);

    /// <summary>Persists changes to a tracked health notification row.</summary>
    Task SaveHealthNotificationAsync(HealthNotification notification, CancellationToken cancellationToken = default);

    /// <summary>Returns the device name (for building a safe notification label), or null.</summary>
    Task<string?> GetDeviceNameAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>Returns the active (unresolved) conditions for a household (attention summary).</summary>
    Task<IReadOnlyList<DeviceHealthCondition>> GetActiveConditionsAsync(
        Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Returns the distinct household ids that currently have an active condition.</summary>
    Task<IReadOnlyList<Guid>> GetHouseholdsWithActiveConditionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the household's attention summary: one entry per active condition
    /// (device name, reason label, since, last sample time). Safe fields only.
    /// </summary>
    Task<IReadOnlyList<HealthAttention>> GetHealthAttentionAsync(
        Guid householdId, CancellationToken cancellationToken = default);

    // --- Web Push ---

    /// <summary>Upserts a browser push subscription by endpoint (household/user scoped).</summary>
    Task UpsertPushSubscriptionAsync(PushSubscription subscription, CancellationToken cancellationToken = default);

    /// <summary>Deletes this household's subscription for an endpoint. Returns true if removed.</summary>
    Task<bool> DeletePushSubscriptionAsync(
        Guid householdId, string endpoint, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PushSubscription>> GetPushSubscriptionsAsync(
        Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Creates a delivery row; false when (dedupe_key, subscription) already exists.</summary>
    Task<bool> TryCreatePushDeliveryAsync(PushDelivery delivery, CancellationToken cancellationToken = default);

    /// <summary>Pending deliveries whose backoff elapsed, with Subscription loaded, oldest first.</summary>
    Task<IReadOnlyList<PushDelivery>> GetDuePushDeliveriesAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default);

    Task SavePushDeliveryAsync(PushDelivery delivery, CancellationToken cancellationToken = default);

    /// <summary>Newest delivery for a household whose dedupe key starts with the prefix, or null.</summary>
    Task<PushDelivery?> GetLatestPushDeliveryAsync(
        Guid householdId, string dedupePrefix, CancellationToken cancellationToken = default);

    /// <summary>Prunes an expired subscription by id (deliveries keep history via SetNull).</summary>
    Task DeletePushSubscriptionByIdAsync(Guid subscriptionId, CancellationToken cancellationToken = default);
}

/// <summary>Attention-summary row (safe fields only; device name, not Ring id).</summary>
public sealed record HealthAttention(
    Guid DeviceId,
    string DeviceName,
    HealthConditionKind Kind,
    DateTimeOffset Since,
    DateTimeOffset LastSampleAt);
