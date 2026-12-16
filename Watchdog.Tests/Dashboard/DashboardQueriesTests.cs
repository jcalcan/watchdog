using Watchdog.Core.Dashboard;
using Watchdog.Core.Domain;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;

namespace Watchdog.Tests.Dashboard;

/// <summary>
/// Hh2 dashboard-query tests: per-device battery/online/signal series, null
/// battery excluded from the battery series, household authorization (cross-
/// household returns null -> the controller 404s), and time-range validation.
/// </summary>
public class DashboardQueriesTests
{
    private static readonly Guid HouseholdA = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid HouseholdB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");

    [Fact]
    public async Task History_splits_series_and_excludes_null_battery()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var deviceId = SeedDevice(db, HouseholdA, "dev-1");
        var t0 = DateTimeOffset.Parse("2026-12-15T00:00:00Z");

        // Three samples: battery 80, battery null (line-powered reading), battery 60.
        AddSample(db, deviceId, t0, online: true, battery: 80, signal: "good");
        AddSample(db, deviceId, t0.AddHours(1), online: false, battery: null, signal: "weak");
        AddSample(db, deviceId, t0.AddHours(2), online: true, battery: 60, signal: null);
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        var history = await queries.GetDeviceHistoryAsync(HouseholdA, deviceId, null, null);

        Assert.NotNull(history);
        // Battery series excludes the null point -> 2 points, oldest first.
        Assert.Equal(2, history!.Battery.Count);
        Assert.Equal(80, history.Battery[0].BatteryPercent);
        Assert.Equal(60, history.Battery[1].BatteryPercent);
        // Online series keeps all 3 points.
        Assert.Equal(3, history.Online.Count);
        Assert.True(history.Online[0].Online);
        Assert.False(history.Online[1].Online);
        // Signal series excludes the null-signal point -> 2 points.
        Assert.Equal(2, history.Signal.Count);
        Assert.Equal("good", history.Signal[0].Value);
    }

    [Fact]
    public async Task Cross_household_device_returns_null()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var deviceB = SeedDevice(db, HouseholdB, "dev-b");
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);

        // Household A asks for household B's device -> null (controller 404s, no leak).
        Assert.Null(await queries.GetDeviceHistoryAsync(HouseholdA, deviceB, null, null));
        Assert.Null(await queries.GetDeviceHealthAsync(HouseholdA, deviceB, null, null));
    }

    [Fact]
    public async Task Invalid_time_range_throws()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var deviceId = SeedDevice(db, HouseholdA, "dev-1");
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        var from = DateTimeOffset.Parse("2026-12-15T05:00:00Z");
        var to = DateTimeOffset.Parse("2026-12-15T01:00:00Z"); // before from

        await Assert.ThrowsAsync<InvalidTimeRangeException>(
            () => queries.GetDeviceHistoryAsync(HouseholdA, deviceId, from, to));
        await Assert.ThrowsAsync<InvalidTimeRangeException>(
            () => queries.GetDeviceHealthAsync(HouseholdA, deviceId, from, to));
    }

    [Fact]
    public async Task Time_range_filters_samples()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var deviceId = SeedDevice(db, HouseholdA, "dev-1");
        var t0 = DateTimeOffset.Parse("2026-12-15T00:00:00Z");
        AddSample(db, deviceId, t0, true, 90, "good");
        AddSample(db, deviceId, t0.AddHours(5), true, 80, "good");
        AddSample(db, deviceId, t0.AddHours(10), true, 70, "good");
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        var history = await queries.GetDeviceHistoryAsync(
            HouseholdA, deviceId, t0.AddHours(1), t0.AddHours(6));

        Assert.NotNull(history);
        var point = Assert.Single(history!.Battery);
        Assert.Equal(80, point.BatteryPercent); // only the 05:00 sample is in range
    }

    [Fact]
    public async Task Device_list_includes_latest_battery()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var deviceId = SeedDevice(db, HouseholdA, "dev-1");
        var t0 = DateTimeOffset.Parse("2026-12-15T00:00:00Z");
        AddSample(db, deviceId, t0, true, 90, "good");
        AddSample(db, deviceId, t0.AddHours(6), true, 55, "good"); // latest
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        var devices = await queries.GetDevicesAsync(HouseholdA);
        Assert.Equal(55, Assert.Single(devices).LatestBatteryPercent);
    }

    private static Guid SeedDevice(WatchdogDbContext db, Guid householdId, string ringId)
    {
        if (!db.Households.Any(h => h.Id == householdId))
        {
            db.Households.Add(new Household { Id = householdId, CreatedAt = DateTimeOffset.UtcNow });
        }
        var id = Guid.NewGuid();
        db.Devices.Add(new Device
        {
            Id = id,
            HouseholdId = householdId,
            RingDeviceId = ringId,
            Name = "Device " + ringId,
            PowerType = PowerType.Battery,
        });
        return id;
    }

    private static void AddSample(
        WatchdogDbContext db, Guid deviceId, DateTimeOffset at, bool online, int? battery, string? signal)
    {
        db.HealthSamples.Add(new HealthSample
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            SampledAt = at,
            OnlineState = online,
            BatteryPercent = battery,
            SignalStrength = signal,
            Source = HealthSampleSource.Poll,
        });
    }
}
