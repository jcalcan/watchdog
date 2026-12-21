using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Watchdog.Api.Auth;
using Watchdog.Core.Dashboard;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Incident Vault: durable incident list/detail over existing alert, health,
/// and delivery records. Authenticated and household-scoped via
/// <see cref="CurrentSession"/>; safe fields only — never Ring ids, payloads,
/// tokens, or secrets. Export downloads the same safe detail as JSON or CSV.
/// </summary>
[ApiController]
[Route("api/vault")]
[RequireSession]
public sealed class VaultController : ControllerBase
{
    private readonly IDashboardQueries _queries;
    private readonly CurrentSession _current;

    public VaultController(IDashboardQueries queries, CurrentSession current)
    {
        _queries = queries;
        _current = current;
    }

    /// <summary>Filtered incident list, newest first.</summary>
    [HttpGet("incidents")]
    public async Task<IActionResult> Incidents(
        [FromQuery] Guid? deviceId,
        [FromQuery] string? eventType,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] string? q,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        if (from is not null && to is not null && from.Value > to.Value)
        {
            return Problem(title: "Invalid date range", statusCode: StatusCodes.Status400BadRequest);
        }
        var rows = await _queries.GetIncidentsAsync(
            _current.HouseholdId,
            new IncidentFilter(deviceId, eventType, from, to, q, limit ?? 50),
            cancellationToken);
        return Ok(rows);
    }

    /// <summary>One incident's timeline detail, or 404 outside the household.</summary>
    [HttpGet("incidents/{groupId:guid}")]
    public async Task<IActionResult> Incident(Guid groupId, CancellationToken cancellationToken)
    {
        var detail = await _queries.GetIncidentDetailAsync(
            _current.HouseholdId, groupId, cancellationToken);
        return detail is null ? NotFound() : Ok(detail);
    }

    /// <summary>Downloads the incident detail as JSON (default) or CSV timeline.</summary>
    [HttpGet("incidents/{groupId:guid}/export")]
    public async Task<IActionResult> Export(
        Guid groupId, [FromQuery] string? format, CancellationToken cancellationToken)
    {
        var detail = await _queries.GetIncidentDetailAsync(
            _current.HouseholdId, groupId, cancellationToken);
        if (detail is null)
        {
            return NotFound();
        }
        var stamp = detail.StartedAt.UtcDateTime.ToString("yyyyMMdd-HHmm");
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            return File(Encoding.UTF8.GetBytes(ToCsv(detail)),
                "text/csv", $"watchdog-incident-{stamp}.csv");
        }
        var json = JsonSerializer.Serialize(detail, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        });
        return File(Encoding.UTF8.GetBytes(json),
            "application/json", $"watchdog-incident-{stamp}.json");
    }

    private static string ToCsv(IncidentDetailView detail)
    {
        var sb = new StringBuilder();
        sb.AppendLine("at_utc,kind,title,detail,device");
        foreach (var t in detail.Timeline)
        {
            sb.AppendLine(string.Join(',',
                Csv(t.At.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ")),
                Csv(t.Kind), Csv(t.Title), Csv(t.Detail ?? string.Empty),
                Csv(t.DeviceName ?? string.Empty)));
        }
        return sb.ToString();
    }

    private static string Csv(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
}
