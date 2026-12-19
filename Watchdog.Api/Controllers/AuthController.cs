using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Watchdog.Api.Auth;
using Watchdog.Core.Accounts;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Passwordless (email magic link) authentication endpoints.
///   POST /auth/request-link : request a sign-in link (always neutral response).
///   GET  /auth/verify       : redeem a link, set a rotated session cookie.
///   POST /auth/signout      : revoke the current session.
///   GET  /auth/me           : who am I (for the client).
/// </summary>
[ApiController]
[Route("auth")]
[EnableRateLimiting("auth")]
public sealed class AuthController : ControllerBase
{
    private readonly IdentityService _identity;
    private readonly CurrentSession _current;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        IdentityService identity,
        CurrentSession current,
        IWebHostEnvironment env,
        ILogger<AuthController> logger)
    {
        _identity = identity;
        _current = current;
        _env = env;
        _logger = logger;
    }

    /// <summary>Default place to send a verified browser when no return path was bound.</summary>
    private const string DefaultReturnPath = "/";

    public sealed record RequestLinkBody(string? Email, string? ReturnPath);

    /// <summary>
    /// Requests a magic link. The response is identical whether or not the email
    /// has an account, so it never reveals account existence. Rate limiting (per
    /// email in the service, per IP below) is applied silently.
    /// </summary>
    [HttpPost("request-link")]
    public async Task<IActionResult> RequestLink(
        [FromBody] RequestLinkBody body, CancellationToken cancellationToken)
    {
        var email = IdentityService.Normalize(body?.Email);
        if (email.Length == 0 || !email.Contains('@'))
        {
            // Still neutral: do not distinguish "bad format" from "no account".
            return Accepted(new { message = "If that email can sign in, a link is on its way." });
        }

        string BuildUrl(string token)
        {
            var baseUrl = $"{Request.Scheme}://{Request.Host}";
            return $"{baseUrl}/auth/verify?token={Uri.EscapeDataString(token)}";
        }

        // Per-email rate limit lives in the service; the outcome is intentionally
        // not surfaced so the response stays neutral. A pending return path (e.g.
        // /ring/link?nonce&time) is bound to the token server-side so it survives
        // opening the email in another tab/device; the service sanitizes it.
        await _identity.RequestMagicLinkAsync(
            email, BuildUrl, cancellationToken, returnPath: body?.ReturnPath);

        return Accepted(new { message = "If that email can sign in, a link is on its way." });
    }

    /// <summary>
    /// Redeems a magic link. On success, rotates in a fresh session cookie and a
    /// CSRF cookie, then:
    ///   - a BROWSER navigation (Accept: text/html, no explicit JSON request) is
    ///     302-redirected to the bound return path (default the dashboard), so a
    ///     verified link never downloads a JSON blob; and
    ///   - an API/XHR client (Accept: application/json or ?format=json) gets the
    ///     JSON body as before.
    /// Invalid/expired/reused/malformed tokens get a neutral 400 (JSON) or, for a
    /// browser, a redirect to the sign-in page carrying a neutral error flag. The
    /// token is never logged.
    /// </summary>
    [HttpGet("verify")]
    public async Task<IActionResult> Verify(
        [FromQuery] string? token,
        [FromQuery] string? format,
        CancellationToken cancellationToken)
    {
        var wantsJson = WantsJson(format);
        var result = await _identity.VerifyMagicLinkAsync(token, cancellationToken);
        if (!result.Success || result.SessionToken is null)
        {
            if (wantsJson)
            {
                return Problem(
                    title: "Invalid or expired link",
                    detail: "This sign-in link is invalid, expired, or already used. Request a new one.",
                    statusCode: StatusCodes.Status400BadRequest);
            }
            // Browser: send them to sign-in with a neutral error flag (no token).
            return Redirect("/?error=link");
        }

        // Rotate: a brand-new session token is set now (no pre-sign-in session to carry over).
        var dev = _env.IsDevelopment();
        Response.Cookies.Append(SessionCookie.Name, result.SessionToken,
            SessionCookie.Build(dev, result.SessionExpiresAt));

        // Issue a CSRF token paired with this session.
        var csrf = NewCsrfToken();
        Response.Cookies.Append(SessionCookie.CsrfCookieName, csrf,
            SessionCookie.Csrf(dev, result.SessionExpiresAt));

        if (wantsJson)
        {
            return Ok(new { signedIn = true, householdId = result.HouseholdId });
        }

        // Browser: redirect to the bound return path (already sanitized to a safe
        // app-local path by the identity service), defaulting to the dashboard.
        // A pending /ring/link?nonce&time resumes the Ring claim automatically.
        var destination = string.IsNullOrEmpty(result.ReturnPath) ? DefaultReturnPath : result.ReturnPath;
        return Redirect(destination);
    }

    /// <summary>
    /// True when the caller explicitly wants JSON: either <c>?format=json</c> or an
    /// Accept header that asks for application/json without also accepting HTML.
    /// A plain browser navigation (Accept: text/html,...) is NOT JSON, so it is
    /// redirected instead of handed a downloadable body.
    /// </summary>
    private bool WantsJson(string? format)
    {
        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var accept = Request.Headers.Accept.ToString();
        if (accept.Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return accept.Contains("application/json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Revokes the current session and clears the cookies.</summary>
    [HttpPost("signout")]
    [RequireSession]
    public async Task<IActionResult> SignOut(CancellationToken cancellationToken)
    {
        if (_current.Session is not null)
        {
            await _identity.SignOutAsync(_current.Session, cancellationToken);
        }
        var dev = _env.IsDevelopment();
        Response.Cookies.Append(SessionCookie.Name, "", SessionCookie.Expired(dev));
        Response.Cookies.Append(SessionCookie.CsrfCookieName, "", SessionCookie.Expired(dev));
        return Ok(new { signedOut = true });
    }

    /// <summary>Returns the current session's household, or 401 if not signed in.</summary>
    [HttpGet("me")]
    [RequireSession]
    public IActionResult Me() =>
        Ok(new { userId = _current.UserId, householdId = _current.HouseholdId });

    private static string NewCsrfToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
