using Microsoft.AspNetCore.Mvc;
using Watchdog.Api.Auth;
using Watchdog.Core.Dashboard;
using Watchdog.Core.Discovery;
using Watchdog.Core.Domain;
using Watchdog.Core.Health;
using Watchdog.Core.Linking;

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
    private readonly DeviceDiscoveryService _discovery;
    private readonly HealthPollingService _health;
    private readonly CurrentSession _current;
    private readonly ILogger<DevicesController> _logger;

    public DevicesController(
        IDashboardQueries queries,
        DeviceDiscoveryService discovery,
        HealthPollingService health,
        CurrentSession current,
        ILogger<DevicesController> logger)
    {
        _queries = queries;
        _discovery = discovery;
        _health = health;
        _current = current;
        _logger = logger;
    }

    /// <summary>
    /// Lists the household's devices with online state and latest battery.
    ///
    /// Self-healing load: if the household's Ring link is eligible (claimed,
    /// linked, not needs_relink) but the device list is empty — the state the
    /// staging household was stuck in — run discovery ONCE and re-query, so the
    /// dashboard populates without the user relinking.
    /// </summary>
    [HttpGet]
    [RequireCaregiverPermission(CaregiverPermission.Health)]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var devices = await _queries.GetDevicesAsync(_current.HouseholdId, cancellationToken);

        if (!HasActiveDevice(devices))
        {
            try
            {
                var count = await _discovery.DiscoverAsync(
                    _current.HouseholdId, allowRecovery: false, cancellationToken);
                _logger.LogInformation("Dashboard auto-discovery found {Count} devices.", count);
                await TryImmediateHealthPollAsync(cancellationToken);
                devices = await _queries.GetDevicesAsync(_current.HouseholdId, cancellationToken);
            }
            catch (InvalidOperationException)
            {
                // Not an eligible link (no link / unclaimed / unlinked): nothing to
                // discover. Return the empty list; the client shows the correct
                // connected/not-connected state from link-status.
            }
            catch (NeedsRelinkException)
            {
                // Relink required: leave the list empty; link-status drives the UI.
            }
            catch (TransientLinkException)
            {
                // Temporary Ring/network/refresh blip: the link is still healthy.
                // Return what we have; the Refresh button retries without relinking.
            }
            catch (ConfigurationLinkException)
            {
                // Server-side request/config error (e.g. 406): the loud log already
                // captured safe diagnostics. Return what we have so the dashboard
                // still renders; the link is left healthy.
            }
        }

        return Ok(devices);
    }

    /// <summary>
    /// Re-runs Ring device discovery for the household on demand (the dashboard's
    /// Refresh devices button) and returns the current device list. Upserts by
    /// (household, ring device id), so repeated refreshes never duplicate a device.
    /// </summary>
    [HttpPost("refresh")]
    [RequireOwner]
    public async Task<IActionResult> Refresh(CancellationToken cancellationToken)
    {
        try
        {
            // Manual refresh is an explicit user action, so allow recovery: a link
            // that was wrongly left needs_relink is refreshed in place if its
            // refresh token still works, with no relinking required.
            var count = await _discovery.DiscoverAsync(
                _current.HouseholdId, allowRecovery: true, cancellationToken);
            _logger.LogInformation("Manual refresh discovered {Count} devices.", count);
            await TryImmediateHealthPollAsync(cancellationToken);
        }
        catch (NeedsRelinkException)
        {
            return Problem(
                title: "Reconnect your Ring account",
                detail: "Your Ring connection needs to be renewed before devices can refresh.",
                statusCode: StatusCodes.Status409Conflict);
        }
        catch (TransientLinkException)
        {
            // Temporary Ring/network/refresh failure; the link is still healthy and
            // does NOT need relinking. Ask the client to retry shortly.
            return Problem(
                title: "Ring is temporarily unavailable",
                detail: "Could not reach Ring just now. Please try Refresh devices again in a moment.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (ConfigurationLinkException)
        {
            // A request/configuration bug on our side (e.g. 406 at the token
            // endpoint). Relinking will NOT help and a retry will NOT help; this is
            // a server-side fix. Surface a 500 so it is not mistaken for transient
            // or reconnect; the loud server log carries the safe diagnostics.
            return Problem(
                title: "Ring integration misconfigured",
                detail: "The Ring connection could not be refreshed due to a server configuration issue. Support has been notified.",
                statusCode: StatusCodes.Status500InternalServerError);
        }
        catch (InvalidOperationException ex)
        {
            // No eligible link (no account linked / unclaimed / unlinked).
            return Problem(
                title: "No linked Ring account",
                detail: ex.Message,
                statusCode: StatusCodes.Status409Conflict);
        }

        var devices = await _queries.GetDevicesAsync(_current.HouseholdId, cancellationToken);
        return Ok(devices);
    }

    public sealed record PowerSourceRequest(string? Source);

    /// <summary>
    /// Owner power source: "battery", "wired", or "auto" (clear manual,
    /// fall back to Ring-proven/Unknown). Household-scoped; RequireSession
    /// enforces CSRF on mutating calls. Returns refreshed device list.
    /// </summary>
    [HttpPut("{id:guid}/power-source")]
    [RequireOwner]
    public async Task<IActionResult> SetPowerSource(
        Guid id, [FromBody] PowerSourceRequest request, CancellationToken cancellationToken)
    {
        PowerType? manual = request.Source?.Trim().ToLowerInvariant() switch
        {
            "battery" => PowerType.Battery,
            "wired" => PowerType.LinePowered,
            "auto" => null,
            _ => (PowerType?)null,
        };
        if (request.Source?.Trim().ToLowerInvariant() is not ("battery" or "wired" or "auto"))
        {
            return Problem(title: "Invalid power source",
                detail: "Source must be battery, wired, or auto.",
                statusCode: StatusCodes.Status400BadRequest);
        }
        if (!await _queries.SetManualPowerTypeAsync(
                _current.HouseholdId, id, manual, cancellationToken))
        {
            return NotFound(new ProblemDetails
            {
                Title = "Device not found",
                Detail = "No such device for this household.",
                Status = StatusCodes.Status404NotFound,
            });
        }
        return Ok(await _queries.GetDevicesAsync(_current.HouseholdId, cancellationToken));
    }

    private async Task TryImmediateHealthPollAsync(CancellationToken cancellationToken)
    {
        try
        {
            var samples = await _health.PollHouseholdAsync(_current.HouseholdId, cancellationToken);
            _logger.LogInformation("Immediate health poll after discovery wrote {Count} samples.", samples);
        }
        catch (Exception ex)
        {
            // Discovery succeeded; health stays honestly pending until next poll.
            _logger.LogWarning("Immediate health poll did not complete: {Message}", ex.Message);
        }
    }

    private static bool HasActiveDevice(IReadOnlyList<DeviceView> devices) =>
        devices.Any(d => d.RemovedAt is null);

    /// <summary>Returns a device's health samples in sampled_at order for charting.</summary>
    [HttpGet("{id:guid}/health")]
    [RequireCaregiverPermission(CaregiverPermission.Health)]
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
    [RequireCaregiverPermission(CaregiverPermission.Health)]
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
