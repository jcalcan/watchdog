using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Webhooks;

/// <summary>
/// PROCESSING half of webhook handling. Drains pending <see cref="WebhookOutbox"/>
/// rows and applies each event's side effects exactly once, then stamps
/// <see cref="WebhookOutbox.ProcessedAt"/> (and the event's ProcessedAt).
///
/// Runs OUTSIDE the HTTP request (a background service drives it; a test can call
/// <see cref="RunOnceAsync"/> deterministically). Because the outbox row is
/// committed in the same transaction as the event, a crash after that commit but
/// before processing leaves the row pending — it is simply picked up on the next
/// run, so no side effect is lost and none is applied twice:
///   - alerts: one per event via the UNIQUE webhook_event_id index;
///   - health samples + device state: a re-run would re-stamp ProcessedAt only if
///     it had not been set, and the out-of-order guard keeps current state correct.
/// </summary>
public sealed class WebhookOutboxProcessor
{
    private readonly IWebhookStore _store;
    private readonly IClock _clock;
    private readonly Watchdog.Core.Notifications.HealthTransitionDetector _health;
    private readonly ILogger<WebhookOutboxProcessor> _logger;

    public WebhookOutboxProcessor(
        IWebhookStore store,
        IClock clock,
        Watchdog.Core.Notifications.HealthTransitionDetector health,
        ILogger<WebhookOutboxProcessor> logger)
    {
        _store = store;
        _clock = clock;
        _health = health;
        _logger = logger;
    }

    /// <summary>
    /// Processes up to <paramref name="batchSize"/> pending outbox rows. Returns
    /// the number processed. Safe to call repeatedly.
    /// </summary>
    public async Task<int> RunOnceAsync(int batchSize = 50, CancellationToken cancellationToken = default)
    {
        var pending = await _store.GetPendingOutboxAsync(batchSize, cancellationToken);
        var processed = 0;

        foreach (var outbox in pending)
        {
            try
            {
                await _store.RecordOutboxAttemptAsync(outbox, cancellationToken);

                var evt = await _store.FindEventAsync(outbox.WebhookEventId, cancellationToken);
                if (evt is null)
                {
                    // Event vanished (should not happen); mark processed so we don't spin.
                    _logger.LogWarning(
                        "Outbox row {OutboxId} had no event; marking processed.", outbox.Id);
                    await _store.MarkOutboxProcessedAsync(outbox, _clock.UtcNow, cancellationToken);
                    continue;
                }

                await ApplySideEffectsAsync(evt, cancellationToken);
                await _store.MarkOutboxProcessedAsync(outbox, _clock.UtcNow, cancellationToken);
                processed++;
            }
            catch (Exception ex)
            {
                // Leave the row pending (ProcessedAt stays null) so it retries next
                // run. Never let one bad row stop the batch.
                _logger.LogError(ex,
                    "Failed to process outbox row {OutboxId} (event {EventId}); will retry.",
                    outbox.Id, outbox.WebhookEventId);
            }
        }

        return processed;
    }

