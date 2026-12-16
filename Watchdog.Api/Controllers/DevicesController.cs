using Microsoft.AspNetCore.Mvc;
using Watchdog.Api.Auth;
using Watchdog.Core.Dashboard;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Dashboard data the React client consumes. Thin controller: all reads go
/// through <see cref="IDashboardQueries"/>, which scopes EVERY query by
/// household_id. Cross-household access is a security bug, not a feature.
///
/// The acting household comes from the authenticated session
/// (<see cref="CurrentSession"/>); there is no demo household on this path.
/// </summary>
[ApiController]
[Route("api/devices")]
[RequireSession]
public sealed class DevicesController : ControllerBase
{
    private readonly IDashboardQueries _queries;
    private readonly CurrentSession _current;

    public DevicesController(IDashboardQueries queries, CurrentSession current)
    {
        _queries = queries;
        _current = current;
    }

    /// <summary>Lists the household's devices with online state and latest battery.</summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var devices = await _queries.GetDevicesAsync(_current.HouseholdId, cancellationToken);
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
        IReadOnlyList<HealthSampleView>? samples;
        try
        {
            samples = await _queries.GetDeviceHealthAsync(_current.HouseholdId, id, from, to, cancellationToken);
        }
        catch (InvalidTimeRangeException ex)
        {
            return Problem(title: "Invalid time range", detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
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

    /// <summary>Returns a device's battery / online / signal history series for charting.</summary>
    [HttpGet("{id:guid}/history")]
    public async Task<IActionResult> History(
        Guid id,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        DeviceHealthHistory? history;
        try
        {
            history = await _queries.GetDeviceHistoryAsync(_current.HouseholdId, id, from, to, cancellationToken);
        }
        catch (InvalidTimeRangeException ex)
        {
            return Problem(title: "Invalid time range", detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        if (history is null)
        {
            return NotFound(new ProblemDetails
            {
                Title = "Device not found",
                Detail = "No such device for this household.",
                Status = StatusCodes.Status404NotFound,
            });
        }
        return Ok(history);
    }
}
