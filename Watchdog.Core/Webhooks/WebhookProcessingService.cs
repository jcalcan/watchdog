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
    /// <summary>
    /// Device-scoped events: require a device owned by the resolved household.
    /// Contact-sensor events are included per the approved scope decision
    /// (Cameras and Doorbells + Sensors → contact sensor only).
    /// </summary>
    private static readonly HashSet<string> DeviceScopedTypes = new(StringComparer.Ordinal)
    {
        "motion_detected", "button_press", "device_online", "device_offline",
        "contact_sensor_faulted", "contact_sensor_cleared",
    };

    /// <summary>
    /// Account-scoped events: attributed to the household via account_id, no
    /// device required. Integration removal and subscription state changes.
    /// </summary>
    private static readonly HashSet<string> AccountScopedTypes = new(StringComparer.Ordinal)
    {
        "app_integration_removed", "app_integration_added",
        "subscription_activated", "subscription_deactivated",
    };

    private static bool IsAccepted(string eventType) =>
        DeviceScopedTypes.Contains(eventType) || AccountScopedTypes.Contains(eventType);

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
    /// Ingests a verified delivery. Caller MUST have verified the HMAC over
    /// <paramref name="rawBody"/> first. The household is resolved from the
    /// payload's <c>account_id</c> through the account links — NOT from any demo
    /// household. Unknown account, unknown event type, and a device that is not
    /// owned by the resolved household are all stored as audit-only rows (no
    /// outbox, so no side effect) and acknowledged with 200.
    /// </summary>
    public async Task<WebhookResult> ProcessAsync(
        byte[] rawBody, CancellationToken cancellationToken = default)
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
            _logger.LogWarning("Webhook parse: result=failed (body was not a parseable event payload).");
            return WebhookResult.Invalid;
        }

        // Safe to log: the event TYPE is a Ring-defined category string (e.g.
        // motion_detected), not an id, token, secret, or payload value.
        _logger.LogInformation("Webhook parse: result=ok, event_type={EventType}.", payload.EventType);

        var now = _clock.UtcNow;
        var rawHash = HashRaw(rawBody);
        var providerEventId = DeriveProviderEventId(payload, rawHash);
        var eventType = payload.EventType;

        // Unknown event type -> audit-only row, no side effect (W4).
        if (!IsAccepted(eventType))
        {
            _logger.LogInformation("Storing unsupported webhook event type {EventType} as audit-only", eventType);
            return await IngestAuditOnlyAsync(providerEventId, eventType, now, rawHash, cancellationToken);
        }

        // Resolve the household from the Ring account id (W3). No account match ->
        // audit-only; never attribute to a demo household or touch another one.
        var householdId = await _store.FindHouseholdByRingAccountIdAsync(payload.AccountId ?? string.Empty, cancellationToken);
        if (householdId is null)
        {
            _logger.LogInformation("Webhook {EventType} for an unknown/unlinked account; audit-only.", eventType);
            return await IngestAuditOnlyAsync(providerEventId, eventType, now, rawHash, cancellationToken);
        }

        Guid? deviceId = null;
        if (DeviceScopedTypes.Contains(eventType))
        {
            // Device-scoped: the device must belong to the resolved household.
            // Absent/foreign device -> audit-only (ownership check).
            if (string.IsNullOrWhiteSpace(payload.DeviceId))
            {
                return await IngestAuditOnlyAsync(providerEventId, eventType, now, rawHash, cancellationToken);
            }
            var device = await _store.FindDeviceByRingIdAsync(householdId.Value, payload.DeviceId!, cancellationToken);
            if (device is null)
            {
                _logger.LogInformation(
                    "Webhook {EventType} referenced a device not owned by the resolved household; audit-only.",
                    eventType);
                return await IngestAuditOnlyAsync(providerEventId, eventType, now, rawHash, cancellationToken);
            }
            deviceId = device.Id;
        }
        // Account-scoped events (integration/subscription) carry no device.

        var webhookEvent = new WebhookEvent
        {
            Id = Guid.NewGuid(),
            ProviderEventId = providerEventId,
            EventType = eventType,
            DeviceId = deviceId,
            HouseholdId = householdId,
            ReceivedAt = now,
            EventTimeUtc = payload.EventTimeUtc,
            SubType = payload.SubType,
            RawPayloadHash = rawHash,
        };

        // One transaction: event + outbox. Duplicate => false, nothing enqueued.
        var ingested = await _store.TryIngestAsync(webhookEvent, enqueueOutbox: true, cancellationToken);
        if (!ingested)
        {
            _logger.LogInformation("Duplicate webhook delivery ignored (event already stored).");
            return WebhookResult.Duplicate;
        }

        return WebhookResult.Stored;
    }

    /// <summary>
    /// Stores a minimal audit-only event (event_type, provider_event_id,
    /// received_at, raw_payload_hash) with NO outbox row, so no side effect runs.
    /// Returns Duplicate for a repeat delivery, otherwise IgnoredUnknownType.
    /// </summary>
    private async Task<WebhookResult> IngestAuditOnlyAsync(
        string providerEventId, string eventType, DateTimeOffset now, string rawHash,
        CancellationToken cancellationToken)
    {
        var auditEvent = new WebhookEvent
        {
            Id = Guid.NewGuid(),
            ProviderEventId = providerEventId,
            EventType = eventType,
            DeviceId = null,
            ReceivedAt = now,
            EventTimeUtc = null,
            RawPayloadHash = rawHash,
        };
        var ingested = await _store.TryIngestAsync(auditEvent, enqueueOutbox: false, cancellationToken);
        return ingested ? WebhookResult.IgnoredUnknownType : WebhookResult.Duplicate;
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
