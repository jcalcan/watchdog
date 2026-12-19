namespace Watchdog.Core.Ring;

/// <summary>
/// A failed Ring API call. Carries only the HTTP status (never tokens or
/// secrets) so callers can map errors without leaking. Lives in Core so services
/// can catch it without depending on the Infrastructure adapter.
/// </summary>
public class RingApiException : Exception
{
    public int? StatusCode { get; }

    /// <summary>
    /// The OAuth <c>error</c> code from a token-endpoint error body (e.g.
    /// <c>invalid_grant</c>, <c>invalid_request</c>), when present. SAFE to log:
    /// it is a short machine code, never a token, secret, or payload. Null if the
    /// response had no parseable OAuth error.
    /// </summary>
    public string? OAuthError { get; }

    /// <summary>
    /// The OAuth <c>error_description</c> from a token-endpoint error body, when
    /// present. Human-readable and safe to log; never carries tokens or secrets.
    /// </summary>
    public string? OAuthErrorDescription { get; }

    public RingApiException(string message, int? statusCode = null) : base(message)
        => StatusCode = statusCode;

    public RingApiException(
        string message, int? statusCode, string? oauthError, string? oauthErrorDescription)
        : base(message)
    {
        StatusCode = statusCode;
        OAuthError = oauthError;
        OAuthErrorDescription = oauthErrorDescription;
    }
}

/// <summary>
/// A Ring call returned 401 Unauthorized — the access token is expired or
/// invalid. Callers refresh once and retry (reactive refresh).
/// </summary>
public sealed class RingUnauthorizedException : RingApiException
{
    public RingUnauthorizedException(string message) : base(message, 401) { }
}
