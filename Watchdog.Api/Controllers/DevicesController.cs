using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Watchdog.Api.Configuration;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Dashboard;
using Watchdog.Core.Domain;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Dashboard data the React client consumes. Thin controller: all reads go
/// through <see cref="IDashboardQueries"/>, which scopes EVERY query by
/// household_id. Cross-household access is a security bug, not a feature.
///
/// WEEK-1 SIMPLIFICATION: the acting household is the configured demo household
/// until real auth exists. Documented shim, not a Ring assumption.
/// </summary>
[ApiController]
[Route("api/devices")]
public sealed class DevicesController : ControllerBase
{
    private readonly IDashboardQueries _queries;
    private readonly WatchdogDbContext _db;
    private readonly IClock _clock;
    private readonly DemoHouseholdOptions _demo;

    public DevicesController(
        IDashboardQueries queries,
        WatchdogDbContext db,
        IClock clock,
        IOptions<DemoHouseholdOptions> demo)
    {
        _queries = queries;
        _db = db;
        _clock = clock;
        _demo = demo.Value;
    }

    /// <summary>Lists the household's devices with online state and latest battery.</summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var householdId = await ResolveHouseholdAsync(cancellationToken);
        var devices = await _queries.GetDevicesAsync(householdId, cancellationToken);
        return Ok(devices);
    }

    /// <summary>Returns a device's health samples in sampled_at order for charting.</summary>
    [HttpGet("{id:guid}/health")]
    public async Task<IActionResult> Health(
        Guid id,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var householdId = await ResolveHouseholdAsync(cancellationToken);
        var samples = await _queries.GetDeviceHealthAsync(householdId, id, from, to, cancellationToken);
        if (samples is null)
        {
            // Device not found in this household: do not reveal other households' ids.
            return NotFound(new ProblemDetails
            {
                Title = "Device not found",
                Detail = "No such device for this household.",
                Status = StatusCodes.Status404NotFound,
            });
        }
        return Ok(samples);
    }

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
