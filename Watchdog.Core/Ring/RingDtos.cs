namespace Watchdog.Core.Ring;

// These are NEUTRAL, Watchdog-internal DTOs. They deliberately do NOT mirror
// any Ring Partner API wire format. The adapter (IRingApiClient) is responsible
// for translating between the real (undocumented here) Ring request/response
// shapes and these types. See IRingApiClient for the TODOs naming the exact
// Ring Partner API doc pages needed to implement the real translation.

/// <summary>
/// Result of exchanging an authorization code or refreshing a token. Field
/// shapes here are Watchdog's own; the mapping from Ring's real token-endpoint
/// response is done inside the adapter.
/// </summary>
public sealed record RingTokenResult(
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresAt,
    string? Scopes);

/// <summary>
/// A device as surfaced by discovery. <see cref="RingDeviceId"/> is the opaque
/// stable identifier Watchdog upserts on; the exact source field name comes
/// from the Ring device-list response (undocumented here).
/// </summary>
public sealed record RingDeviceDto(
    string RingDeviceId,
    string Name,
    string? Kind,
    Watchdog.Core.Domain.PowerType PowerType);

/// <summary>
/// A point-in-time health reading for a device. There is NO battery webhook, so
/// battery level is polled and surfaced through this DTO. <see cref="BatteryPercent"/>
/// is null for line-powered devices or when Ring does not report it.
/// </summary>
public sealed record RingDeviceHealthDto(
    bool OnlineState,
    int? BatteryPercent,
    string? SignalStrength = null,
    DateTimeOffset? ReportedAt = null,
    // Power proven by this reading (real % => Battery, 255/supported=false
    // => LinePowered, absent => Unknown). Lets a poll correct a stale row.
    Watchdog.Core.Domain.PowerType PowerType = Watchdog.Core.Domain.PowerType.Unknown);

/// <summary>
/// Downloaded Ring media bytes plus safe response metadata. The pre-signed
/// download URL and access token are deliberately absent: they stay inside
/// the server-side adapter and are never stored, logged, or sent to clients.
/// </summary>
public sealed record RingMediaResult(
    byte[] Data,
    string ContentType,
    DateTimeOffset? MediaTimestampAt,
    long? MediaDurationMs,
    string? MediaOrigin,
    int StatusCode);
