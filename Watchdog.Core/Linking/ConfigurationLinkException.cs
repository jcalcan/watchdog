namespace Watchdog.Core.Linking;

/// <summary>
/// Thrown when a token refresh fails because of a CONFIGURATION or REQUEST error
/// on our side (e.g. HTTP 406 Not Acceptable / 415 Unsupported Media Type from
/// the OAuth token endpoint), as opposed to a transient Ring/network blip or a
/// definitive refresh-token rejection.
///
/// This is NOT transient (blind retries will not help) and does NOT mean the
/// link needs re-linking (the refresh token may be perfectly valid). It signals
/// that a developer must fix the request/deployment. Callers surface a distinct,
/// loud diagnostic so staging triage is immediate; the link is left untouched.
/// </summary>
public sealed class ConfigurationLinkException : Exception
{
    public ConfigurationLinkException(
        Guid linkId, int statusCode, string? oauthError, string? oauthErrorDescription, Exception? inner = null)
        : base($"Ring token refresh failed with a configuration/request error (HTTP {statusCode}).", inner)
    {
        LinkId = linkId;
        StatusCode = statusCode;
        OAuthError = oauthError;
        OAuthErrorDescription = oauthErrorDescription;
    }

    public Guid LinkId { get; }
    public int StatusCode { get; }

    /// <summary>Safe OAuth <c>error</c> code, when the endpoint returned one.</summary>
    public string? OAuthError { get; }

    /// <summary>Safe OAuth <c>error_description</c>, when the endpoint returned one.</summary>
    public string? OAuthErrorDescription { get; }
}
