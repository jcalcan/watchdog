using System.Text.Json.Serialization;

namespace Watchdog.Core.Webhooks;

/// <summary>
/// A Watchdog-internal view of a Ring webhook body, parsed only AFTER the HMAC
/// over the raw bytes is verified.
///
/// Shape confirmed against the Ring Partner API docs (Ring Appstore Knowledge
/// MCP: amazon_vision_api/notifications.md + the per-event pages). The real v1.1
/// envelope is NESTED:
///   {
///     "meta": { "version","time","request_id","account_id" },
///     "data": {
///       "id", "type",
///       "attributes": { "source","source_type","timestamp"(epoch ms),"sub_type"? },
///       "relationships"? { "devices": { "data": [ { "type":"device","id" } ] } }
///     }
///   }
/// The flat accessors below (EventType, AccountId, DeviceId, …) are what the
/// processing service reads; they are computed from the envelope so the rest of
/// the pipeline is unchanged.
///
/// Dedupe key is <c>meta.request_id</c> (the documented idempotency field);
/// <c>data.id</c> is opaque and not used as the key. Device-scoped events carry
/// the device id in <c>data.attributes.source</c> with
/// <c>source_type == "devices"</c>; user/account-scoped events (e.g.
/// app_integration_added) use <c>source_type == "users"</c> and have no device.
/// </summary>
public sealed class WebhookPayload
{
    [JsonPropertyName("meta")]
    public WebhookMeta? Meta { get; set; }

    [JsonPropertyName("data")]
    public WebhookData? Data { get; set; }

    // --- Flat accessors the processing service reads ---

    /// <summary>The event type (<c>data.type</c>), e.g. app_integration_added.</summary>
    [JsonIgnore]
    public string? EventType => Data?.Type;

    /// <summary>The Ring account id (<c>meta.account_id</c>).</summary>
    [JsonIgnore]
    public string? AccountId => Meta?.AccountId;

    /// <summary>
    /// Stable dedupe key = <c>meta.request_id</c> (the documented idempotency
    /// field). Null if absent, in which case the service falls back deterministically.
    /// </summary>
    [JsonIgnore]
    public string? EventId => Meta?.RequestId;

    /// <summary>
    /// The device id for a device-scoped event: <c>data.attributes.source</c> when
    /// <c>source_type == "devices"</c>. For subscription events the covered device
    /// may also appear under <c>relationships.devices.data[0].id</c>. Null for
    /// user/account-scoped events (no device).
    /// </summary>
    [JsonIgnore]
    public string? DeviceId
    {
        get
        {
            if (Data?.Attributes is { } a &&
                string.Equals(a.SourceType, "devices", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(a.Source))
            {
                return a.Source;
            }
            var rel = Data?.Relationships?.Devices?.Data;
            if (rel is { Count: > 0 } && !string.IsNullOrWhiteSpace(rel[0].Id))
            {
                return rel[0].Id;
            }
            return null;
        }
    }

    /// <summary>Motion/sensor sub-type (<c>data.attributes.sub_type</c>) when present.</summary>
    [JsonIgnore]
    public string? SubType => Data?.Attributes?.SubType;

    /// <summary>
    /// The event timestamp (<c>data.attributes.timestamp</c>, epoch milliseconds)
    /// as UTC, when present.
    /// </summary>
    [JsonIgnore]
    public DateTimeOffset? EventTimeUtc =>
        Data?.Attributes?.TimestampMs is { } ms && ms > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : null;
}

/// <summary>The <c>meta</c> envelope block.</summary>
public sealed class WebhookMeta
{
    [JsonPropertyName("version")] public string? Version { get; set; }
    [JsonPropertyName("time")] public string? Time { get; set; }
    [JsonPropertyName("request_id")] public string? RequestId { get; set; }
    [JsonPropertyName("account_id")] public string? AccountId { get; set; }
}

/// <summary>The <c>data</c> envelope block.</summary>
public sealed class WebhookData
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("attributes")] public WebhookAttributes? Attributes { get; set; }
    [JsonPropertyName("relationships")] public WebhookRelationships? Relationships { get; set; }
}

/// <summary>The <c>data.attributes</c> block.</summary>
public sealed class WebhookAttributes
{
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("source_type")] public string? SourceType { get; set; }
    [JsonPropertyName("timestamp")] public long? TimestampMs { get; set; }
    [JsonPropertyName("sub_type")] public string? SubType { get; set; }
}

/// <summary>The optional <c>data.relationships</c> block (e.g. subscription devices).</summary>
public sealed class WebhookRelationships
{
    [JsonPropertyName("devices")] public WebhookRelData? Devices { get; set; }
}

public sealed class WebhookRelData
{
    [JsonPropertyName("data")] public List<WebhookRelRef>? Data { get; set; }
}

public sealed class WebhookRelRef
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("id")] public string? Id { get; set; }
}
