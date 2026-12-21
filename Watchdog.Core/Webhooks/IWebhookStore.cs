using Watchdog.Core.Domain;

namespace Watchdog.Core.Webhooks;

/// <summary>
/// Persistence abstraction for webhook processing. Core defines the contract;
/// Infrastructure implements it over EF Core, including the provider-specific
/// unique-violation handling that backs idempotency. Keeping it here lets the
/// <see cref="WebhookProcessingService"/> stay free of EF Core.
///
/// The ingest path (<see cref="TryIngestAsync"/>) is transactional: the event
/// row and its outbox row are inserted in one transaction so either both commit
/// or neither does. Side effects run later from the outbox (see
/// <see cref="WebhookOutboxProcessor"/>), never inside the HTTP request.
/// </summary>
public interface IWebhookStore
{
    /// <summary>
    /// Inserts <paramref name="webhookEvent"/> in a single transaction. When
    /// <paramref name="enqueueOutbox"/> is true a <see cref="WebhookOutbox"/> row
    /// is inserted alongside it (so side effects run later); when false the event
    /// is stored as an audit-only row with NO outbox work (used for unknown
    /// account, foreign device, and unknown event type). Returns true if inserted,
    /// false if a duplicate already existed (unique violation caught, treated as
    /// success — nothing new is enqueued). Never throws on a duplicate.
    /// </summary>
    Task<bool> TryIngestAsync(WebhookEvent webhookEvent, bool enqueueOutbox, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the household linked to a Ring account id (an active, non-unlinked
    /// link), or null when no household owns that account.
    /// </summary>
    Task<Guid?> FindHouseholdByRingAccountIdAsync(string ringAccountId, CancellationToken cancellationToken = default);

    /// <summary>Returns up to <paramref name="batchSize"/> unprocessed outbox rows (oldest first).</summary>
    Task<IReadOnlyList<WebhookOutbox>> GetPendingOutboxAsync(int batchSize, CancellationToken cancellationToken = default);

    /// <summary>Loads the stored event for an outbox row, or null if it is gone.</summary>
    Task<WebhookEvent?> FindEventAsync(Guid webhookEventId, CancellationToken cancellationToken = default);

    /// <summary>Resolves a device by its Ring device id within a household, or null.</summary>
    Task<Device?> FindDeviceByRingIdAsync(Guid householdId, string ringDeviceId, CancellationToken cancellationToken = default);

    /// <summary>Resolves the household that owns a device id, or null if not ours.</summary>
    Task<Device?> FindDeviceByIdAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Handles an integration removal for a household: deletes the Ring tokens and
    /// marks the link unlinked so polling stops. Idempotent.
    /// </summary>
    Task RemoveIntegrationAsync(Guid householdId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records subscription state for a household from a subscription webhook.
    /// Stores state only (no paid gate). Idempotent per household.
    /// </summary>
    Task UpsertSubscriptionStateAsync(
        Guid householdId, string status, string? subType, string? planId, DateTimeOffset? expiresAt,
        CancellationToken cancellationToken = default);

    /// <summary>Adds a health sample (pending until <see cref="SaveChangesAsync"/>).</summary>
    void AddHealthSample(HealthSample sample);

    /// <summary>
    /// Inserts an alert relying on the UNIQUE index on webhook_event_id so a
    /// re-processed event never creates a second alert. Returns true if inserted,
    /// false if an alert for that event already existed.
    /// </summary>
    Task<bool> TryInsertAlertAsync(Alert alert, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the incident group id to use for a NEW alert in
    /// <paramref name="householdId"/> created at <paramref name="createdAt"/>:
    /// the group of the earliest existing alert in that household whose
    /// created_at is within <paramref name="window"/> of it, or null when there is
    /// no neighbor (the caller then starts a new group). Scoped to the household
    /// and deterministic off persisted created_at, so duplicate delivery / outbox
    /// retry reuse the same group.
    /// </summary>
    Task<Guid?> FindGroupIdWithinWindowAsync(
        Guid householdId, DateTimeOffset createdAt, TimeSpan window, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ensures exactly one pending incident-notification row exists for
    /// <paramref name="groupId"/> in <paramref name="householdId"/>, with
    /// first_event_at = <paramref name="firstEventAt"/>. No-op (and no second row)
    /// when one already exists — relies on the UNIQUE group_id index, so duplicate
    /// webhook delivery and outbox retries never create a second notification.
    /// </summary>
    /// <summary>Finds the alert already created for a webhook event, if any.</summary>
    Task<Alert?> FindAlertByWebhookEventAsync(
        Guid webhookEventId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ensures Vault snapshot/clip jobs for a camera alert. Unique per
    /// group/device/kind; sensor events create nothing.
    /// </summary>
    Task EnsureIncidentMediaAsync(
        Guid householdId, Guid groupId, Guid alertId, Guid deviceId,
        string eventType, string? subType, DateTimeOffset eventAt,
        DateTimeOffset now, CancellationToken cancellationToken = default);

    Task EnsureIncidentNotificationAsync(
        Guid householdId, Guid groupId, DateTimeOffset firstEventAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks one outbox row processed (stamps processed_at on both the outbox row
    /// and its event) and persists all pending changes in one SaveChanges.
    /// </summary>
    Task MarkOutboxProcessedAsync(WebhookOutbox outbox, DateTimeOffset processedAt, CancellationToken cancellationToken = default);

    /// <summary>Increments an outbox row's attempt counter and persists it.</summary>
    Task RecordOutboxAttemptAsync(WebhookOutbox outbox, CancellationToken cancellationToken = default);

    /// <summary>Persists pending changes (health sample, device state).</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
