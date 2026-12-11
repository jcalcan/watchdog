using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Webhooks;

/// <summary>Outcome of processing a verified webhook delivery.</summary>
public enum WebhookResult
{
    /// <summary>Stored for the first time; side effects applied.</summary>
    Stored,

    /// <summary>Duplicate delivery; already stored, no new row or side effect.</summary>
    Duplicate,

    /// <summary>Accepted but not an event type we store (logged and dropped).</summary>
    IgnoredUnknownType,

    /// <summary>Body could not be parsed as a webhook payload.</summary>
    Invalid,
}

/// <summary>
/// Processes a Ring webhook delivery AFTER its HMAC has been verified over the
/// raw bytes. Stores each event exactly once via the unique provider_event_id
/// index, then applies side effects only on a first insert:
///   - device_online / device_offline: write a health sample (source=webhook)
///     and update the device's last_online_state.
///   - motion_detected / button_press: create exactly one alert.
/// Duplicates return <see cref="WebhookResult.Duplicate"/> with no extra work.
/// </summary>
public sealed class WebhookProcessingService
{
    private static readonly HashSet<string> AcceptedTypes = new(StringComparer.Ordinal)
    {
        "motion_detected", "button_press", "device_online", "device_offline",
    };

    private readonly IWebhookStore _store;
    private readonly IClock _clock;
    private readonly ILogger<WebhookProcessingService> _logger;

    public WebhookProcessingService(
        IWebhookStore store, IClock clock, ILogger<WebhookProcessingService> logger)
    {
        _store = store;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Processes a verified delivery for a household. Caller MUST have verified
    /// the HMAC over <paramref name="rawBody"/> before calling this.
    /// </summary>
    public async Task<WebhookResult> ProcessAsync(
        Guid householdId, byte[] rawBody, CancellationToken cancellationToken = default)
    {
        WebhookPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<WebhookPayload>(rawBody);
        }
        catch (JsonException)
        {
            payload = null;
        }

        if (payload is null || string.IsNullOrWhiteSpace(payload.EventType))
        {
            _logger.LogWarning("Rejected webhook: body was not a parseable event payload.");
            return WebhookResult.Invalid;
        }

        var eventType = payload.EventType;
        if (!AcceptedTypes.Contains(eventType))
        {
            // Unknown types: acknowledge (200), log the type, store nothing else.
            _logger.LogInformation("Ignoring unsupported webhook event type {EventType}", eventType);
            return WebhookResult.IgnoredUnknownType;
        }

        var now = _clock.UtcNow;
        var rawHash = HashRaw(rawBody);
        var providerEventId = DeriveProviderEventId(payload, rawHash);

        // Resolve the device (if the payload named one) so the event/alert can reference it.
        Device? device = null;
        if (!string.IsNullOrWhiteSpace(payload.DeviceId))
        {
            device = await _store.FindDeviceByRingIdAsync(householdId, payload.DeviceId!, cancellationToken);
            if (device is null)
            {
                // Unknown device for this household: store the event for audit but
                // skip device-scoped side effects. Never touch another household.
                _logger.LogInformation(
                    "Webhook {EventType} referenced an unknown device for household {HouseholdId}",
                    eventType, householdId);
            }
        }

        var webhookEvent = new WebhookEvent
        {
            Id = Guid.NewGuid(),
            ProviderEventId = providerEventId,
            EventType = eventType,
            DeviceId = device?.Id,
            ReceivedAt = now,
            RawPayloadHash = rawHash,
        };

        // Insert relying on the UNIQUE provider_event_id index. A duplicate
        // delivery returns false (unique violation caught) => no second row,
        // no second side effect. This is the idempotency guarantee.
        var inserted = await _store.TryInsertEventAsync(webhookEvent, cancellationToken);
        if (!inserted)
        {
            _logger.LogInformation("Duplicate webhook delivery ignored (event already stored).");
            return WebhookResult.Duplicate;
        }

        // Side effects run ONLY after a successful first insert.
        if (device is not null)
        {
            await ApplySideEffectsAsync(householdId, device, webhookEvent, payload, now, cancellationToken);
        }

        webhookEvent.ProcessedAt = _clock.UtcNow;
        await _store.SaveChangesAsync(cancellationToken);
        return WebhookResult.Stored;
    }

