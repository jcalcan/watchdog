using Microsoft.AspNetCore.Mvc;
using Watchdog.Api.Auth;
using Watchdog.Core.Dashboard;

namespace Watchdog.Api.Controllers;

/// <summary>
/// The household's Verified Alerts feed. Thin controller: the read goes through
/// <see cref="IDashboardQueries"/>, which scopes every query by household_id, so
/// no household can see another's alerts. The acting household comes from the
/// authenticated session (<see cref="CurrentSession"/>). Only safe fields are
/// returned — never Ring account/device ids, payloads, tokens, or secrets.
/// </summary>
[ApiController]
[Route("api/alerts")]
[RequireSession]
public sealed class AlertsController : ControllerBase
{
    private readonly IDashboardQueries _queries;
    private readonly CurrentSession _current;

    public AlertsController(IDashboardQueries queries, CurrentSession current)
    {
        _queries = queries;
        _current = current;
    }

    /// <summary>
    /// Lists the household's alerts newest-first. <c>limit</c> is bounded server
    /// side (default <see cref="DashboardLimits.DefaultAlerts"/>, max
    /// <see cref="DashboardLimits.MaxAlerts"/>); <c>cursor</c> is the opaque token
    /// from a prior response's <c>nextCursor</c> for the next page.
    /// </summary>
    [HttpGet]
    [RequireCaregiverPermission(CaregiverPermission.Alerts)]
    public async Task<IActionResult> List(
        [FromQuery] int? limit,
        [FromQuery] string? cursor,
        CancellationToken cancellationToken)
    {
        var page = await _queries.GetAlertsAsync(
            _current.HouseholdId,
            limit ?? DashboardLimits.DefaultAlerts,
            cursor,
            cancellationToken);
        return Ok(page);
    }
}
