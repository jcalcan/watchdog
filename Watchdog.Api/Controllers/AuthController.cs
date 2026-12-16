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

    public sealed record RequestLinkBody(string? Email);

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
        // not surfaced so the response stays neutral.
        await _identity.RequestMagicLinkAsync(email, BuildUrl, cancellationToken);

        return Accepted(new { message = "If that email can sign in, a link is on its way." });
    }

    /// <summary>
    /// Redeems a magic link. On success, rotates in a fresh session cookie and a
    /// CSRF cookie. Invalid/expired/reused/malformed tokens get a neutral 400.
    /// </summary>
    [HttpGet("verify")]
    public async Task<IActionResult> Verify([FromQuery] string? token, CancellationToken cancellationToken)
    {
        var result = await _identity.VerifyMagicLinkAsync(token, cancellationToken);
        if (!result.Success || result.SessionToken is null)
        {
            return Problem(
                title: "Invalid or expired link",
                detail: "This sign-in link is invalid, expired, or already used. Request a new one.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        // Rotate: a brand-new session token is set now (no pre-sign-in session to carry over).
        var dev = _env.IsDevelopment();
        Response.Cookies.Append(SessionCookie.Name, result.SessionToken,
            SessionCookie.Build(dev, result.SessionExpiresAt));

        // Issue a CSRF token paired with this session.
        var csrf = NewCsrfToken();
        Response.Cookies.Append(SessionCookie.CsrfCookieName, csrf,
            SessionCookie.Csrf(dev, result.SessionExpiresAt));

        return Ok(new { signedIn = true, householdId = result.HouseholdId });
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
