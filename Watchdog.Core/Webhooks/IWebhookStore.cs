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
    /// Inserts <paramref name="webhookEvent"/> AND a <see cref="WebhookOutbox"/>
    /// row for it in a single transaction, relying on the UNIQUE index on
    /// provider_event_id. Returns true if the pair was inserted, false if a
    /// duplicate already existed (the unique violation is caught and treated as
    /// success per the idempotency rule — nothing new is enqueued). Never throws
    /// on a duplicate.
    /// </summary>
    Task<bool> TryIngestAsync(WebhookEvent webhookEvent, CancellationToken cancellationToken = default);

    /// <summary>Returns up to <paramref name="batchSize"/> unprocessed outbox rows (oldest first).</summary>
    Task<IReadOnlyList<WebhookOutbox>> GetPendingOutboxAsync(int batchSize, CancellationToken cancellationToken = default);

    /// <summary>Loads the stored event for an outbox row, or null if it is gone.</summary>
    Task<WebhookEvent?> FindEventAsync(Guid webhookEventId, CancellationToken cancellationToken = default);

    /// <summary>Resolves a device by its Ring device id within a household, or null.</summary>
    Task<Device?> FindDeviceByRingIdAsync(Guid householdId, string ringDeviceId, CancellationToken cancellationToken = default);

    /// <summary>Resolves the household that owns a device id, or null if not ours.</summary>
    Task<Device?> FindDeviceByIdAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>Adds a health sample (pending until <see cref="SaveChangesAsync"/>).</summary>
    void AddHealthSample(HealthSample sample);

    /// <summary>
    /// Inserts an alert relying on the UNIQUE index on webhook_event_id so a
    /// re-processed event never creates a second alert. Returns true if inserted,
    /// false if an alert for that event already existed.
    /// </summary>
    Task<bool> TryInsertAlertAsync(Alert alert, CancellationToken cancellationToken = default);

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
