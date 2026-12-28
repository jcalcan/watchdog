using Microsoft.AspNetCore.Mvc;
using Watchdog.Api.Auth;
using Watchdog.Core.Dashboard;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Derived onboarding progress for the signed-in household (Ring linked,
/// devices discovered, phone alerts enabled, test alert sent). Computed from
/// real rows on every read, so the checklist can never claim a step that was
/// not actually completed. Counts and safe timestamps only.
/// </summary>
[ApiController]
[Route("api/onboarding")]
[RequireSession]
public sealed class OnboardingController : ControllerBase
{
    private readonly IDashboardQueries _queries;
    private readonly CurrentSession _current;

    public OnboardingController(IDashboardQueries queries, CurrentSession current)
    {
        _queries = queries;
        _current = current;
    }

    /// <summary>GET /api/onboarding/status — the household's onboarding checklist state.</summary>
    [HttpGet("status")]
    [RequireOwner]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        var status = await _queries.GetOnboardingStatusAsync(
            _current.HouseholdId, cancellationToken);
        return Ok(status);
    }
}
