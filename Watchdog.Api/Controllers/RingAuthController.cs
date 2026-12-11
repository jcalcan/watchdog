using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Watchdog.Api.Configuration;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Discovery;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Thin controller for the server-side Ring OAuth account-linking flow. All
/// logic lives in the Core services; this only translates HTTP to service calls
/// and returns problem-details on failure.
///
/// WEEK-1 SIMPLIFICATION: with no auth system yet, the acting household is the
/// configured demo household. This is documented as a temporary shim, NOT a Ring
/// assumption. Endpoints are still scoped by household id.
/// </summary>
[ApiController]
[Route("auth/ring")]
public sealed class RingAuthController : ControllerBase
{
    private readonly AccountLinkingService _linking;
    private readonly DeviceDiscoveryService _discovery;
    private readonly WatchdogDbContext _db;
    private readonly IClock _clock;
    private readonly DemoHouseholdOptions _demo;
    private readonly ILogger<RingAuthController> _logger;

    public RingAuthController(
        AccountLinkingService linking,
        DeviceDiscoveryService discovery,
        WatchdogDbContext db,
        IClock clock,
        IOptions<DemoHouseholdOptions> demo,
        ILogger<RingAuthController> logger)
    {
        _linking = linking;
        _discovery = discovery;
        _db = db;
        _clock = clock;
        _demo = demo.Value;
        _logger = logger;
    }

    /// <summary>Begins linking: redirects the user to Ring's authorization URL.</summary>
    [HttpGet("start")]
    public async Task<IActionResult> Start(CancellationToken cancellationToken)
    {
        var householdId = await ResolveHouseholdAsync(cancellationToken);
        var result = await _linking.BeginLinkAsync(householdId, cancellationToken);
        // Redirect the browser to Ring to authorize.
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
            // Invalid/expired/replayed state, or token exchange rejected.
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
    public async Task<IActionResult> Unlink(CancellationToken cancellationToken)
    {
        var householdId = await ResolveHouseholdAsync(cancellationToken);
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
    /// WEEK-1 SIMPLIFICATION: resolve (and lazily create) the configured demo
    /// household. Replaced by a real auth-derived household in a later week.
    /// </summary>
    private async Task<Guid> ResolveHouseholdAsync(CancellationToken cancellationToken)
    {
        var id = _demo.HouseholdId;
        var exists = await _db.Households.AnyAsync(h => h.Id == id, cancellationToken);
        if (!exists)
        {
            _db.Households.Add(new Household { Id = id, CreatedAt = _clock.UtcNow });
            await _db.SaveChangesAsync(cancellationToken);
        }
        return id;
    }
}
