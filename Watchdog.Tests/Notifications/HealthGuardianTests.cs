using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;

namespace Watchdog.Tests.Notifications;

/// <summary>Pure classification + honesty tests for the Health Guardian.</summary>
public class HealthGuardianTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-12-20T12:00:00Z");

    private static NotificationPreference Pref(
        bool offline = true, int? battery = 20, bool signal = false) => new()
    {
        HouseholdId = Guid.NewGuid(),
        DeviceOfflineAlertsEnabled = offline,
        LowBatteryThreshold = battery,
        PoorSignalAlertsEnabled = signal,
    };

    [Fact]
    public void Offline_tracked_regardless_of_alert_toggle()
    {
        var reading = new HealthReading(Guid.NewGuid(), Online: false, null, null, At);
        Assert.True(HealthGuardian.Classify(reading, Pref(offline: true)).Offline);
        // Toggle suppresses delivery, never dashboard visibility.
        Assert.True(HealthGuardian.Classify(reading, Pref(offline: false)).Offline);
    }

    [Fact]
    public void Low_battery_only_with_a_real_reading_at_or_below_threshold()
    {
        var pref = Pref(battery: 20);
        Assert.True(HealthGuardian.Classify(new(Guid.NewGuid(), true, 20, null, At), pref).LowBattery); // boundary
        Assert.True(HealthGuardian.Classify(new(Guid.NewGuid(), true, 5, null, At), pref).LowBattery);
        Assert.False(HealthGuardian.Classify(new(Guid.NewGuid(), true, 21, null, At), pref).LowBattery);
    }

    [Fact]
    public void Line_powered_or_missing_battery_never_low()
    {
        var pref = Pref(battery: 20);
        // Null battery (line-powered / sentinel already normalized) -> never low.
        Assert.False(HealthGuardian.Classify(new(Guid.NewGuid(), true, null, null, At), pref).LowBattery);
    }

    [Fact]
    public void Battery_threshold_null_still_tracks_at_default_20()
    {
        var pref = Pref(battery: null);
        Assert.True(HealthGuardian.Classify(new(Guid.NewGuid(), true, 1, null, At), pref).LowBattery);
        Assert.False(HealthGuardian.Classify(new(Guid.NewGuid(), true, 21, null, At), pref).LowBattery);
    }

    [Fact]
    public void Poor_signal_tracked_regardless_of_alert_toggle_when_value_present()
    {
        var on = Pref(signal: true);
        Assert.True(HealthGuardian.Classify(new(Guid.NewGuid(), true, null, "poor", At), on).PoorSignal);
        Assert.True(HealthGuardian.Classify(new(Guid.NewGuid(), true, null, "weak", At), on).PoorSignal);
        Assert.False(HealthGuardian.Classify(new(Guid.NewGuid(), true, null, "good", At), on).PoorSignal);
        // Missing signal -> never poor, even when enabled.
        Assert.False(HealthGuardian.Classify(new(Guid.NewGuid(), true, null, null, At), on).PoorSignal);
        // Disabled alerts still track for the dashboard badge (Dec 21 regression).
        Assert.True(HealthGuardian.Classify(new(Guid.NewGuid(), true, null, "poor", At), Pref(signal: false)).PoorSignal);
    }
}
