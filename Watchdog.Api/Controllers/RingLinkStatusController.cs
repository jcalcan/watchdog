using Microsoft.AspNetCore.Mvc;
using Watchdog.Api.Auth;
using Watchdog.Core.Dashboard;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Read-only Ring link state for the signed-in household. Returns only the UI
/// state (unlinked / awaiting / claimed / needs_relink) plus safe timestamps —
/// never the Ring account id, tokens, nonce, scopes, or any secret.
/// </summary>
[ApiController]
[Route("api/ring")]
[RequireSession]
public sealed class RingLinkStatusController : ControllerBase
{
    private readonly IDashboardQueries _queries;
    private readonly CurrentSession _current;

    public RingLinkStatusController(IDashboardQueries queries, CurrentSession current)
    {
        _queries = queries;
        _current = current;
    }

    /// <summary>GET /api/ring/link-status — the household's link state + safe timestamps.</summary>
    [HttpGet("link-status")]
    public async Task<IActionResult> LinkStatus(CancellationToken cancellationToken)
    {
        var status = await _queries.GetLinkStatusAsync(_current.HouseholdId, cancellationToken);
        return Ok(status);
    }
}
