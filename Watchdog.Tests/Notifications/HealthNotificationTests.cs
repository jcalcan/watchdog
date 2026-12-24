using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Notifications;

/// <summary>
/// End-to-end Health Guardian behavior on SQLite: transition detection, one
/// notification per transition (no spam), reminders, quiet hours, mute, missing
/// data honesty, idempotency, and household isolation.
/// </summary>
public class HealthNotificationTests
{
    private static readonly Guid HouseholdA = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid HouseholdB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-20T12:00:00Z");

    private static HealthTransitionDetector Detector(WatchdogDbContext db) =>
        new(new EfNotificationStore(db), NullLogger<HealthTransitionDetector>.Instance);

    private static HealthNotificationDispatcher Dispatcher(
        WatchdogDbContext db, FakeClock clock, CapturingEmailSender email) =>
        new(new EfNotificationStore(db), email, clock,
            new NotificationDispatcherOptions { DashboardUrl = "https://watchdog.example/app" },
            NullLogger<HealthNotificationDispatcher>.Instance);

    [Fact]
    public async Task Offline_then_recovery_sends_two_notifications_once_each()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.SaveChanges();

        var detector = Detector(db);
        // Online (baseline, no condition) -> offline -> offline again (dupe) -> online.
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(1)));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(2))); // dupe, no new
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0.AddMinutes(3)));

        clock.Advance(TimeSpan.FromMinutes(5));
        await Dispatcher(db, clock, email).RunOnceAsync();

        // Exactly one "went offline" and one "back online" email.
        Assert.Equal(2, email.Incidents.Count);
        Assert.Contains(email.Incidents, i => i.Subject.Contains("went offline"));
        Assert.Contains(email.Incidents, i => i.Subject.Contains("back online"));
    }

    [Fact]
    public async Task Back_online_message_states_how_long_it_was_offline()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Front Door");
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(1)));
        // Duplicate offline polls/webhooks while down: no extra notifications.
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddHours(1)));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0.AddMinutes(1).AddHours(2).AddMinutes(14)));
        // Duplicate online reading: no second back-online.
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0.AddHours(3)));

        clock.Advance(TimeSpan.FromHours(4));
        await Dispatcher(db, clock, email).RunOnceAsync();

        Assert.Equal(2, email.Incidents.Count);
        var back = email.Incidents.Single(i => i.Subject.Contains("back online"));
        Assert.Contains("Front Door is back online after 2 hours 14 minutes offline", back.Subject);
        Assert.Contains("Offline for: 2 hours 14 minutes", back.Body);
    }

    [Fact]
    public async Task Flapping_device_sends_one_pair_not_a_stream()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Indoor Cam");
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0));
        // First cycle notifies; rapid bounces inside the flap window do not.
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(1)));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0.AddMinutes(3)));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(4)));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0.AddMinutes(5)));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(6)));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0.AddMinutes(7)));

        clock.Advance(TimeSpan.FromMinutes(30));
        await Dispatcher(db, clock, email).RunOnceAsync();
        Assert.Equal(2, email.Incidents.Count);

        // Stable online past the flap window: the next outage notifies again.
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(20)));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0.AddMinutes(35)));
        clock.Advance(TimeSpan.FromMinutes(30));
        await Dispatcher(db, clock, email).RunOnceAsync();
        Assert.Equal(4, email.Incidents.Count);
        Assert.Contains(email.Incidents, i => i.Subject.Contains("back online after 15 minutes offline"));
    }

    [Fact]
    public async Task Low_battery_crossing_and_recovery()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.NotificationPreferences.Add(new NotificationPreference
        {
            HouseholdId = HouseholdA, LowBatteryThreshold = 20, UpdatedAt = T0,
        });
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, 50, null, T0));             // healthy
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, 15, null, T0.AddMinutes(1))); // crosses low
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, 10, null, T0.AddMinutes(2))); // still low, no new
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, 80, null, T0.AddMinutes(3))); // charged/recovered

        clock.Advance(TimeSpan.FromMinutes(5));
        await Dispatcher(db, clock, email).RunOnceAsync();

        Assert.Equal(2, email.Incidents.Count);
        Assert.Contains(email.Incidents, i => i.Subject.Contains("battery is low"));
        Assert.Contains(email.Incidents, i => i.Subject.Contains("battery recovered"));
    }

    [Fact]
    public async Task Poor_signal_detected_when_enabled()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.NotificationPreferences.Add(new NotificationPreference
        {
            HouseholdId = HouseholdA, PoorSignalAlertsEnabled = true, UpdatedAt = T0,
        });
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, "good", T0));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, "poor", T0.AddMinutes(1)));

        clock.Advance(TimeSpan.FromMinutes(5));
        await Dispatcher(db, clock, email).RunOnceAsync();

        Assert.Single(email.Incidents);
        Assert.Contains("signal is poor", email.Incidents[0].Subject);
    }

    [Fact]
    public async Task Missing_battery_does_not_clear_or_create_a_battery_condition()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.NotificationPreferences.Add(new NotificationPreference
        {
            HouseholdId = HouseholdA, LowBatteryThreshold = 20, UpdatedAt = T0,
        });
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, 10, null, T0)); // low battery active
        // A webhook-style reading with NO battery must not falsely "recover" it.
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0.AddMinutes(1)));

        clock.Advance(TimeSpan.FromMinutes(5));
        await Dispatcher(db, clock, email).RunOnceAsync();

        // Only the low-battery email; no false recovery.
        Assert.Single(email.Incidents);
        Assert.Contains("battery is low", email.Incidents[0].Subject);
        await using var reread = NewContext(connection);
        var cond = reread.DeviceHealthConditions.Single(c => c.Kind == HealthConditionKind.LowBattery);
        Assert.True(cond.Active); // still active, not cleared by the null reading
    }

    [Fact]
    public async Task Quiet_hours_suppresses_with_reason()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.NotificationPreferences.Add(new NotificationPreference
        {
            HouseholdId = HouseholdA, DeviceOfflineAlertsEnabled = true,
            QuietHoursStart = new TimeOnly(22, 0), QuietHoursEnd = new TimeOnly(7, 0),
            QuietHoursTimeZone = "UTC", UpdatedAt = T0,
        });
        db.SaveChanges();

        var detector = Detector(db);
        var at = DateTimeOffset.Parse("2026-12-20T23:00:00Z"); // inside quiet hours
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, at.AddMinutes(-1)));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, at));

        clock.Advance(TimeSpan.FromDays(1));
        await Dispatcher(db, clock, email).RunOnceAsync();

        Assert.Empty(email.Incidents);
        await using var reread = NewContext(connection);
        var n = reread.HealthNotifications.Single(x => x.Transition == HealthTransition.WentOffline);
        Assert.Equal(HealthNotificationStatus.Suppressed, n.Status);
        Assert.Equal(SuppressionReason.QuietHours, n.SuppressedReason);
    }

    [Fact]
    public async Task Muted_device_suppresses_with_reason()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.DeviceMutes.Add(new DeviceMute { Id = Guid.NewGuid(), HouseholdId = HouseholdA, DeviceId = device, CreatedAt = T0 });
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(1)));

        clock.Advance(TimeSpan.FromMinutes(5));
        await Dispatcher(db, clock, email).RunOnceAsync();

        Assert.Empty(email.Incidents);
        await using var reread = NewContext(connection);
        Assert.Equal(SuppressionReason.DeviceMuted,
            reread.HealthNotifications.Single().SuppressedReason);
    }

    [Fact]
    public async Task Reminder_fires_only_after_the_configured_interval()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.NotificationPreferences.Add(new NotificationPreference
        {
            HouseholdId = HouseholdA, DeviceOfflineAlertsEnabled = true,
            ReminderIntervalMinutes = 60, UpdatedAt = T0,
        });
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(1)));

        // Initial offline email.
        clock.Advance(TimeSpan.FromMinutes(2));
        await Dispatcher(db, clock, email).RunOnceAsync();
        Assert.Single(email.Incidents);

        // 30 min later: still inside the interval -> no reminder.
        clock.Advance(TimeSpan.FromMinutes(30));
        await Dispatcher(db, clock, email).RunOnceAsync();
        Assert.Single(email.Incidents);

        // Past the 60 min interval (from the initial notify) -> one reminder.
        clock.Advance(TimeSpan.FromMinutes(31));
        await Dispatcher(db, clock, email).RunOnceAsync();
        Assert.Equal(2, email.Incidents.Count);
        Assert.Contains(email.Incidents, i => i.Subject.Contains("still needs attention"));
    }

    [Fact]
    public async Task No_reminder_when_interval_is_not_configured()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(1)));

        clock.Advance(TimeSpan.FromHours(6));
        await Dispatcher(db, clock, email).RunOnceAsync();
        await Dispatcher(db, clock, email).RunOnceAsync();
        Assert.Single(email.Incidents); // the initial only; no reminders
    }

    [Fact]
    public async Task Duplicate_apply_is_idempotent_no_second_notification()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0));
        var offlineAt = T0.AddMinutes(1);
        // The SAME offline transition applied twice (duplicate webhook/poll).
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, offlineAt));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, offlineAt));

        await using var reread = NewContext(connection);
        Assert.Equal(1, reread.HealthNotifications.Count(n => n.Transition == HealthTransition.WentOffline));
    }

    [Fact]
    public async Task Household_isolation_each_owner_gets_only_its_own()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        SeedHouseholdWithOwner(db, HouseholdB, "owner-b@example.com");
        var devA = SeedDevice(db, HouseholdA, "A cam");
        var devB = SeedDevice(db, HouseholdB, "B cam");
        db.SaveChanges();

        var detector = Detector(db);
        await detector.ApplyAsync(HouseholdA, new HealthReading(devA, true, null, null, T0));
        await detector.ApplyAsync(HouseholdA, new HealthReading(devA, false, null, null, T0.AddMinutes(1)));
        await detector.ApplyAsync(HouseholdB, new HealthReading(devB, true, null, null, T0));
        await detector.ApplyAsync(HouseholdB, new HealthReading(devB, false, null, null, T0.AddMinutes(1)));

        clock.Advance(TimeSpan.FromMinutes(5));
        await Dispatcher(db, clock, email).RunOnceAsync();

        var a = email.Incidents.Single(i => i.Email == "owner-a@example.com");
        var b = email.Incidents.Single(i => i.Email == "owner-b@example.com");
        Assert.Contains("A cam", a.Body);
        Assert.DoesNotContain("B cam", a.Body);
        Assert.Contains("B cam", b.Body);
        Assert.DoesNotContain("A cam", b.Body);
    }

    // --- seeding helpers ------------------------------------------------------

    private static void SeedHouseholdWithOwner(WatchdogDbContext db, Guid householdId, string email)
    {
        db.Households.Add(new Household { Id = householdId, CreatedAt = T0 });
        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, Email = email, CreatedAt = T0 });
        db.HouseholdMembers.Add(new HouseholdMember
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, UserId = userId,
            Role = HouseholdRole.Owner, CreatedAt = T0,
        });
    }

    private static Guid SeedDevice(WatchdogDbContext db, Guid householdId, string name)
    {
        var id = Guid.NewGuid();
        db.Devices.Add(new Device
        {
            Id = id, HouseholdId = householdId, RingDeviceId = "ring-" + id.ToString("N"),
            Name = name, PowerType = PowerType.Battery,
        });
        return id;
    }

    private static WatchdogDbContext NewContext(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<WatchdogDbContext>().UseSqlite(connection).Options;
        return new WatchdogDbContext(options);
    }
}
