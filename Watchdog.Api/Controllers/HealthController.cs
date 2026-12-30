using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Watchdog.Infrastructure.Persistence;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Deployment health probes. Both are unauthenticated and return NO secrets.
///   - GET /health/live  : 200 if the process is up.
///   - GET /health/ready : 200 only if the database is reachable AND migrations
///                         are current; otherwise 503.
/// </summary>
[ApiController]
public sealed class HealthController : ControllerBase
{
    private readonly WatchdogDbContext _db;
    private readonly ILogger<HealthController> _logger;

    public HealthController(WatchdogDbContext db, ILogger<HealthController> logger)
    {
        _db = db;
        _logger = logger;
    }

    [HttpGet("health/live")]
    public IActionResult Live() => Ok(new { status = "live" });

    [HttpGet("health/ready")]
    public async Task<IActionResult> Ready(CancellationToken cancellationToken)
    {
        try
        {
            // DB reachable?
            var canConnect = await _db.Database.CanConnectAsync(cancellationToken);
            if (!canConnect)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { status = "not_ready", reason = "database_unreachable" });
            }

            // Migrations current? (no pending migrations)
            var pending = await _db.Database.GetPendingMigrationsAsync(cancellationToken);
            if (pending.Any())
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { status = "not_ready", reason = "migrations_pending" });
            }

            return Ok(new { status = "ready" });
        }
        catch (Exception ex)
        {
            // Do not leak connection strings or stack traces in the response.
            _logger.LogWarning(ex, "Readiness check failed.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { status = "not_ready", reason = "error" });
        }
    }
}
