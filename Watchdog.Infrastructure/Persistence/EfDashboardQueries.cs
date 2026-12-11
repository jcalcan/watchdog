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
            // Latest battery reading: the most recent sample that reported one.
            // Ordering is done client-side after materializing the (small, 7-day
            // retention) battery samples, because the SQLite test provider cannot
            // ORDER BY a DateTimeOffset; Postgres would order server-side fine.
            var batterySamples = await _db.HealthSamples
                .Where(s => s.DeviceId == d.Id && s.BatteryPercent != null)
                .Select(s => new { s.SampledAt, s.BatteryPercent })
                .ToListAsync(cancellationToken);
            var latestBattery = batterySamples
                .OrderByDescending(s => s.SampledAt)
                .Select(s => s.BatteryPercent)
                .FirstOrDefault();

            views.Add(new DeviceView(
                d.Id, d.RingDeviceId, d.Name, d.Kind, d.PowerType,
                d.LastOnlineState, d.LastSeenAt, latestBattery));
        }

        return views;
    }

    public async Task<IReadOnlyList<HealthSampleView>?> GetDeviceHealthAsync(
        Guid householdId,
        Guid deviceId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        // Confirm the device belongs to the household before returning any samples.
        var owned = await _db.Devices
            .AnyAsync(d => d.Id == deviceId && d.HouseholdId == householdId, cancellationToken);
        if (!owned)
        {
            return null;
        }

        var query = _db.HealthSamples.Where(s => s.DeviceId == deviceId);
        if (from is not null)
        {
            query = query.Where(s => s.SampledAt >= from.Value);
        }
        if (to is not null)
        {
            query = query.Where(s => s.SampledAt <= to.Value);
        }

        // Materialize then order by sampled_at client-side: the SQLite test
        // provider cannot ORDER BY a DateTimeOffset. Per-device sample volume is
        // small (7-day retention), so this is cheap; Postgres could order in SQL.
        var rows = await query
            .Select(s => new HealthSampleView(
                s.SampledAt, s.OnlineState, s.BatteryPercent, s.Source.ToString()))
            .ToListAsync(cancellationToken);

        return rows
            .OrderBy(s => s.SampledAt)
            .ToList();
    }
}
