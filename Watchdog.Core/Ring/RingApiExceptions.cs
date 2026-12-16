namespace Watchdog.Core.Ring;

/// <summary>
/// A failed Ring API call. Carries only the HTTP status (never tokens or
/// secrets) so callers can map errors without leaking. Lives in Core so services
/// can catch it without depending on the Infrastructure adapter.
/// </summary>
public class RingApiException : Exception
{
    public int? StatusCode { get; }

    public RingApiException(string message, int? statusCode = null) : base(message)
        => StatusCode = statusCode;
}

/// <summary>
/// A Ring call returned 401 Unauthorized — the access token is expired or
/// invalid. Callers refresh once and retry (reactive refresh).
/// </summary>
public sealed class RingUnauthorizedException : RingApiException
{
    public RingUnauthorizedException(string message) : base(message, 401) { }
}
