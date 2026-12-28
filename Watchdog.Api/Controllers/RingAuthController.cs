using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Watchdog.Api.Auth;
using Watchdog.Core.Discovery;
using Watchdog.Core.Health;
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
    private readonly DeviceDiscoveryService _discovery;
    private readonly HealthPollingService _health;
    private readonly CurrentSession _current;
    private readonly WatchdogDbContext _db;
    private readonly ILogger<RingAuthController> _logger;

    public RingAuthController(
        AccountLinkingService linking,
        DeviceDiscoveryService discovery,
        HealthPollingService health,
        CurrentSession current,
        WatchdogDbContext db,
        ILogger<RingAuthController> logger)
    {
        _linking = linking;
        _discovery = discovery;
        _health = health;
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
        [FromForm] string? code, CancellationToken cancellationToken)
    {
        // Ring's real one-way exchange sends ONLY the authorization code (form-
        // encoded), no household. The household is unknown until a signed-in user
        // claims the link later via the Account Link nonce, so we store the token
        // UNCLAIMED keyed by the Ring account id.
        if (string.IsNullOrWhiteSpace(code))
        {
            return Problem(title: "Missing code", statusCode: StatusCodes.Status400BadRequest);
        }
        try
        {
            await _linking.HandleTokenExchangeAsync(code, cancellationToken);
        }
        catch (Exception ex)
        {
            // Message only, never the code or tokens.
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
    [RequireOwner]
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
            _current.HouseholdId, body.Nonce!, body.TimeMs, accountIdentifier, cancellationToken);

        // On a successful claim, discover devices right away so the dashboard is
        // populated without a second manual step. Discovery is best-effort: the
        // link is already claimed, so a discovery hiccup must not fail the claim.
        // The dashboard and the Refresh button provide a retry path.
        if (result is ClaimResult.Claimed)
        {
            await TryDiscoverAfterClaimAsync(_current.HouseholdId, cancellationToken);
        }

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
    [RequireOwner]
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
    /// Runs discovery after a successful claim, swallowing any failure. Logs only
    /// the device COUNT on success (never device ids/names); logs a message-only
    /// line on failure. The claim has already committed, so this never surfaces
    /// an error to the caller.
    /// </summary>
    private async Task TryDiscoverAfterClaimAsync(Guid householdId, CancellationToken cancellationToken)
    {
        try
        {
            var count = await _discovery.DiscoverAsync(householdId, allowRecovery: false, cancellationToken);
            _logger.LogInformation("Discovery after claim found {Count} devices.", count);
            var samples = await _health.PollHouseholdAsync(householdId, cancellationToken);
            _logger.LogInformation("Immediate health poll after claim wrote {Count} samples.", samples);
        }
        catch (Exception ex)
        {
            // Message only; the Refresh button / dashboard auto-discovery retries.
            _logger.LogWarning("Discovery after claim did not complete: {Message}", ex.Message);
        }
    }

    /// <summary>
    /// A masked, opaque identifier for the signed-in user. Week 1 uses the user id
    /// (opaque to Ring); a later pass can mask the email. Never browser-supplied.
    /// </summary>
    private static string MaskedIdentifierFor(Guid userId) => $"wd:{userId:N}";
}
