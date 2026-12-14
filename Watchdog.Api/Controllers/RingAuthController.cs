using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Watchdog.Api.Auth;
using Watchdog.Core.Discovery;
using Watchdog.Core.Linking;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Thin controller for the server-side Ring OAuth account-linking flow. All
/// logic lives in the Core services; this only translates HTTP to service calls
/// and returns problem-details on failure.
///
/// The acting household comes from the authenticated session
/// (<see cref="CurrentSession"/>) — no demo household. The OAuth callback itself
/// is a top-level Ring redirect (GET) and is handled in the linking flow; the
/// household it completes against is carried by the linking state, not the cookie.
/// </summary>
[ApiController]
[Route("auth/ring")]
public sealed class RingAuthController : ControllerBase
{
    private readonly AccountLinkingService _linking;
    private readonly DeviceDiscoveryService _discovery;
    private readonly WatchdogDbContext _db;
    private readonly CurrentSession _current;
    private readonly ILogger<RingAuthController> _logger;

    public RingAuthController(
        AccountLinkingService linking,
        DeviceDiscoveryService discovery,
        WatchdogDbContext db,
        CurrentSession current,
        ILogger<RingAuthController> logger)
    {
        _linking = linking;
        _discovery = discovery;
        _db = db;
        _current = current;
        _logger = logger;
    }

    /// <summary>Begins linking: redirects the signed-in user to Ring's authorization URL.</summary>
    [HttpGet("start")]
    [RequireSession]
    public async Task<IActionResult> Start(CancellationToken cancellationToken)
    {
        var result = await _linking.BeginLinkAsync(_current.HouseholdId, cancellationToken);
        return Redirect(result.AuthorizationUrl);
    }

    /// <summary>Ring redirects here after authorization; completes the link then discovers devices.</summary>
    [HttpGet("callback")]
    public async Task<IActionResult> Callback(
        [FromQuery] string? code, [FromQuery] string? state, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
        {
            return Problem(
                title: "Missing OAuth parameters",
                detail: "Both 'code' and 'state' are required on the callback.",
                statusCode: StatusCodes.Status400BadRequest);
        }
        Guid householdId;
        try
        {
            householdId = await _linking.CompleteLinkAsync(code, state, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Ring callback rejected: {Message}", ex.Message);
            return Problem(
                title: "OAuth linking failed",
                detail: ex.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
        var deviceCount = await _discovery.DiscoverAsync(householdId, cancellationToken);
        return Ok(new { linked = true, householdId, discoveredDevices = deviceCount });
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
}
