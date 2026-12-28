using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Watchdog.Api.Auth;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Dashboard;
using Watchdog.Core.Domain;
using Watchdog.Core.Vault;

namespace Watchdog.Api.Controllers;

/// <summary>
/// Incident Vault: durable incident list/detail, authenticated snapshot/clip
/// downloads, and report packages. Household-scoped via
/// <see cref="CurrentSession"/>; safe fields only — never Ring ids, payloads,
/// tokens, pre-signed URLs, or secrets. There is no public share link: report
/// downloads require the signed-in household session.
/// </summary>
[ApiController]
[Route("api/vault")]
[RequireSession]
public sealed class VaultController : ControllerBase
{
    private readonly IDashboardQueries _queries;
    private readonly IIncidentMediaStore _media;
    private readonly IClock _clock;
    private readonly CurrentSession _current;

    public VaultController(
        IDashboardQueries queries, IIncidentMediaStore media,
        IClock clock, CurrentSession current)
    {
        _queries = queries;
        _media = media;
        _clock = clock;
        _current = current;
    }

    /// <summary>Filtered incident list, newest first.</summary>
    [HttpGet("incidents")]
    [RequireCaregiverPermission(CaregiverPermission.Vault)]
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
    [RequireCaregiverPermission(CaregiverPermission.Vault)]
    public async Task<IActionResult> Incident(Guid groupId, CancellationToken cancellationToken)
    {
        var detail = await _queries.GetIncidentDetailAsync(
            _current.HouseholdId, groupId, cancellationToken);
        return detail is null ? NotFound() : Ok(detail);
    }

