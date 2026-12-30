namespace Watchdog.Api.Auth;

/// <summary>Cookie names and options for the server-side session and CSRF token.</summary>
public static class SessionCookie
{
    /// <summary>Cookie holding the opaque session token (hashed server-side).</summary>
    public const string Name = "wd_session";

    /// <summary>
    /// Double-submit CSRF cookie. Readable by JS (not HttpOnly) so the client can
    /// echo it in a header; the server compares header to cookie on state-changing
    /// authenticated requests.
    /// </summary>
    public const string CsrfCookieName = "wd_csrf";

    /// <summary>Header the client echoes the CSRF token in.</summary>
    public const string CsrfHeaderName = "X-CSRF-Token";

    /// <summary>
    /// Builds the session cookie options. Secure is on outside local development
    /// (HTTPS only); HttpOnly always; SameSite=Lax so top-level navigations work
    /// while blocking cross-site POSTs.
    /// </summary>
    public static CookieOptions Build(bool isDevelopment, DateTimeOffset expiresAt) => new()
    {
        HttpOnly = true,
        Secure = !isDevelopment,
        SameSite = SameSiteMode.Lax,
        Expires = expiresAt,
        Path = "/",
    };

    /// <summary>Options used to delete the session cookie on sign-out.</summary>
    public static CookieOptions Expired(bool isDevelopment) => new()
    {
        HttpOnly = true,
        Secure = !isDevelopment,
        SameSite = SameSiteMode.Lax,
        Expires = DateTimeOffset.UnixEpoch,
        Path = "/",
    };

    /// <summary>CSRF cookie options: NOT HttpOnly (client must read it), otherwise same posture.</summary>
    public static CookieOptions Csrf(bool isDevelopment, DateTimeOffset expiresAt) => new()
    {
        HttpOnly = false,
        Secure = !isDevelopment,
        SameSite = SameSiteMode.Lax,
        Expires = expiresAt,
        Path = "/",
    };
}
