using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchdog.Core.Domain;
using Watchdog.Core.Health;
using Watchdog.Core.Linking;
using Watchdog.Core.Ring;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Health;

/// <summary>
/// Hh1 health-polling tests: battery mapping, 255 sentinel + absent battery ->
/// null, never-reported epoch -> null event time, offline capture, and skipping
/// removed devices and needs_relink links.
/// </summary>
public class HealthPollingServiceTests
{
    private static readonly Guid HouseholdId = Guid.Parse("00000000-0000-0000-0000-000000000055");

    [Fact]
    public async Task Battery_device_sample_records_percentage_and_signal()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-batt", "Doorbell", "doorbell", PowerType.Battery) };
        ring.HealthByDevice["dev-batt"] = new RingDeviceHealthDto(true, 64, "good", clock.UtcNow);
        var (poller, _) = await SetupAsync(db, clock, ring);

        var written = await poller.RunPollCycleAsync();
        Assert.Equal(1, written);

        var sample = db.HealthSamples.Single();
        Assert.True(sample.OnlineState);
        Assert.Equal(64, sample.BatteryPercent);
        Assert.Equal("good", sample.SignalStrength);
        Assert.Equal(clock.UtcNow, sample.EventTimeUtc);
        Assert.Equal(HealthSampleSource.Poll, sample.Source);
    }

    [Fact]
    public async Task Line_powered_255_sentinel_becomes_null_battery()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-line", "AQ Monitor", "sensor", PowerType.LinePowered) };
        // The live client normalizes 255 -> null; the DTO here already carries null
        // to represent that normalized sentinel.
        ring.HealthByDevice["dev-line"] = new RingDeviceHealthDto(true, null, "good", clock.UtcNow);
        var (poller, _) = await SetupAsync(db, clock, ring);

        await poller.RunPollCycleAsync();
        Assert.Null(db.HealthSamples.Single().BatteryPercent);
    }

    [Fact]
    public async Task Poll_corrects_stale_line_powered_label_when_battery_reported()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-23T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        // Stale row: doorbell mislabeled line-powered before sharing.
        ring.Devices = new() { new("dev-door", "Front Door", "doorbell", PowerType.LinePowered) };
        ring.HealthByDevice["dev-door"] = new RingDeviceHealthDto(
            true, 91, "-32 dBm", clock.UtcNow, PowerType.Battery);
        var (poller, _) = await SetupAsync(db, clock, ring);

        await poller.RunPollCycleAsync();

        Assert.Equal(PowerType.Battery, db.Devices.Single().PowerType);
        Assert.Equal(91, db.HealthSamples.Single().BatteryPercent);
        Assert.Equal("-32 dBm", db.HealthSamples.Single().SignalStrength);
    }

    [Fact]
    public async Task Absent_battery_is_null()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-nobatt", "Cam", "camera", PowerType.Unknown) };
        ring.HealthByDevice["dev-nobatt"] = new RingDeviceHealthDto(true, null, null, clock.UtcNow);
        var (poller, _) = await SetupAsync(db, clock, ring);

        await poller.RunPollCycleAsync();
        var sample = db.HealthSamples.Single();
        Assert.Null(sample.BatteryPercent);
        Assert.Null(sample.SignalStrength);
    }

    [Fact]
    public async Task Never_reported_epoch_is_null_event_time()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-new", "New Cam", "camera", PowerType.Battery) };
        // The live client maps a 1970 epoch reported_at to null; DTO carries null.
        ring.HealthByDevice["dev-new"] = new RingDeviceHealthDto(false, 50, "good", ReportedAt: null);
        var (poller, _) = await SetupAsync(db, clock, ring);

        await poller.RunPollCycleAsync();
        var sample = db.HealthSamples.Single();
        Assert.Null(sample.EventTimeUtc);   // never-reported -> no real event time
        Assert.Equal(clock.UtcNow, sample.SampledAt); // but we still stamp when WE polled
    }

    [Fact]
    public async Task Offline_device_is_captured()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-off", "Garage", "camera", PowerType.Battery) };
        ring.HealthByDevice["dev-off"] = new RingDeviceHealthDto(false, 20, "weak", clock.UtcNow);
        var (poller, _) = await SetupAsync(db, clock, ring);

        await poller.RunPollCycleAsync();
        Assert.False(db.HealthSamples.Single().OnlineState);
    }

    [Fact]
    public async Task Removed_device_is_skipped()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new()
        {
            new("dev-live", "Live", "camera", PowerType.Battery),
            new("dev-gone", "Gone", "camera", PowerType.Battery),
        };
        var (poller, householdId) = await SetupAsync(db, clock, ring);

        // Mark dev-gone removed.
        var gone = db.Devices.Single(d => d.RingDeviceId == "dev-gone");
        gone.RemovedAt = clock.UtcNow;
        db.SaveChanges();

        var written = await poller.RunPollCycleAsync();
        Assert.Equal(1, written); // only the live device was polled
        Assert.DoesNotContain(db.HealthSamples.ToList(), s => s.DeviceId == gone.Id);
    }

    [Fact]
    public async Task Needs_relink_link_is_skipped()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-x", "X", "camera", PowerType.Battery) };
        var (poller, _) = await SetupAsync(db, clock, ring);

        var link = db.RingAccountLinks.Single();
        link.NeedsRelink = true;
        db.SaveChanges();

        var written = await poller.RunPollCycleAsync();
        Assert.Equal(0, written); // needs_relink link is not polled
        Assert.Empty(db.HealthSamples.ToList());
    }

    [Fact]
    public async Task Unclaimed_link_is_skipped()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-x", "X", "camera", PowerType.Battery) };
        var (poller, _) = await SetupAsync(db, clock, ring);

        var link = db.RingAccountLinks.Single();
        link.ClaimStatus = ClaimStatus.Unclaimed;
        db.SaveChanges();

        Assert.Equal(0, await poller.RunPollCycleAsync());
    }

    [Fact]
    public async Task Immediate_household_poll_fills_new_device_and_repeat_is_idempotent()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-23T17:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-door", "Front Door", "doorbell", PowerType.Battery) };
        ring.HealthByDevice["dev-door"] = new RingDeviceHealthDto(true, 91, "good", clock.UtcNow);
        var (poller, householdId) = await SetupAsync(db, clock, ring);

        Assert.Equal(1, await poller.PollHouseholdAsync(householdId));
        Assert.Equal(0, await poller.PollHouseholdAsync(householdId));
        Assert.Single(db.HealthSamples.ToList());
        Assert.True(db.Devices.Single().LastOnlineState);
    }

    /// <summary>
    /// Builds the poller with a claimed link + discovered devices for a household.
    /// </summary>
    private static async Task<(HealthPollingService Poller, Guid HouseholdId)> SetupAsync(
        WatchdogDbContext db, FakeClock clock, FakeRingApiClient ring)
    {
        db.Households.Add(new Household { Id = HouseholdId, CreatedAt = clock.UtcNow });
        db.SaveChanges();

        var linkStore = new EfAccountLinkStore(db);
        var deviceStore = new EfDeviceStore(db);
        var healthStore = new EfHealthPollingStore(db);
        var protector = TestTokenProtector.Create();
        var options = Options.Create(new RingOAuthOptions
        {
            AppBaseUrl = "https://watchdog.example.test",
            ClientId = "test-client",
            HmacSigningKey = "test-hmac-key",
        });
        var linking = new AccountLinkingService(
            linkStore, ring, protector, clock, options, NullLogger<AccountLinkingService>.Instance);

        // Claim a link, then discover devices.
        await linking.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();
        link.ClaimStatus = ClaimStatus.Claimed;
        link.HouseholdId = HouseholdId;
        db.SaveChanges();

        var discovery = new Watchdog.Core.Discovery.DeviceDiscoveryService(
            deviceStore, linkStore, linking, ring, clock,
            NullLogger<Watchdog.Core.Discovery.DeviceDiscoveryService>.Instance);
        await discovery.DiscoverAsync(HouseholdId);

        var detector = new Watchdog.Core.Notifications.HealthTransitionDetector(
            new EfNotificationStore(db),
            NullLogger<Watchdog.Core.Notifications.HealthTransitionDetector>.Instance);
        var poller = new HealthPollingService(
            healthStore, linking, ring, clock, detector, NullLogger<HealthPollingService>.Instance);
        return (poller, HouseholdId);
    }
}