    /// <summary>
    /// Serves one ready snapshot/clip to the owning household only. Inline by
    /// default for the dashboard player; ?download=true forces attachment.
    /// </summary>
    [HttpGet("incidents/{groupId:guid}/media/{mediaId:guid}")]
    [RequireCaregiverPermission(CaregiverPermission.Vault)]
    public async Task<IActionResult> Media(
        Guid groupId, Guid mediaId, [FromQuery] bool download,
        CancellationToken cancellationToken)
    {
        var range = ParseRange(Request.Headers.Range.ToString());
        VaultMediaReadResult? opened;
        try
        {
            opened = await _media.OpenReadAsync(
                _current.HouseholdId, mediaId, range, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Object storage unreachable/missing object: honest 502, no URL
            // or provider detail leaked to the client.
            return Problem(
                title: "Media storage unavailable",
                detail: "This Vault media could not be read from storage. Try again.",
                statusCode: StatusCodes.Status502BadGateway);
        }
        if (opened is null || opened.GroupId != groupId)
        {
            if (opened is not null)
            {
                await opened.DisposeAsync();
            }
            return NotFound();
        }
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers.AcceptRanges = "bytes";
        if (opened.Range is not null && opened.TotalLength is { } total)
        {
            Response.StatusCode = StatusCodes.Status206PartialContent;
            Response.Headers.ContentRange =
                $"bytes {opened.Range.Start}-{opened.Range.Start + (opened.Length ?? 0) - 1}/{total}";
        }
        if (opened.Length is { } length)
        {
            Response.ContentLength = length;
        }
        return File(
            opened.Stream,
            opened.ContentType ?? "application/octet-stream",
            download ? opened.FileName : null);
    }

    /// <summary>
    /// Backfill/retry camera media for an incident. CSRF-protected by
    /// RequireSession. Ready media is untouched; unavailable rows get a fresh
    /// bounded fetch window.
    /// </summary>
    [HttpPost("incidents/{groupId:guid}/media/fetch")]
    [RequireOwner]
    public async Task<IActionResult> FetchMedia(Guid groupId, CancellationToken cancellationToken)
    {
        var detail = await _queries.GetIncidentDetailAsync(
            _current.HouseholdId, groupId, cancellationToken);
        if (detail is null)
        {
            return NotFound();
        }
        var changed = await _media.EnsureForIncidentAsync(
            _current.HouseholdId, groupId, _clock.UtcNow, cancellationToken);
        var updated = await _queries.GetIncidentDetailAsync(
            _current.HouseholdId, groupId, cancellationToken);
        return Ok(new { queued = changed, detail = updated });
    }


    public sealed record PurgeMediaBody(string? Confirmation);

    /// <summary>
    /// POST /api/vault/media/purge — owner-only, CSRF-protected purge of all
    /// existing Vault snapshots/clips (DB bytea + object storage), marking
    /// rows unavailable/retention_expired. Account, devices, alerts, and
    /// timelines are preserved. Requires typed "DELETE MEDIA".
    /// </summary>
    [HttpPost("media/purge")]
    [RequireOwner]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> PurgeMedia(
        [FromBody] PurgeMediaBody body, CancellationToken cancellationToken)
    {
        var result = await _media.PurgeAllForHouseholdAsync(
            _current.UserId, _current.HouseholdId, body?.Confirmation,
            _clock.UtcNow, cancellationToken);
        return result.Outcome switch
        {
            VaultMediaPurgeOutcome.Purged => Ok(new
            {
                purged = true,
                purgedCount = result.PurgedCount,
                message = "All Vault snapshots and clips were deleted. " +
                    "Your account, devices, alerts, and incident timelines were kept.",
            }),
            VaultMediaPurgeOutcome.NotOwner => Problem(
                title: "Owner only",
                detail: "Only the household owner can delete all Vault media.",
                statusCode: StatusCodes.Status403Forbidden),
            VaultMediaPurgeOutcome.InvalidConfirmation => Problem(
                title: "Confirmation required",
                detail: "Type DELETE MEDIA exactly to confirm.",
                statusCode: StatusCodes.Status400BadRequest),
            _ => Problem(
                title: "Media storage unavailable",
                detail: $"{result.PurgedCount} item(s) were deleted, but " +
                    $"{result.FailedCount} could not be deleted from object " +
                    "storage and were kept. Try again.",
                statusCode: StatusCodes.Status502BadGateway),
        };
    }

    /// <summary>Downloads the incident detail as JSON (default) or CSV timeline.</summary>
    [HttpGet("incidents/{groupId:guid}/export")]
    [RequireCaregiverPermission(CaregiverPermission.Vault)]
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
        if (string.Equals(format, "zip", StringComparison.OrdinalIgnoreCase))
        {
            var media = await _media.GetMetadataForIncidentAsync(
                _current.HouseholdId, groupId, cancellationToken);
            var zip = await BuildReportZipAsync(detail, media, cancellationToken);
            return File(zip, "application/zip", $"watchdog-incident-{stamp}.zip");
        }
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

    private async Task<MemoryStream> BuildReportZipAsync(
        IncidentDetailView detail, IReadOnlyList<IncidentMediaMetadata> media,
        CancellationToken cancellationToken)
    {
        // Fetch and write one media item at a time: peak memory is the zip
        // buffer plus a single clip, never every clip in the incident.
        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddText(zip, "summary.txt", SummaryText(detail, media));
            AddBytes(zip, "summary.pdf", SummaryPdf(detail, media));
            AddText(zip, "timeline.json", JsonSerializer.Serialize(detail, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true,
            }));
            AddText(zip, "timeline.csv", ToCsv(detail));
            foreach (var item in media.Where(m => m.Status == IncidentMediaStatus.Ready))
            {
                await using var opened = await _media.OpenReadAsync(
                    _current.HouseholdId, item.Id, null, cancellationToken);
                if (opened is null)
                {
                    continue;
                }
                var name = SafeFileName(item.FileName
                    ?? $"{item.Kind.ToString().ToLowerInvariant()}-{item.Id:N}.bin");
                var entry = zip.CreateEntry($"media/{name}", CompressionLevel.NoCompression);
                using var stream = entry.Open();
                await opened.Stream.CopyToAsync(stream, cancellationToken);
            }
        }
        output.Position = 0;
        return output;
    }

    /// <summary>Parses a single HTTP byte range; multi-range/invalid = full body.</summary>
    private static VaultMediaRange? ParseRange(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)
            || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)
            || header.Contains(','))
        {
            return null;
        }
        var parts = header[6..].Split('-', 2);
        if (parts.Length != 2 || !long.TryParse(parts[0], out var start) || start < 0)
        {
            return null;
        }
        long? end = null;
        if (!string.IsNullOrWhiteSpace(parts[1]))
        {
            if (!long.TryParse(parts[1], out var parsedEnd) || parsedEnd < start)
            {
                return null;
            }
            end = parsedEnd;
        }
        return new VaultMediaRange(start, end);
    }

    private static void AddText(ZipArchive zip, string name, string text) =>
        AddBytes(zip, name, Encoding.UTF8.GetBytes(text));

    private static void AddBytes(ZipArchive zip, string name, byte[] bytes)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string SummaryText(
        IncidentDetailView detail, IReadOnlyList<IncidentMediaMetadata> media)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Watchdog incident report {detail.StartedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"Events: {detail.Alerts.Count}");
        sb.AppendLine($"Devices: {string.Join(", ", detail.Alerts.Select(a => a.DeviceName).Distinct())}");
        sb.AppendLine();
        sb.AppendLine("Timeline");
        foreach (var t in detail.Timeline)
        {
            sb.AppendLine($"{t.At.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC — {t.Title}"
                + (t.Detail is null ? string.Empty : $" ({t.Detail})"));
        }
        sb.AppendLine();
        sb.AppendLine(detail.MediaNote);
        foreach (var item in media)
        {
            sb.AppendLine(
                $"Media: {item.Kind} {item.Status}"
                + (item.FileName is null ? string.Empty : $" {item.FileName}")
                + (item.SizeBytes is null ? string.Empty : $" {item.SizeBytes} bytes")
                + (item.Sha256 is null ? string.Empty : $" sha256={item.Sha256}")
                + (item.UnavailableReason is null ? string.Empty : $" reason={item.UnavailableReason}"));
        }
        sb.AppendLine();
        sb.AppendLine("Watchdog is an independent project and is not endorsed by Ring.");
        return sb.ToString();
    }

    /// <summary>Minimal dependency-free one-page PDF summary.</summary>
    private static byte[] SummaryPdf(
        IncidentDetailView detail, IReadOnlyList<IncidentMediaMetadata> media)
    {
        var lines = SummaryText(detail, media)
            .Replace("\r", string.Empty)
            .Split('\n')
            .Take(48)
            .Select(line => line.Length > 105 ? line[..105] : line)
            .ToList();
        var content = new StringBuilder("BT /F1 10 Tf 48 750 Td 13 TL\n");
        foreach (var line in lines)
        {
            content.Append('(')
                .Append(line.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)")
                    .Replace("—", "-"))
                .Append(") Tj T*\n");
        }
        content.Append("ET");
        var contentBytes = Encoding.ASCII.GetBytes(content.ToString());
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {contentBytes.Length} >>\nstream\n{content}\nendstream",
        };
        using var pdf = new MemoryStream();
        void Write(string value)
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            pdf.Write(bytes, 0, bytes.Length);
        }
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Position);
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Position;
        Write($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write($"{offset:0000000000} 00000 n \n");
        }
        Write($"trailer << /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
        return pdf.ToArray();
    }

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(value.Select(c => invalid.Contains(c) ? '-' : c).ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "media.bin" : safe;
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
