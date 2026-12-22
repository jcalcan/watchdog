namespace Watchdog.Api;

/// <summary>
/// Production security headers for every response (API, static client, SPA
/// fallback, errors). Same-origin app: no CORS is configured anywhere, the
/// React client and API ship from one origin, and state-changing endpoints
/// require the session + CSRF header, so no cross-origin surface exists.
///
/// CSP notes: the Vite build emits external JS/CSS only (no inline script),
/// charts render as inline SVG (style attributes need style-src
/// 'unsafe-inline'), media thumbnails/clips are same-origin authenticated
/// endpoints (img/media 'self', blob: for downloads), and the service
/// worker is same-origin. frame-ancestors 'none' plus X-Frame-Options DENY
/// stop clickjacking of the dashboard and sign-in.
/// </summary>
public static class SecurityHeaders
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data: blob:; " +
        "media-src 'self' blob:; " +
        "connect-src 'self'; " +
        "worker-src 'self'; " +
        "manifest-src 'self'; " +
        "font-src 'self' data:; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'";

    public static IApplicationBuilder UseWatchdogSecurityHeaders(
        this IApplicationBuilder app, bool isDevelopment)
    {
        return app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] =
                "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
            headers["Content-Security-Policy"] = ContentSecurityPolicy;
            if (!isDevelopment)
            {
                // Render terminates TLS; HSTS pins browsers to HTTPS.
                // No includeSubDomains/preload until the custom domain
                // layout (root vs app subdomain) is final.
                headers["Strict-Transport-Security"] = "max-age=31536000";
            }
            await next();
        });
    }
}
