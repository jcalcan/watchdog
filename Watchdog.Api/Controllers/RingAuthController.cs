using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Watchdog.Api.Auth;
using Watchdog.Core.Linking;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Api.Controllers;

/// <summary>
/// One-way (Ring-driven) account-linking endpoints.
///   POST /auth/ring/token-exchange : Ring POSTs the authorization code here as
///         application/x-www-form-urlencoded (server-to-server). We exchange it,
///         resolve the Ring Account ID, and store the tokens encrypted + unclaimed.
///   POST /auth/ring/complete       : the signed-in Watchdog user completes the
///         link after Ring redirects them to the Account Link URL with nonce+time.
///   POST /auth/ring/unlink         : clears tokens and stops polling.
///
/// There is no demo household and no begin/redirect step; the household comes
/// from the authenticated session (complete/unlink) or is resolved from the
/// account id. Codes, nonces, and tokens are never logged.
/// </summary>
[ApiController]
[Route("auth/ring")]
[EnableRateLimiting("auth")]
public sealed class RingAuthController : ControllerBase
{
    private readonly AccountLinkingService _linking;
    private readonly CurrentSession _current;
    private readonly WatchdogDbContext _db;
    private readonly ILogger<RingAuthController> _logger;

    public RingAuthController(
        AccountLinkingService linking,
        CurrentSession current,
        WatchdogDbContext db,
        ILogger<RingAuthController> logger)
    {
        _linking = linking;
        _current = current;
        _db = db;
        _logger = logger;
    }

    /// <summary>
    /// Ring's Token Exchange URL. Accepts form-urlencoded ONLY (not JSON). The
    /// authorization code lives ~60 seconds, so it is exchanged immediately.
    /// </summary>
    [HttpPost("token-exchange")]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<IActionResult> TokenExchange(
        [FromForm] string? code, [FromForm] string? household, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return Problem(title: "Missing code", statusCode: StatusCodes.Status400BadRequest);
        }
        // The household this token belongs to is carried by the Ring integration
        // context. Until that mapping is wired (L-later), accept an explicit
        // household form field for the server-to-server exchange.
        if (!Guid.TryParse(household, out var householdId))
        {
            return Problem(title: "Missing household", statusCode: StatusCodes.Status400BadRequest);
        }
        try
        {
            await _linking.HandleTokenExchangeAsync(householdId, code, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Token exchange failed: {Message}", ex.Message);
            return Problem(title: "Token exchange failed", statusCode: StatusCodes.Status400BadRequest);
        }
        return Ok(new { stored = true });
    }

    public sealed record CompleteBody(string? Nonce, long TimeMs);

    /// <summary>
    /// Completes the link after the Account Link redirect. The account_identifier
    /// is derived from the SIGNED-IN Watchdog account (masked), never the browser.
    /// CSRF-protected via <see cref="RequireSessionAttribute"/>.
    /// </summary>
    [HttpPost("complete")]
    [RequireSession]
    public async Task<IActionResult> Complete([FromBody] CompleteBody body, CancellationToken cancellationToken)
    {
        if (body is null || string.IsNullOrWhiteSpace(body.Nonce))
        {
            return Problem(title: "Missing nonce", statusCode: StatusCodes.Status400BadRequest);
        }

        // account_identifier: a masked, opaque form of the signed-in user, derived
        // server-side. Never trust a browser-supplied identifier.
        var accountIdentifier = MaskedIdentifierFor(_current.UserId);

        var result = await _linking.CompleteLinkAsync(
            body.Nonce!, body.TimeMs, accountIdentifier, cancellationToken);

        return result switch
        {
            ClaimResult.Claimed => Ok(new { linked = true }),
            ClaimResult.StaleTime => Problem(title: "Link expired", detail: "The sign-in link has expired; start again.", statusCode: StatusCodes.Status400BadRequest),
            ClaimResult.AlreadyClaimed => Ok(new { linked = true, note = "already completed" }),
            _ => Problem(title: "Link verification failed", statusCode: StatusCodes.Status400BadRequest),
        };
    }

    /// <summary>Unlinks the household's Ring account: clears tokens and stops polling.</summary>
    [HttpPost("unlink")]
    [RequireSession]
    public async Task<IActionResult> Unlink(CancellationToken cancellationToken)
    {
        var householdId = _current.HouseholdId;
        var link = await _db.RingAccountLinks
            .FirstOrDefaultAsync(l => l.HouseholdId == householdId, cancellationToken);
        if (link is null)
        {
            return NotFound(new ProblemDetails
            {
                Title = "No linked Ring account",
                Detail = "This household has no Ring account to unlink.",
                Status = StatusCodes.Status404NotFound,
            });
        }
        await _linking.UnlinkAsync(link.Id, cancellationToken);
        return Ok(new { unlinked = true, householdId });
    }

    /// <summary>
    /// A masked, opaque identifier for the signed-in user. Week 1 uses the user id
    /// (opaque to Ring); a later pass can mask the email. Never browser-supplied.
    /// </summary>
    private static string MaskedIdentifierFor(Guid userId) => $"wd:{userId:N}";
}
