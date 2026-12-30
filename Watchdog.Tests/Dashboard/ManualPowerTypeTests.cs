using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;

namespace Watchdog.Tests.Dashboard;

/// <summary>
/// Owner power source: Ring reports no power for cameras/doorbells, so the
/// manual Battery/Wired choice is separate from Ring-derived power and wins.
/// </summary>
public class ManualPowerTypeTests
{
    private static readonly Guid HouseholdA = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid HouseholdB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-23T12:00:00Z");

    private static Guid Seed(WatchdogDbContext db, Guid household, PowerType ring, PowerType? manual = null)
    {
        var id = Guid.NewGuid();
        db.Households.Add(new Household { Id = household, CreatedAt = T0 });
        db.Devices.Add(new Device
        {
            Id = id, HouseholdId = household, RingDeviceId = "ring-1",
            Name = "Indoor cam", PowerType = ring, ManualPowerType = manual,
            LastOnlineState = true, LastSeenAt = T0,
        });
        db.HealthSamples.Add(new HealthSample
        {
            Id = Guid.NewGuid(), DeviceId = id, SampledAt = T0,
            OnlineState = true, BatteryPercent = 10, Source = HealthSampleSource.Poll,
        });
        db.SaveChanges();
        return id;
    }

    [Fact]
    public async Task Manual_wired_wins_over_unknown_ring_and_suppresses_low_battery()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var id = Seed(db, HouseholdA, PowerType.Unknown);
        var queries = new EfDashboardQueries(db);

        Assert.True(await queries.SetManualPowerTypeAsync(HouseholdA, id, PowerType.LinePowered));
        var view = Assert.Single(await queries.GetDevicesAsync(HouseholdA));
        Assert.Equal(PowerType.LinePowered, view.PowerType);
        Assert.Equal(PowerType.Unknown, view.RingPowerType);
        Assert.Equal(PowerType.LinePowered, view.ManualPowerType);
        Assert.DoesNotContain(view.Attention, a => a.Kind == "LowBattery");
    }

    [Fact]
    public async Task Auto_falls_back_to_ring_proven_then_unknown_and_is_household_scoped()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var id = Seed(db, HouseholdA, PowerType.Battery, PowerType.LinePowered);
        var queries = new EfDashboardQueries(db);

        Assert.False(await queries.SetManualPowerTypeAsync(HouseholdB, id, PowerType.Battery));
        Assert.True(await queries.SetManualPowerTypeAsync(HouseholdA, id, null));
        var view = Assert.Single(await queries.GetDevicesAsync(HouseholdA));
        Assert.Equal(PowerType.Battery, view.PowerType);
        Assert.Null(view.ManualPowerType);
        Assert.Contains(view.Attention, a => a.Kind == "LowBattery");
    }

    [Fact]
    public void Discovery_and_health_writes_to_ring_power_never_touch_manual()
    {
        // Discovery/health only assign Device.PowerType; manual is a separate
        // column, so effective power stays the owner's choice.
        var device = new Device
        {
            PowerType = PowerType.Unknown, ManualPowerType = PowerType.LinePowered,
        };
        device.PowerType = PowerType.Battery; // simulated discovery/health update
        Assert.Equal(PowerType.LinePowered, device.EffectivePowerType);
        device.ManualPowerType = PowerType.Battery;
        device.PowerType = PowerType.LinePowered;
        Assert.Equal(PowerType.Battery, device.EffectivePowerType);
    }

    [Fact]
    public void Wired_effective_power_never_classifies_low_battery()
    {
        var pref = new NotificationPreference { HouseholdId = HouseholdA, LowBatteryThreshold = 20 };
        var wired = new HealthReading(Guid.NewGuid(), true, 5, null, T0, PowerType.LinePowered);
        var battery = new HealthReading(Guid.NewGuid(), true, null, null, T0, PowerType.Battery);
        Assert.False(HealthGuardian.Classify(wired, pref).LowBattery);
        // Battery with no reported %: never invented.
        Assert.False(HealthGuardian.Classify(battery, pref).LowBattery);
    }
}
