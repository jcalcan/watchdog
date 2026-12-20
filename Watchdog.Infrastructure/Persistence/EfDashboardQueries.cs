using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Dashboard;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// EF Core read model for the dashboard. Every query filters by household_id so
/// no household can ever see another household's data.
/// </summary>
public sealed class EfDashboardQueries : IDashboardQueries
{
    private readonly WatchdogDbContext _db;

    public EfDashboardQueries(WatchdogDbContext db) => _db = db;

    public async Task<IReadOnlyList<DeviceView>> GetDevicesAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        var devices = await _db.Devices
            .Where(d => d.HouseholdId == householdId)
            .OrderBy(d => d.Name)
            .ToListAsync(cancellationToken);

        var views = new List<DeviceView>(devices.Count);
        foreach (var d in devices)
        {
            // Materialize this device's samples once (small, 7-day retention) and
            // compute the latest readings client-side: the SQLite test provider
            // cannot ORDER BY a DateTimeOffset; Postgres would order server-side.
            var samples = await _db.HealthSamples
                .Where(s => s.DeviceId == d.Id)
                .Select(s => new { s.SampledAt, s.BatteryPercent, s.SignalStrength })
                .ToListAsync(cancellationToken);

            // Latest battery: newest sample that actually reported a battery value.
            var latestBattery = samples
                .Where(s => s.BatteryPercent != null)
                .OrderByDescending(s => s.SampledAt)
                .Select(s => s.BatteryPercent)
                .FirstOrDefault();

            // Latest signal + sampled_at: the newest sample overall (null if none).
            var newest = samples.OrderByDescending(s => s.SampledAt).FirstOrDefault();

            views.Add(new DeviceView(
                d.Id, d.RingDeviceId, d.Name, d.Kind, d.PowerType,
                d.LastOnlineState, d.LastSeenAt, latestBattery, d.RemovedAt,
                newest?.SignalStrength, newest?.SampledAt));
        }

