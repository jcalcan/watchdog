using Watchdog.Core.Vault;

namespace Watchdog.Core.Accounts;

/// <summary>
/// Account data portability + self-service deletion. Export returns SAFE
/// fields only: never Ring account/device ids, Ring tokens, session or
/// sign-in hashes, push endpoints/keys, webhook provider ids/payload hashes,
/// or secrets. Media bytes are fetched one item at a time by the caller so a
/// full-account export never holds every clip in memory.
/// </summary>
public interface IAccountDataService
{
    /// <summary>All exportable household data (media as metadata only), or null if not a member.</summary>
    Task<AccountExportData?> GetExportAsync(
        Guid userId, Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Stored bytes for one ready media item in the household, or null.</summary>
    Task<byte[]?> GetMediaBytesAsync(
        Guid householdId, Guid mediaId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens one ready media item as a stream (bytea or object storage),
    /// household-scoped, so export copies one item at a time.
    /// </summary>
    Task<VaultMediaReadResult?> OpenMediaStreamAsync(
        Guid householdId, Guid mediaId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Emails a fresh 6-digit deletion confirmation code to the account owner.
    /// Owner-only and rate limited per user.
    /// </summary>
    Task<DeletionCodeOutcome> RequestDeletionCodeAsync(
        Guid userId, Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Irreversibly deletes the household and (when no memberships remain)
    /// the user, after typed DELETE confirmation plus a valid emailed code.
    /// Local deletion never depends on Ring being reachable: stored Ring
    /// tokens are deleted with the link row, and the user is told to also
    /// remove the integration in Ring (one-way integrations cannot be
    /// deleted by the partner API).
    /// </summary>
    Task<AccountDeletionOutcome> DeleteAccountAsync(
        Guid userId, Guid householdId, string? confirmation, string? code,
        CancellationToken cancellationToken = default);
}

public enum DeletionCodeOutcome
{
    Sent,
    NotOwner,
    RateLimited,
    EmailFailed,
}

public enum AccountDeletionOutcome
{
    Deleted,
    NotOwner,
    InvalidConfirmation,
    InvalidCode,
    /// <summary>Object-storage delete failed; account not deleted, retry.</summary>
    StorageFailed,
}

/// <summary>Safe account/household metadata for export.</summary>
public sealed record AccountExportAccount(
    string Email,
    DateTimeOffset UserCreatedAt,
    DateTimeOffset? LastSignInAt,
    Guid HouseholdId,
    DateTimeOffset HouseholdCreatedAt,
    string Role,
    string RingLinkState,
    DateTimeOffset? RingLinkedAt,
    DateTimeOffset? RingUnlinkedAt,
    AccountExportSubscription? Subscription);

public sealed record AccountExportSubscription(
    string Plan, string Status, int PriceCents, bool FoundingOffer,
    DateTimeOffset? CurrentPeriodEnd, DateTimeOffset? ExpiresAt);

public sealed record AccountExportDevice(
    Guid Id, string Name, string? Kind, string PowerType,
    string? ManualPowerType,
    bool? LastOnlineState, DateTimeOffset? LastSeenAt, DateTimeOffset? RemovedAt);

public sealed record AccountExportAlert(
    Guid Id, Guid GroupId, string DeviceName, string EventType, string? SubType,
    DateTimeOffset? EventTimeUtc, DateTimeOffset CreatedAt, double Score,
    string? ReasonCodes, DateTimeOffset? AcknowledgedAt);

public sealed record AccountExportIncident(
    Guid GroupId, DateTimeOffset StartedAt, DateTimeOffset EndedAt, int EventCount,
    IReadOnlyList<string> DeviceNames, IReadOnlyList<string> EventTypes,
    string? NotificationStatus, string? SuppressedReason, DateTimeOffset? NotificationSentAt);

public sealed record AccountExportHealthSample(
    string DeviceName, DateTimeOffset SampledAt, bool OnlineState,
    int? BatteryPercent, string? SignalStrength, string Source,
    DateTimeOffset? EventTimeUtc);

public sealed record AccountExportHealthCondition(
    string DeviceName, string Kind, bool Active, DateTimeOffset Since,
    DateTimeOffset LastSampleAt, DateTimeOffset? LastNotifiedAt, DateTimeOffset? ResolvedAt);

public sealed record AccountExportHealthNotification(
    string DeviceName, string Kind, string Transition, DateTimeOffset OccurredAt,
    string Status, string? SuppressedReason, DateTimeOffset? SentAt, int AttemptCount);

public sealed record AccountExportPreferences(
    bool EmailAlertsEnabled, bool PushAlertsEnabled,
    string? QuietHoursStart, string? QuietHoursEnd, string? QuietHoursTimeZone,
    string? MinEventTypesCsv, bool DeviceOfflineAlertsEnabled,
    int? LowBatteryThreshold, bool PoorSignalAlertsEnabled,
    int? ReminderIntervalMinutes, DateTimeOffset UpdatedAt);

public sealed record AccountExportSnooze(
    string? DeviceName, DateTimeOffset StartsAt, DateTimeOffset EndsAt,
    DateTimeOffset CreatedAt, DateTimeOffset? CancelledAt);

public sealed record AccountExportPushDelivery(
    string Title, string Body, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt, int AttemptCount);

public sealed record AccountExportWebhookEvent(
    string EventType, string? SubType, string? DeviceName,
    DateTimeOffset ReceivedAt, DateTimeOffset? EventTimeUtc, DateTimeOffset? ProcessedAt);

public sealed record AccountExportPacket(
    string Title, DateTimeOffset CreatedAt, DateTimeOffset? ExportedAt,
    IReadOnlyList<AccountExportPacketItem> Items);

public sealed record AccountExportBetaFeedback(
    int Rating, string Category, string Message, DateTimeOffset CreatedAt);

public sealed record AccountExportPacketItem(
    string DeviceName, string MediaKind, DateTimeOffset CapturedAt);

/// <summary>Vault media metadata; <see cref="ZipPath"/> is set only for ready items.</summary>
public sealed record AccountExportMedia(
    Guid Id, Guid GroupId, string DeviceName, string Kind, string Status,
    string? UnavailableReason, string EventType, string? SubType,
    DateTimeOffset EventAt, string? ContentType, string? FileName,
    long? SizeBytes, string? Sha256, DateTimeOffset? FetchedAt,
    DateTimeOffset? ExpiresAt, string? ZipPath);

/// <summary>The complete safe export payload (media bytes streamed separately).</summary>
public sealed record AccountExportData(
    AccountExportAccount Account,
    IReadOnlyList<AccountExportDevice> Devices,
    IReadOnlyList<AccountExportAlert> Alerts,
    IReadOnlyList<AccountExportIncident> Incidents,
    IReadOnlyList<AccountExportHealthSample> HealthSamples,
    IReadOnlyList<AccountExportHealthCondition> HealthConditions,
    IReadOnlyList<AccountExportHealthNotification> HealthNotifications,
    AccountExportPreferences? Preferences,
    IReadOnlyList<string> MutedDeviceNames,
    IReadOnlyList<AccountExportSnooze> Snoozes,
    int PushSubscriptionCount,
    IReadOnlyList<DateTimeOffset> PushSubscriptionCreatedAt,
    IReadOnlyList<AccountExportPushDelivery> PushDeliveries,
    IReadOnlyList<AccountExportWebhookEvent> WebhookEvents,
    IReadOnlyList<AccountExportPacket> Packets,
    IReadOnlyList<AccountExportMedia> Media,
    IReadOnlyList<AccountExportBetaFeedback>? BetaFeedback = null);
