using System.Text.Json.Serialization;

namespace Watchdog.Core.Webhooks;

/// <summary>
/// A NEUTRAL, Watchdog-internal view of a Ring webhook body, parsed only AFTER
/// the HMAC over the raw bytes is verified.
///
/// TODO(ring-docs): the real Ring webhook JSON field names are undocumented in
/// this workspace. Needed doc: Ring Partner API "Webhooks / Payload schema".
/// The JSON property names below (event_type, device_id, event_id, event_time)
/// are PLACEHOLDERS so the mock/tests can produce a parseable body; they must be
/// confirmed and mapped in the adapter layer before go-live. Only the four
/// accepted event types are ever processed; everything else is ignored.
/// </summary>
public sealed class WebhookPayload
{
    [JsonPropertyName("event_type")]
    public string? EventType { get; set; }

    /// <summary>Ring device id the event is about (opaque placeholder field name).</summary>
    [JsonPropertyName("device_id")]
    public string? DeviceId { get; set; }

    /// <summary>A stable event id if Ring supplies one; used verbatim as the dedupe key.</summary>
    [JsonPropertyName("event_id")]
    public string? EventId { get; set; }

    /// <summary>Event timestamp (UTC) if present; used for ordering and dedupe derivation.</summary>
    [JsonPropertyName("event_time")]
    public DateTimeOffset? EventTimeUtc { get; set; }
    /// <summary>
    /// Ring user/account id (verified payload carries this at meta.account_id).
    /// Folded into the derived dedupe key so the same device id under two
    /// accounts cannot collide. Placeholder JSON name until the adapter maps it.
    /// </summary>
    [JsonPropertyName("account_id")]
    public string? AccountId { get; set; }
    /// <summary>
    /// Motion sub-type (e.g. human/vehicle/glass_break) when present; folded into
    /// the derived dedupe key so two sub-types at the same timestamp stay distinct.
    /// </summary>
    [JsonPropertyName("sub_type")]
    public string? SubType { get; set; }
}
