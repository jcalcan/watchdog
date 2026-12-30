using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Notifications;

/// <summary>
/// Dispatcher behavior on SQLite: the 60s collection delay, one email per group,
/// quiet-hours + mute + filter suppression (with recorded reason), duplicate /
/// retry idempotency, transient-failure retry, and household isolation.
/// </summary>
public class IncidentNotificationDispatcherTests
{
    private static readonly Guid HouseholdA = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid HouseholdB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-20T12:00:00Z");

    private static IncidentNotificationDispatcher Build(
        WatchdogDbContext db, FakeClock clock, CapturingEmailSender email) =>
        new(new EfNotificationStore(db), email, clock,
            new NotificationDispatcherOptions { DashboardUrl = "https://watchdog.example/app" },
            NullLogger<IncidentNotificationDispatcher>.Instance);

    [Fact]
    public async Task Does_not_send_before_the_60s_window_then_sends_one_email_for_the_group()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();

        var householdA = SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, householdA, "Backdoor");
        var groupId = Guid.NewGuid();
        // Two events in one group (cross-device not required for this test).
        SeedAlert(db, householdA, device, groupId, "motion_detected", null, T0);
        SeedAlert(db, householdA, device, groupId, "motion_detected", "human", T0.AddSeconds(20));
        SeedNotification(db, householdA, groupId, T0);
        db.SaveChanges();

        var dispatcher = Build(db, clock, email);

        // 59s in: window not elapsed -> nothing sent.
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(0, await dispatcher.RunOnceAsync());
        Assert.Empty(email.Incidents);

        // 61s in: window elapsed -> exactly ONE summary email for the group.
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, await dispatcher.RunOnceAsync());
        var sent = Assert.Single(email.Incidents);
        Assert.Equal("owner-a@example.com", sent.Email);
        Assert.Contains("Backdoor", sent.Body);
        Assert.Contains("watchdog.example/app", sent.Body);

        // A second run sends nothing more (now Sent).
        Assert.Equal(0, await dispatcher.RunOnceAsync());
        Assert.Single(email.Incidents);

        await using var reread = NewContext(connection);
        var row = reread.IncidentNotifications.Single(n => n.GroupId == groupId);
        Assert.Equal(IncidentNotificationStatus.Sent, row.Status);
    }

    [Fact]
    public async Task Quiet_hours_boundary_suppresses_inside_and_sends_outside()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        var household = SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, household, "Backdoor");

        // Quiet hours 22:00–07:00 UTC (wrap-around). First event at 23:00 UTC is inside.
        db.NotificationPreferences.Add(new NotificationPreference
        {
            HouseholdId = household,
            EmailAlertsEnabled = true,
            QuietHoursStart = new TimeOnly(22, 0),
            QuietHoursEnd = new TimeOnly(7, 0),
            QuietHoursTimeZone = "UTC",
            UpdatedAt = T0,
        });

        var insideGroup = Guid.NewGuid();
        var insideAt = DateTimeOffset.Parse("2026-12-20T23:00:00Z");
        SeedAlert(db, household, device, insideGroup, "motion_detected", null, insideAt);
        SeedNotification(db, household, insideGroup, insideAt);

        var outsideGroup = Guid.NewGuid();
        var outsideAt = DateTimeOffset.Parse("2026-12-20T12:00:00Z"); // midday, outside quiet hours
        SeedAlert(db, household, device, outsideGroup, "motion_detected", null, outsideAt);
        SeedNotification(db, household, outsideGroup, outsideAt);
        db.SaveChanges();

        var dispatcher = Build(db, clock, email);
        clock.Advance(TimeSpan.FromDays(1)); // both windows long past
        await dispatcher.RunOnceAsync();

        // The midday incident sent; the 23:00 incident was suppressed for quiet hours.
        var sent = Assert.Single(email.Incidents);
        Assert.Contains("Backdoor", sent.Body);

        await using var reread = NewContext(connection);
        var inside = reread.IncidentNotifications.Single(n => n.GroupId == insideGroup);
        Assert.Equal(IncidentNotificationStatus.Suppressed, inside.Status);
        Assert.Equal(SuppressionReason.QuietHours, inside.SuppressedReason);
        var outside = reread.IncidentNotifications.Single(n => n.GroupId == outsideGroup);
        Assert.Equal(IncidentNotificationStatus.Sent, outside.Status);
    }

    [Fact]
    public async Task Muted_device_suppresses_with_recorded_reason()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        var household = SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, household, "Backdoor");
        var groupId = Guid.NewGuid();
        SeedAlert(db, household, device, groupId, "motion_detected", null, T0);
        SeedNotification(db, household, groupId, T0);
        db.DeviceMutes.Add(new DeviceMute
        {
            Id = Guid.NewGuid(), HouseholdId = household, DeviceId = device, CreatedAt = T0,
        });
        db.SaveChanges();

        var dispatcher = Build(db, clock, email);
        clock.Advance(TimeSpan.FromSeconds(61));
        await dispatcher.RunOnceAsync();

        Assert.Empty(email.Incidents);
        await using var reread = NewContext(connection);
        var row = reread.IncidentNotifications.Single(n => n.GroupId == groupId);
        Assert.Equal(IncidentNotificationStatus.Suppressed, row.Status);
        Assert.Equal(SuppressionReason.DeviceMuted, row.SuppressedReason);
    }

    [Fact]
    public async Task Email_disabled_suppresses()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        var household = SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, household, "Backdoor");
        var groupId = Guid.NewGuid();
        SeedAlert(db, household, device, groupId, "motion_detected", null, T0);
        SeedNotification(db, household, groupId, T0);
        db.NotificationPreferences.Add(new NotificationPreference
        {
            HouseholdId = household, EmailAlertsEnabled = false, UpdatedAt = T0,
        });
        db.SaveChanges();

        var dispatcher = Build(db, clock, email);
        clock.Advance(TimeSpan.FromSeconds(61));
        await dispatcher.RunOnceAsync();

        Assert.Empty(email.Incidents);
        await using var reread = NewContext(connection);
        Assert.Equal(SuppressionReason.EmailDisabled,
            reread.IncidentNotifications.Single().SuppressedReason);
    }

    [Fact]
    public async Task Transient_email_failure_retries_then_succeeds_without_duplicate()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender { FailIncidentSends = 1 }; // first send throws
        var household = SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var device = SeedDevice(db, household, "Backdoor");
        var groupId = Guid.NewGuid();
        SeedAlert(db, household, device, groupId, "motion_detected", null, T0);
        SeedNotification(db, household, groupId, T0);
        db.SaveChanges();

        var dispatcher = Build(db, clock, email);
        clock.Advance(TimeSpan.FromSeconds(61));

        // First run: send fails transiently; still pending, no email captured.
        await dispatcher.RunOnceAsync();
        Assert.Empty(email.Incidents);
        await using (var r1 = NewContext(connection))
        {
            var row = r1.IncidentNotifications.Single();
            Assert.Equal(IncidentNotificationStatus.Pending, row.Status);
            Assert.Equal(1, row.AttemptCount);
            Assert.NotNull(row.NextAttemptAt);
        }

        // Advance past the backoff; second run succeeds with exactly one email.
        clock.Advance(TimeSpan.FromMinutes(10));
        await dispatcher.RunOnceAsync();
        Assert.Single(email.Incidents);
        await using var reread = NewContext(connection);
        Assert.Equal(IncidentNotificationStatus.Sent, reread.IncidentNotifications.Single().Status);
    }

    [Fact]
    public async Task Household_isolation_each_household_gets_only_its_own_email()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();

        var hA = SeedHouseholdWithOwner(db, HouseholdA, "owner-a@example.com");
        var hB = SeedHouseholdWithOwner(db, HouseholdB, "owner-b@example.com");
        var devA = SeedDevice(db, hA, "A Backdoor");
        var devB = SeedDevice(db, hB, "B Backdoor");
        var gA = Guid.NewGuid();
        var gB = Guid.NewGuid();
        SeedAlert(db, hA, devA, gA, "motion_detected", null, T0);
        SeedNotification(db, hA, gA, T0);
        SeedAlert(db, hB, devB, gB, "motion_detected", null, T0);
        SeedNotification(db, hB, gB, T0);
        db.SaveChanges();

        var dispatcher = Build(db, clock, email);
        clock.Advance(TimeSpan.FromSeconds(61));
        await dispatcher.RunOnceAsync();

        Assert.Equal(2, email.Incidents.Count);
        var a = email.Incidents.Single(i => i.Email == "owner-a@example.com");
        var b = email.Incidents.Single(i => i.Email == "owner-b@example.com");
        Assert.Contains("A Backdoor", a.Body);
        Assert.DoesNotContain("B Backdoor", a.Body); // no cross-household leak
        Assert.Contains("B Backdoor", b.Body);
        Assert.DoesNotContain("A Backdoor", b.Body);
    }

    // --- seeding helpers ------------------------------------------------------

    private static Guid SeedHouseholdWithOwner(WatchdogDbContext db, Guid householdId, string email)
    {
        db.Households.Add(new Household { Id = householdId, CreatedAt = T0 });
        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, Email = email, CreatedAt = T0 });
        db.HouseholdMembers.Add(new HouseholdMember
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, UserId = userId,
            Role = HouseholdRole.Owner, CreatedAt = T0,
        });
        return householdId;
    }

    private static Guid SeedDevice(WatchdogDbContext db, Guid householdId, string name)
    {
        var id = Guid.NewGuid();
        db.Devices.Add(new Device
        {
            Id = id, HouseholdId = householdId, RingDeviceId = "ring-" + id.ToString("N"),
            Name = name, PowerType = PowerType.LinePowered,
        });
        return id;
    }

    private static void SeedAlert(
        WatchdogDbContext db, Guid householdId, Guid deviceId, Guid groupId,
        string eventType, string? subType, DateTimeOffset at)
    {
        var eventId = Guid.NewGuid();
        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = eventId, ProviderEventId = "evt-" + eventId.ToString("N"), EventType = eventType,
            DeviceId = deviceId, HouseholdId = householdId, ReceivedAt = at, EventTimeUtc = at, SubType = subType,
        });
        db.Alerts.Add(new Alert
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, DeviceId = deviceId, WebhookEventId = eventId,
            Score = 0.5, ReasonCodes = eventType, GroupId = groupId, CreatedAt = at,
        });
    }

    private static void SeedNotification(WatchdogDbContext db, Guid householdId, Guid groupId, DateTimeOffset firstAt)
    {
        db.IncidentNotifications.Add(new IncidentNotification
        {
            Id = Guid.NewGuid(), GroupId = groupId, HouseholdId = householdId,
            FirstEventAt = firstAt, Status = IncidentNotificationStatus.Pending, CreatedAt = firstAt,
        });
    }

    private static WatchdogDbContext NewContext(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<WatchdogDbContext>()
            .UseSqlite(connection).Options;
        return new WatchdogDbContext(options);
    }
}