        return views;
    }

    public async Task<AlertPage> GetAlertsAsync(
        Guid householdId, int limit, string? cursor, CancellationToken cancellationToken = default)
    {
        var pageSize = Math.Clamp(limit, 1, DashboardLimits.MaxAlerts);

        // Join alert -> device to surface the device NAME (never the Ring device
        // id). Scoped strictly to the household. Materialize then order in memory:
        // the SQLite test provider cannot ORDER BY a DateTimeOffset in SQL, and a
        // household's alert set is bounded.
        var rows = await (
            from a in _db.Alerts
            where a.HouseholdId == householdId
            join d in _db.Devices on a.DeviceId equals d.Id into dj
            from d in dj.DefaultIfEmpty()
            join e in _db.WebhookEvents on a.WebhookEventId equals e.Id into ej
            from e in ej.DefaultIfEmpty()
            select new
            {
                a.Id,
                DeviceName = d != null ? d.Name : "Unknown device",
                EventType = e != null ? e.EventType : (a.ReasonCodes ?? string.Empty),
                SubType = e != null ? e.SubType : null,
                EventTimeUtc = e != null ? e.EventTimeUtc : null,
                a.CreatedAt,
                a.GroupId,
            }).ToListAsync(cancellationToken);

        // Newest first; (CreatedAt desc, Id desc) is a stable total order.
        var ordered = rows
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .ToList();

        // Cursor = the last (CreatedAt, Id) returned; skip past it for the next page.
        if (TryDecodeAlertCursor(cursor, out var afterTicks, out var afterId))
        {
            var afterCreated = new DateTimeOffset(afterTicks, TimeSpan.Zero);
            ordered = ordered
                .Where(r => r.CreatedAt < afterCreated
                    || (r.CreatedAt == afterCreated && r.Id.CompareTo(afterId) < 0))
                .ToList();
        }

        var page = ordered.Take(pageSize).ToList();
        var views = page
            .Select(r => new AlertView(
                r.Id, r.DeviceName, r.EventType, r.SubType, r.EventTimeUtc, r.CreatedAt,
                // An empty group id (pre-grouping rows) is NOT a real incident:
                // surface each such alert as its own singleton group (its own id),
                // so legacy rows never collapse into one bogus incident.
                r.GroupId == Guid.Empty ? r.Id : r.GroupId))
            .ToList();

        // Emit a next cursor only when a full page was returned AND more remain.
        string? nextCursor = null;
        if (page.Count == pageSize && ordered.Count > pageSize)
        {
            var last = page[^1];
            nextCursor = EncodeAlertCursor(last.CreatedAt, last.Id);
        }

        return new AlertPage(views, nextCursor);
    }

    /// <summary>Opaque cursor: base64url of "{utcTicks}:{guid}". Carries no secret.</summary>
    private static string EncodeAlertCursor(DateTimeOffset createdAt, Guid id)
    {
        var raw = $"{createdAt.UtcTicks}:{id:N}";
        return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(raw))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static bool TryDecodeAlertCursor(string? cursor, out long ticks, out Guid id)
    {
        ticks = 0;
        id = Guid.Empty;
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return false;
        }
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var raw = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var parts = raw.Split(':', 2);
            return parts.Length == 2
                && long.TryParse(parts[0], out ticks)
                && Guid.TryParseExact(parts[1], "N", out id);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<HealthSampleView>?> GetDeviceHealthAsync(
        Guid householdId,
        Guid deviceId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        ValidateRange(from, to);

        // Confirm the device belongs to the household before returning any samples.
        if (!await OwnsDeviceAsync(householdId, deviceId, cancellationToken))
        {
            return null;
        }

        var rows = await LoadSamplesAsync(deviceId, from, to, cancellationToken);
        return rows
            .OrderBy(s => s.SampledAt)
            .Take(DashboardLimits.MaxPoints)
            .Select(s => new HealthSampleView(
                s.SampledAt, s.OnlineState, s.BatteryPercent, s.SignalStrength, s.Source.ToString()))
            .ToList();
    }

    public async Task<DeviceHealthHistory?> GetDeviceHistoryAsync(
        Guid householdId,
        Guid deviceId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        ValidateRange(from, to);

        if (!await OwnsDeviceAsync(householdId, deviceId, cancellationToken))
        {
            return null;
        }

        var ordered = (await LoadSamplesAsync(deviceId, from, to, cancellationToken))
            .OrderBy(s => s.SampledAt)
            .Take(DashboardLimits.MaxPoints)
            .ToList();

        // Battery series excludes null points so the line is not broken by
        // line-powered / unreported readings.
        var battery = ordered
            .Where(s => s.BatteryPercent is not null)
            .Select(s => new BatteryPoint(s.SampledAt, s.BatteryPercent!.Value))
            .ToList();

        var online = ordered
            .Select(s => new OnlinePoint(s.SampledAt, s.OnlineState))
            .ToList();

        var signal = ordered
            .Where(s => !string.IsNullOrEmpty(s.SignalStrength))
            .Select(s => new SignalPoint(s.SampledAt, s.SignalStrength!))
            .ToList();

        return new DeviceHealthHistory(battery, online, signal);
    }

    public async Task<LinkStatusView> GetLinkStatusAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        // Project ONLY the fields the UI needs; never load/return account id,
        // tokens, nonce, scopes, or any secret.
        var link = await _db.RingAccountLinks
            .Where(l => l.HouseholdId == householdId)
            .Select(l => new
            {
                l.ClaimStatus,
                l.NeedsRelink,
                l.LinkedAt,
                l.UnlinkedAt,
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (link is null || link.UnlinkedAt is not null)
        {
            // No link, or it was unlinked -> unlinked.
            return new LinkStatusView(LinkStatus.Unlinked, LinkedAt: null, link?.UnlinkedAt);
        }
        if (link.NeedsRelink)
        {
            return new LinkStatusView(LinkStatus.NeedsRelink, link.LinkedAt, null);
        }

        var state = link.ClaimStatus == Watchdog.Core.Domain.ClaimStatus.Claimed
            ? LinkStatus.Claimed
            : LinkStatus.Awaiting;
        // LinkedAt is only meaningful once claimed.
        return new LinkStatusView(state, state == LinkStatus.Claimed ? link.LinkedAt : null, null);
    }

    private async Task<bool> OwnsDeviceAsync(Guid householdId, Guid deviceId, CancellationToken ct) =>
        await _db.Devices.AnyAsync(d => d.Id == deviceId && d.HouseholdId == householdId, ct);

    private async Task<List<SampleRow>> LoadSamplesAsync(
        Guid deviceId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        // Materialize then order/compare client-side: the SQLite test provider
        // cannot ORDER BY or compare DateTimeOffset in SQL. Per-device sample
        // volume is small (7-day retention), so this is cheap; Postgres would do
        // it server-side fine.
        var rows = await _db.HealthSamples
            .Where(s => s.DeviceId == deviceId)
            .Select(s => new SampleRow(s.SampledAt, s.OnlineState, s.BatteryPercent, s.SignalStrength, s.Source.ToString()))
            .ToListAsync(ct);

        return rows
            .Where(s => (from is null || s.SampledAt >= from.Value)
                     && (to is null || s.SampledAt <= to.Value))
            .ToList();
    }

    private static void ValidateRange(DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is not null && to is not null && from.Value > to.Value)
        {
            throw new InvalidTimeRangeException("'from' must not be after 'to'.");
        }
    }

    private sealed record SampleRow(
        DateTimeOffset SampledAt, bool OnlineState, int? BatteryPercent, string? SignalStrength, string Source);
}