    private async Task ApplySideEffectsAsync(
        Guid householdId,
        Device device,
        WebhookEvent webhookEvent,
        WebhookPayload payload,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        switch (webhookEvent.EventType)
        {
            case "device_online":
            case "device_offline":
            {
                var online = webhookEvent.EventType == "device_online";
                var eventAt = payload.EventTimeUtc ?? now;

                // Always store the sample (full history for charting).
                _store.AddHealthSample(new HealthSample
                {
                    Id = Guid.NewGuid(),
                    DeviceId = device.Id,
                    SampledAt = eventAt,
                    OnlineState = online,
                    BatteryPercent = null,
                    Source = HealthSampleSource.Webhook,
                });

                // Only advance current state for a NOT-older event, so an
                // out-of-order (late) delivery cannot corrupt the latest state.
                if (device.LastSeenAt is null || eventAt >= device.LastSeenAt)
                {
                    device.LastOnlineState = online;
                    device.LastSeenAt = eventAt;
                }
                else
                {
                    _logger.LogInformation(
                        "Out-of-order {EventType} for device {DeviceId} ignored for current-state update",
                        webhookEvent.EventType, device.Id);
                }
                break;
            }

            case "motion_detected":
            case "button_press":
            {
                // Exactly one alert per event; the UNIQUE webhook_event_id index
                // backs this even under concurrent/duplicate processing.
                await _store.TryInsertAlertAsync(new Alert
                {
                    Id = Guid.NewGuid(),
                    HouseholdId = householdId,
                    DeviceId = device.Id,
                    WebhookEventId = webhookEvent.Id,
                    // Week-1 placeholder ranking: button_press ranks above motion.
                    Score = webhookEvent.EventType == "button_press" ? 1.0 : 0.5,
                    ReasonCodes = webhookEvent.EventType,
                    CreatedAt = now,
                }, cancellationToken);
                break;
            }
        }
    }

    /// <summary>SHA-256 of the raw bytes (hex). Stored instead of the payload (privacy).</summary>
    private static string HashRaw(byte[] rawBody) =>
        Convert.ToHexString(SHA256.HashData(rawBody)).ToLowerInvariant();

    /// <summary>
    /// Derives the dedupe key (provider_event_id).
    ///
    /// TODO(ring-docs): confirm which field Ring's webhook payload carries as a
    /// STABLE, per-delivery-idempotent event id. Needed doc: Ring Partner API
    /// "Webhooks / Payload schema". Until confirmed we derive the key as follows,
    /// in order of preference:
    ///   1. If the payload supplies an explicit event id, use it verbatim.
    ///   2. Otherwise derive a deterministic key from (event_type, device_id,
    ///      event timestamp) when all are present, so Ring retries of the SAME
    ///      logical event collapse to one row.
    ///   3. As a last resort fall back to the raw-body hash so at least byte-
    ///      identical retries dedupe.
    /// This derivation MUST be re-validated once the real payload schema is known.
    /// </summary>
    private static string DeriveProviderEventId(WebhookPayload payload, string rawHash)
    {
        if (!string.IsNullOrWhiteSpace(payload.EventId))
        {
            return payload.EventId!.Trim();
        }

        if (!string.IsNullOrWhiteSpace(payload.DeviceId) && payload.EventTimeUtc is not null)
        {
            var basis = $"{payload.EventType}|{payload.DeviceId}|{payload.EventTimeUtc:O}";
            var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(basis));
            return "derived:" + Convert.ToHexString(hash).ToLowerInvariant();
        }

        return "raw:" + rawHash;
    }
}
