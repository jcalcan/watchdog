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
                d.LastOnlineState, d.LastSeenAt, latestBattery, d.RemovedAt));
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
