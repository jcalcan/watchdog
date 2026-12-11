namespace Watchdog.Core.Ring;

/// <summary>
/// Thrown by an <see cref="IRingApiClient"/> implementation when Ring responds
/// with HTTP 429 (Too Many Requests). Callers (e.g. the health poller) back off
/// instead of hammering the API.
///
/// TODO(ring-docs): confirm Ring's documented rate limits and the exact
/// Retry-After semantics. Needed doc: Ring Partner API "Rate limits".
/// </summary>
public sealed class RingRateLimitedException : Exception
{
    public RingRateLimitedException(TimeSpan? retryAfter = null, Exception? inner = null)
        : base("Ring API returned HTTP 429 (rate limited).", inner)
    {
        RetryAfter = retryAfter;
    }

    /// <summary>Suggested wait before retrying, if Ring supplied one.</summary>
    public TimeSpan? RetryAfter { get; }
}
