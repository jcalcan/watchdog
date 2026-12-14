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
    private readonly ILogger<WebhookOutboxProcessor> _logger;

    public WebhookOutboxProcessor(
        IWebhookStore store, IClock clock, ILogger<WebhookOutboxProcessor> logger)
    {
        _store = store;
        _clock = clock;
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
        // Events with no resolved device carry no device-scoped side effect.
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

                // Exactly one alert per event; the UNIQUE webhook_event_id index
                // backs this even under a re-run.
                await _store.TryInsertAlertAsync(new Alert
                {
                    Id = Guid.NewGuid(),
                    HouseholdId = device.HouseholdId,
                    DeviceId = device.Id,
                    WebhookEventId = evt.Id,
                    // Week-1 placeholder ranking: button_press ranks above motion.
                    Score = evt.EventType == "button_press" ? 1.0 : 0.5,
                    ReasonCodes = evt.EventType,
                    CreatedAt = evt.ReceivedAt,
                }, cancellationToken);
                break;
            }
        }
    }
}
