using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Webhooks;

/// <summary>Outcome of ingesting a verified webhook delivery.</summary>
public enum WebhookResult
{
    /// <summary>Stored for the first time; event + outbox committed. Side effects run later.</summary>
    Stored,

    /// <summary>Duplicate delivery; already stored, nothing new enqueued.</summary>
    Duplicate,

    /// <summary>Accepted but not an event type we store (logged and dropped).</summary>
    IgnoredUnknownType,

    /// <summary>Body could not be parsed as a webhook payload.</summary>
    Invalid,
}

/// <summary>
/// INGEST half of webhook handling. Runs AFTER the HMAC over the raw bytes is
/// verified. It parses the body, derives the dedupe key, and in ONE transaction
/// inserts the <see cref="WebhookEvent"/> plus its <see cref="WebhookOutbox"/>
/// row. It does NOT apply side effects — those run from the outbox in
/// <see cref="WebhookOutboxProcessor"/> after the HTTP 200. This keeps the
/// request fast (Ring requires 200 within 5s) and makes side effects
/// crash-recoverable: a crash after commit leaves the outbox row pending.
///
/// Duplicate deliveries hit the UNIQUE provider_event_id and return
/// <see cref="WebhookResult.Duplicate"/> with nothing new written.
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
    /// Ingests a verified delivery for a household. Caller MUST have verified the
    /// HMAC over <paramref name="rawBody"/> before calling this.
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
            _logger.LogInformation("Ignoring unsupported webhook event type {EventType}", eventType);
            return WebhookResult.IgnoredUnknownType;
        }

        var now = _clock.UtcNow;
        var rawHash = HashRaw(rawBody);
        var providerEventId = DeriveProviderEventId(payload, rawHash);

        // Resolve the device (if the payload named one) so the stored event can
        // reference it; the outbox processor uses event_type + device_id later.
        Device? device = null;
        if (!string.IsNullOrWhiteSpace(payload.DeviceId))
        {
            device = await _store.FindDeviceByRingIdAsync(householdId, payload.DeviceId!, cancellationToken);
            if (device is null)
            {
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
            EventTimeUtc = payload.EventTimeUtc,
            RawPayloadHash = rawHash,
        };

        // One transaction: event + outbox. Duplicate => false, nothing enqueued.
        var ingested = await _store.TryIngestAsync(webhookEvent, cancellationToken);
        if (!ingested)
        {
            _logger.LogInformation("Duplicate webhook delivery ignored (event already stored).");
            return WebhookResult.Duplicate;
        }

        return WebhookResult.Stored;
    }

    /// <summary>SHA-256 of the raw bytes (hex). Stored instead of the payload (privacy).</summary>
    private static string HashRaw(byte[] rawBody) =>
        Convert.ToHexString(SHA256.HashData(rawBody)).ToLowerInvariant();

    /// <summary>
    /// Derives the dedupe key (provider_event_id) in a fixed, auditable order.
    ///
    /// TODO(ring-docs): confirm `meta.request_id` is always present and stable
    /// across retries (OH#20). Needed doc: Ring Partner API "Webhooks / Payload
    /// schema". Until confirmed, order of preference:
    ///   1. explicit event id (payload.EventId) verbatim;
    ///   2. "eventid:" + payload.EventId is folded into (1);
    ///   3. "derived:" + SHA256 over the present fields, pipe-delimited, in order
    ///      account_id | event_type | device_id | timestamp_ms | sub_type;
    ///   4. "raw:" + raw-body hash so byte-identical retries still dedupe.
    /// (Watchdog policy for resilience; see spec §6.)
    /// </summary>
    private static string DeriveProviderEventId(WebhookPayload payload, string rawHash)
    {
        if (!string.IsNullOrWhiteSpace(payload.EventId))
        {
            return payload.EventId!.Trim();
        }

        var parts = new List<string>();
        void Add(string? v) { if (!string.IsNullOrWhiteSpace(v)) parts.Add(v!); }
        Add(payload.AccountId);
        Add(payload.EventType);
        Add(payload.DeviceId);
        if (payload.EventTimeUtc is not null)
        {
            parts.Add(payload.EventTimeUtc.Value.ToUnixTimeMilliseconds().ToString());
        }
        Add(payload.SubType);

        if (parts.Count >= 2)
        {
            var basis = string.Join('|', parts);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(basis));
            return "derived:" + Convert.ToHexString(hash).ToLowerInvariant();
        }

        return "raw:" + rawHash;
    }
}
