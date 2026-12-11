using Watchdog.Core.Domain;

namespace Watchdog.Core.Webhooks;

/// <summary>
/// Persistence abstraction for webhook processing. Core defines the contract;
/// Infrastructure implements it over EF Core, including the provider-specific
/// unique-violation handling that backs idempotency. Keeping it here lets the
/// <see cref="WebhookProcessingService"/> stay free of EF Core.
/// </summary>
public interface IWebhookStore
{
    /// <summary>
    /// Attempts to insert <paramref name="webhookEvent"/> relying on the UNIQUE
    /// index on provider_event_id. Returns true if the row was inserted, false if
    /// a duplicate already existed (the unique violation is caught and treated as
    /// success, per the idempotency rule). Never throws on a duplicate.
    /// </summary>
    Task<bool> TryInsertEventAsync(WebhookEvent webhookEvent, CancellationToken cancellationToken = default);

    /// <summary>Resolves a device by its Ring device id within a household, or null.</summary>
    Task<Device?> FindDeviceByRingIdAsync(Guid householdId, string ringDeviceId, CancellationToken cancellationToken = default);

    /// <summary>Adds a health sample (pending until <see cref="SaveChangesAsync"/>).</summary>
    void AddHealthSample(HealthSample sample);

    /// <summary>
    /// Inserts an alert relying on the UNIQUE index on webhook_event_id so a
    /// re-processed event never creates a second alert. Returns true if inserted,
    /// false if an alert for that event already existed.
    /// </summary>
    Task<bool> TryInsertAlertAsync(Alert alert, CancellationToken cancellationToken = default);

    /// <summary>Persists pending changes (health sample, device state, processed_at).</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