    private async Task ApplySideEffectsAsync(WebhookEvent evt, CancellationToken cancellationToken)
    {
        // Account-scoped side effects first: these use the event's household and
        // carry no device.
        switch (evt.EventType)
        {
            case "app_integration_removed":
                if (evt.HouseholdId is not null)
                {
                    await _store.RemoveIntegrationAsync(evt.HouseholdId.Value, _clock.UtcNow, cancellationToken);
                }
                return;

            case "app_integration_added":
                // Informational: link already exists from the OAuth flow. No-op.
                return;

            case "subscription_activated":
                if (evt.HouseholdId is not null)
                {
                    await _store.UpsertSubscriptionStateAsync(
                        evt.HouseholdId.Value, status: "active",
                        subType: evt.SubType, planId: null, expiresAt: null, cancellationToken);
                }
                return;

            case "subscription_deactivated":
                if (evt.HouseholdId is not null)
                {
                    await _store.UpsertSubscriptionStateAsync(
                        evt.HouseholdId.Value, status: "inactive",
                        subType: evt.SubType, planId: null, expiresAt: null, cancellationToken);
                }
                return;
        }

        // Device-scoped side effects: no resolved device => nothing to do.
        if (evt.DeviceId is null)
        {
            return;
        }

        switch (evt.EventType)
        {
            case "device_online":
            case "device_offline":
            {
                var online = evt.EventType == "device_online";
                var eventAt = evt.EventTimeUtc ?? evt.ReceivedAt;

                _store.AddHealthSample(new HealthSample
                {
                    Id = Guid.NewGuid(),
                    DeviceId = evt.DeviceId.Value,
                    SampledAt = eventAt,
                    OnlineState = online,
                    BatteryPercent = null,
                    Source = HealthSampleSource.Webhook,
                });

                var device = await _store.FindDeviceByIdAsync(evt.DeviceId.Value, cancellationToken);
                if (device is not null)
                {
                    // Only advance current state for a NOT-older event so a late
                    // (out-of-order) delivery cannot corrupt the latest state.
                    if (device.LastSeenAt is null || eventAt >= device.LastSeenAt)
                    {
                        device.LastOnlineState = online;
                        device.LastSeenAt = eventAt;
                    }
                    else
                    {
                        _logger.LogInformation(
                            "Out-of-order {EventType} for device {DeviceId} ignored for current state",
                            evt.EventType, device.Id);
                    }
                }

                await _store.SaveChangesAsync(cancellationToken);

                // Health Guardian: an online/offline webhook is a health reading too.
                // Only the online dimension is known here (battery/signal null ->
                // never alters those conditions). Idempotent via the condition row.
                if (device is not null && evt.HouseholdId is { } householdId)
                {
                    await _health.ApplyAsync(
                        householdId,
                        new Watchdog.Core.Notifications.HealthReading(device.Id, online, null, null, eventAt, device.EffectivePowerType),
                        cancellationToken);
                }
                break;
            }

            case "motion_detected":
            case "button_press":
            {
                var device = await _store.FindDeviceByIdAsync(evt.DeviceId.Value, cancellationToken);
                if (device is null)
                {
                    return;
                }

                // Week-1 placeholder ranking: button_press ranks above motion.
                var alertCreated = await CreateGroupedAlertAsync(
                    evt, device, score: evt.EventType == "button_press" ? 1.0 : 0.5, cancellationToken);
                _logger.LogInformation(
                    "Webhook side effect: event_type={EventType}, alert_created={AlertCreated}.",
                    evt.EventType, alertCreated);
                break;
            }

            // Contact-sensor events are accepted under the contact-sensor scope.
            // Verified Alerts v1 surfaces them in the alerts feed (so they can join
            // an incident group with nearby motion), with a low placeholder rank.
            case "contact_sensor_faulted":
            case "contact_sensor_cleared":
            {
                var device = await _store.FindDeviceByIdAsync(evt.DeviceId.Value, cancellationToken);
                if (device is null)
                {
                    return;
                }
                var created = await CreateGroupedAlertAsync(evt, device, score: 0.3, cancellationToken);
                _logger.LogInformation(
                    "Webhook side effect: event_type={EventType}, alert_created={AlertCreated}.",
                    evt.EventType, created);
                break;
            }
        }
    }

    /// <summary>Incident grouping window: events this close in one household are one group.</summary>
    public static readonly TimeSpan GroupingWindow = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Inserts exactly one alert for <paramref name="evt"/> (the UNIQUE
    /// webhook_event_id index makes a re-run a no-op), assigning the incident
    /// group id BEFORE insert: it reuses the group of any existing alert in the
    /// same household within <see cref="GroupingWindow"/> of this alert's
    /// created_at, else starts a new group. Reason codes carry event type +
    /// preserved sub_type. created_at is the event's receipt time (stable), so the
    /// grouping is idempotent under duplicate delivery and outbox retry.
    /// </summary>
    private async Task<bool> CreateGroupedAlertAsync(
        WebhookEvent evt, Device device, double score, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(evt.SubType)
            ? evt.EventType
            : $"{evt.EventType}:{evt.SubType}";

        var createdAt = evt.ReceivedAt;
        var existingGroup = await _store.FindGroupIdWithinWindowAsync(
            device.HouseholdId, createdAt, GroupingWindow, cancellationToken);
        var groupId = existingGroup ?? Guid.NewGuid();

        var inserted = await _store.TryInsertAlertAsync(new Alert
        {
            Id = Guid.NewGuid(),
            HouseholdId = device.HouseholdId,
            DeviceId = device.Id,
            WebhookEventId = evt.Id,
            Score = score,
            ReasonCodes = reason,
            GroupId = groupId,
            CreatedAt = createdAt,
        }, cancellationToken);

        // Ensure a single pending notification per incident group. Idempotent
        // (UNIQUE group_id): the first alert in a group creates it; later alerts
        // and retries are no-ops. first_event_at anchors the 60s collection window.
        var alertId = inserted
            ? (await _store.FindAlertByWebhookEventAsync(evt.Id, cancellationToken))?.Id
            : null;
        if (!inserted)
        {
            var existing = await _store.FindAlertByWebhookEventAsync(evt.Id, cancellationToken);
            if (existing is not null)
            {
                alertId = existing.Id;
                groupId = existing.GroupId == Guid.Empty ? existing.Id : existing.GroupId;
            }
        }
        if (inserted)
        {
            await _store.EnsureIncidentNotificationAsync(
                device.HouseholdId, groupId, createdAt, cancellationToken);
        }
        // Vault media jobs are separate rows fetched in the background; a media
        // enqueue failure retries this outbox row, while the alert and incident
        // notification above already exist so push/email are not blocked.
        if (alertId is { } id)
        {
            await _store.EnsureIncidentMediaAsync(
                device.HouseholdId, groupId, id, device.Id,
                evt.EventType, evt.SubType, evt.EventTimeUtc ?? evt.ReceivedAt,
                _clock.UtcNow, cancellationToken);
        }
        return inserted;
    }
}
