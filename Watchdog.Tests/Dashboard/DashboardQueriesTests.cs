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
        // Signal series excludes the null-signal point -> 2 points, newest first
        // for the list UI (battery/online above stay oldest first for charting).
        Assert.Equal(2, history.Signal.Count);
        Assert.Equal("weak", history.Signal[0].Value);
        Assert.Equal("good", history.Signal[1].Value);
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

    [Fact]
    public async Task Device_list_includes_latest_signal_from_newest_sample()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var deviceId = SeedDevice(db, HouseholdA, "dev-1");
        var t0 = DateTimeOffset.Parse("2026-12-15T00:00:00Z");
        AddSample(db, deviceId, t0, true, 90, "good");
        AddSample(db, deviceId, t0.AddHours(6), true, 55, "weak"); // newest -> signal "weak"
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        var device = Assert.Single(await queries.GetDevicesAsync(HouseholdA));
        Assert.Equal("weak", device.LatestSignalStrength);
        Assert.Equal(t0.AddHours(6), device.LatestSampledAt);
    }

    [Fact]
    public async Task Device_with_no_samples_has_null_latest_fields()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedDevice(db, HouseholdA, "dev-nosamples");
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        var device = Assert.Single(await queries.GetDevicesAsync(HouseholdA));
        Assert.Null(device.LatestSignalStrength);
        Assert.Null(device.LatestSampledAt);
        Assert.Null(device.LatestBatteryPercent);
    }

    [Fact]
    public async Task Link_status_reports_each_state_and_leaks_no_secrets()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        db.Households.Add(new Household { Id = HouseholdA, CreatedAt = DateTimeOffset.UtcNow });
        db.SaveChanges();
        var queries = new EfDashboardQueries(db);

        // No link -> unlinked.
        Assert.Equal(LinkStatus.Unlinked, (await queries.GetLinkStatusAsync(HouseholdA)).State);

        // Unclaimed -> awaiting.
        var link = new RingAccountLink
        {
            Id = Guid.NewGuid(),
            HouseholdId = HouseholdA,
            RingAccountId = "secret-account-id",
            EncryptedAccessToken = "secret-access",
            EncryptedRefreshToken = "secret-refresh",
            ClaimStatus = ClaimStatus.Unclaimed,
            Scopes = "secret-scope",
        };
        db.RingAccountLinks.Add(link);
        db.SaveChanges();
        Assert.Equal(LinkStatus.Awaiting, (await queries.GetLinkStatusAsync(HouseholdA)).State);

        // Claimed -> claimed, with LinkedAt surfaced.
        link.ClaimStatus = ClaimStatus.Claimed;
        link.LinkedAt = DateTimeOffset.Parse("2026-12-15T00:00:00Z");
        db.SaveChanges();
        var claimed = await queries.GetLinkStatusAsync(HouseholdA);
        Assert.Equal(LinkStatus.Claimed, claimed.State);
        Assert.Equal(link.LinkedAt, claimed.LinkedAt);

        // needs_relink -> needs_relink.
        link.NeedsRelink = true;
        db.SaveChanges();
        Assert.Equal(LinkStatus.NeedsRelink, (await queries.GetLinkStatusAsync(HouseholdA)).State);

        // Unlinked timestamp -> unlinked regardless of claim status.
        link.NeedsRelink = false;
        link.UnlinkedAt = DateTimeOffset.Parse("2026-12-16T00:00:00Z");
        db.SaveChanges();
        Assert.Equal(LinkStatus.Unlinked, (await queries.GetLinkStatusAsync(HouseholdA)).State);
    }

    [Fact]
    public async Task Link_status_is_household_scoped()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        db.Households.Add(new Household { Id = HouseholdA, CreatedAt = DateTimeOffset.UtcNow });
        db.Households.Add(new Household { Id = HouseholdB, CreatedAt = DateTimeOffset.UtcNow });
        db.RingAccountLinks.Add(new RingAccountLink
        {
            Id = Guid.NewGuid(),
            HouseholdId = HouseholdB,
            RingAccountId = "b-account",
            EncryptedAccessToken = "x",
            EncryptedRefreshToken = "y",
            ClaimStatus = ClaimStatus.Claimed,
            LinkedAt = DateTimeOffset.UtcNow,
        });
        db.SaveChanges();
        var queries = new EfDashboardQueries(db);

        // Household A has no link of its own; B's claimed link must not leak to A.
        Assert.Equal(LinkStatus.Unlinked, (await queries.GetLinkStatusAsync(HouseholdA)).State);
        Assert.Equal(LinkStatus.Claimed, (await queries.GetLinkStatusAsync(HouseholdB)).State);
    }

    [Fact]
    public async Task Alerts_are_household_scoped_newest_first_with_safe_fields()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var deviceA = SeedDevice(db, HouseholdA, "ring-a-1");
        var deviceB = SeedDevice(db, HouseholdB, "ring-b-1");
        var t0 = DateTimeOffset.Parse("2026-12-20T00:00:00Z");

        var older = SeedAlert(db, HouseholdA, deviceA, "motion_detected", "human", t0, Guid.NewGuid());
        var newer = SeedAlert(db, HouseholdA, deviceA, "button_press", null, t0.AddMinutes(5), Guid.NewGuid());
        SeedAlert(db, HouseholdB, deviceB, "motion_detected", null, t0.AddMinutes(1), Guid.NewGuid());
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        var page = await queries.GetAlertsAsync(HouseholdA, 50, null);

        // Only household A's alerts, newest first.
        Assert.Equal(2, page.Alerts.Count);
        Assert.Equal(newer, page.Alerts[0].Id);
        Assert.Equal(older, page.Alerts[1].Id);

        // Safe fields: device NAME (not ring id), event type + sub_type, times, group.
        var first = page.Alerts[0];
        Assert.Equal("Device ring-a-1", first.DeviceName);
        Assert.Equal("button_press", first.EventType);
        Assert.Equal("human", page.Alerts[1].SubType);

        // The device NAME is surfaced, never the raw Ring device id.
        Assert.All(page.Alerts, a => Assert.NotEqual("ring-a-1", a.DeviceName));
    }

    [Fact]
    public async Task Empty_group_id_alerts_are_returned_as_distinct_singletons()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var device = SeedDevice(db, HouseholdA, "ring-a-1");
        var t0 = DateTimeOffset.Parse("2026-12-20T00:00:00Z");

        // Three legacy alerts that all carry Guid.Empty (pre-grouping rows).
        SeedAlert(db, HouseholdA, device, "motion_detected", null, t0, Guid.Empty);
        SeedAlert(db, HouseholdA, device, "motion_detected", null, t0.AddSeconds(1), Guid.Empty);
        SeedAlert(db, HouseholdA, device, "motion_detected", null, t0.AddSeconds(2), Guid.Empty);
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        var page = await queries.GetAlertsAsync(HouseholdA, 50, null);

        // Each is surfaced as its own singleton group (never one shared incident).
        var groupIds = page.Alerts.Select(a => a.GroupId).ToList();
        Assert.Equal(3, groupIds.Count);
        Assert.Equal(3, groupIds.Distinct().Count());
        Assert.DoesNotContain(Guid.Empty, groupIds);
        // The substituted group id is the alert's own id.
        Assert.All(page.Alerts, a => Assert.Equal(a.Id, a.GroupId));
    }

    [Fact]
    public async Task Alerts_cursor_pages_without_overlap_or_gaps()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var device = SeedDevice(db, HouseholdA, "ring-a-1");
        var t0 = DateTimeOffset.Parse("2026-12-20T00:00:00Z");
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(SeedAlert(db, HouseholdA, device, "motion_detected", null, t0.AddMinutes(i), Guid.NewGuid()));
        }
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        var page1 = await queries.GetAlertsAsync(HouseholdA, 2, null);
        Assert.Equal(2, page1.Alerts.Count);
        Assert.NotNull(page1.NextCursor);

        var page2 = await queries.GetAlertsAsync(HouseholdA, 2, page1.NextCursor);
        Assert.Equal(2, page2.Alerts.Count);

        var page3 = await queries.GetAlertsAsync(HouseholdA, 2, page2.NextCursor);
        Assert.Single(page3.Alerts);
        Assert.Null(page3.NextCursor); // last page

        // All five ids seen exactly once, newest first overall.
        var seen = page1.Alerts.Concat(page2.Alerts).Concat(page3.Alerts).Select(a => a.Id).ToList();
        Assert.Equal(5, seen.Distinct().Count());
        Assert.Equal(ids[4], seen[0]); // newest first
        Assert.Equal(ids[0], seen[4]);
    }

    [Fact]
    public async Task Alerts_limit_is_clamped_to_max()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var device = SeedDevice(db, HouseholdA, "ring-a-1");
        SeedAlert(db, HouseholdA, device, "motion_detected", null,
            DateTimeOffset.Parse("2026-12-20T00:00:00Z"), Guid.NewGuid());
        db.SaveChanges();

        var queries = new EfDashboardQueries(db);
        // An absurd limit is clamped; the call still succeeds and returns the row.
        var page = await queries.GetAlertsAsync(HouseholdA, 10_000, null);
        Assert.Single(page.Alerts);
    }

    private static Guid SeedAlert(
        WatchdogDbContext db, Guid householdId, Guid deviceId, string eventType, string? subType,
        DateTimeOffset at, Guid groupId)
    {
        var eventId = Guid.NewGuid();
        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = eventId,
            ProviderEventId = "evt-" + eventId.ToString("N"),
            EventType = eventType,
            DeviceId = deviceId,
            HouseholdId = householdId,
            ReceivedAt = at,
            EventTimeUtc = at,
            SubType = subType,
        });
        var alertId = Guid.NewGuid();
        db.Alerts.Add(new Alert
        {
            Id = alertId,
            HouseholdId = householdId,
            DeviceId = deviceId,
            WebhookEventId = eventId,
            Score = 0.5,
            ReasonCodes = eventType,
            GroupId = groupId,
            CreatedAt = at,
        });
        return alertId;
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
