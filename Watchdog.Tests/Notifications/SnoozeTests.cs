using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Watchdog.Api.Auth;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Discovery;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Notifications;

/// <summary>
/// Snooze controls: household-wide and per-device windows suppress push/email
/// delivery with a recorded reason while alerts/health still record; expiry
/// auto-resumes; cancel resumes now; replacing never stacks; households are
/// isolated; the API validates bounds and requires session + CSRF.
/// </summary>
public class SnoozeTests
{
    private static readonly Guid HouseholdA = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid HouseholdB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-21T18:00:00Z");

    private static IncidentNotificationDispatcher IncidentDispatcher(
        WatchdogDbContext db, FakeClock clock, CapturingEmailSender email) =>
        new(new EfNotificationStore(db), email, clock,
            new NotificationDispatcherOptions { DashboardUrl = "https://watchdog.example/app" },
            NullLogger<IncidentNotificationDispatcher>.Instance);

    [Fact]
    public async Task Silence_all_suppresses_incident_with_reason_but_alert_records()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHousehold(db, HouseholdA, "a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        var groupId = Guid.NewGuid();
        SeedAlert(db, HouseholdA, device, groupId, T0);
        SeedNotification(db, HouseholdA, groupId, T0);
        db.SaveChanges();

        var store = new EfNotificationStore(db);
        Assert.True(await store.SetSnoozeAsync(Snooze(HouseholdA, null, T0.AddMinutes(-5), 30)));

        clock.Advance(TimeSpan.FromMinutes(2));
        await IncidentDispatcher(db, clock, email).RunOnceAsync();

        Assert.Empty(email.Incidents);
        await using var reread = NewContext(connection);
        var row = reread.IncidentNotifications.Single(n => n.GroupId == groupId);
        Assert.Equal(IncidentNotificationStatus.Suppressed, row.Status);
        Assert.Equal(SuppressionReason.SnoozedAll, row.SuppressedReason);
        Assert.Single(reread.Alerts); // alert still recorded
    }

    [Fact]
    public async Task Per_device_snooze_suppresses_only_that_device_in_mixed_incident()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHousehold(db, HouseholdA, "a@example.com");
        var backdoor = SeedDevice(db, HouseholdA, "Backdoor");
        var indoor = SeedDevice(db, HouseholdA, "Indoor cam");
        var groupId = Guid.NewGuid();
        SeedAlert(db, HouseholdA, backdoor, groupId, T0);
        SeedAlert(db, HouseholdA, indoor, groupId, T0.AddSeconds(10));
        SeedNotification(db, HouseholdA, groupId, T0);
        db.SaveChanges();

        var store = new EfNotificationStore(db);
        Assert.True(await store.SetSnoozeAsync(Snooze(HouseholdA, backdoor, T0.AddMinutes(-1), 60)));

        clock.Advance(TimeSpan.FromMinutes(2));
        await IncidentDispatcher(db, clock, email).RunOnceAsync();

        var sent = Assert.Single(email.Incidents);
        Assert.Contains("Indoor cam", sent.Body);
        Assert.DoesNotContain("Backdoor", sent.Body);
    }

    [Fact]
    public async Task Per_device_snooze_alone_suppresses_with_device_reason()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHousehold(db, HouseholdA, "a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        var groupId = Guid.NewGuid();
        SeedAlert(db, HouseholdA, device, groupId, T0);
        SeedNotification(db, HouseholdA, groupId, T0);
        db.SaveChanges();

        var store = new EfNotificationStore(db);
        await store.SetSnoozeAsync(Snooze(HouseholdA, device, T0.AddMinutes(-1), 30));
        clock.Advance(TimeSpan.FromMinutes(2));
        await IncidentDispatcher(db, clock, email).RunOnceAsync();

        Assert.Empty(email.Incidents);
        await using var reread = NewContext(connection);
        Assert.Equal(SuppressionReason.DeviceSnoozed,
            reread.IncidentNotifications.Single().SuppressedReason);
    }

    [Fact]
    public async Task Expiry_auto_resumes_and_cancel_resumes_now()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db, HouseholdA, "a@example.com");
        db.SaveChanges();
        var store = new EfNotificationStore(db);

        await store.SetSnoozeAsync(Snooze(HouseholdA, null, T0, 30));
        Assert.Single(await store.GetSnoozesActiveAtAsync(HouseholdA, T0.AddMinutes(29)));
        Assert.Empty(await store.GetSnoozesActiveAtAsync(HouseholdA, T0.AddMinutes(30))); // expired

        // New snooze, then cancel: inactive from cancel time, but an event during
        // the window still counts as snoozed at its own instant.
        await store.SetSnoozeAsync(Snooze(HouseholdA, null, T0.AddMinutes(40), 60));
        Assert.True(await store.CancelSnoozeAsync(HouseholdA, null, T0.AddMinutes(50)));
        Assert.Empty(await store.GetSnoozesActiveAtAsync(HouseholdA, T0.AddMinutes(51)));
        Assert.Single(await store.GetSnoozesActiveAtAsync(HouseholdA, T0.AddMinutes(45)));
        Assert.False(await store.CancelSnoozeAsync(HouseholdA, null, T0.AddMinutes(52)));
    }

    [Fact]
    public async Task Replacing_a_snooze_never_stacks_and_households_are_isolated()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db, HouseholdA, "a@example.com");
        SeedHousehold(db, HouseholdB, "b@example.com");
        var deviceB = SeedDevice(db, HouseholdB, "Other");
        db.SaveChanges();
        var store = new EfNotificationStore(db);

        await store.SetSnoozeAsync(Snooze(HouseholdA, null, T0, 30));
        await store.SetSnoozeAsync(Snooze(HouseholdA, null, T0.AddMinutes(5), 120));
        var active = await store.GetSnoozesActiveAtAsync(HouseholdA, T0.AddMinutes(10));
        var only = Assert.Single(active);
        Assert.Equal(T0.AddMinutes(125), only.EndsAt);

        // Household B unaffected; A cannot snooze B's device.
        Assert.Empty(await store.GetSnoozesActiveAtAsync(HouseholdB, T0.AddMinutes(10)));
        Assert.False(await store.SetSnoozeAsync(Snooze(HouseholdA, deviceB, T0, 30)));
    }

    [Fact]
    public async Task Health_delivery_suppressed_while_snoozed_condition_still_records()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHousehold(db, HouseholdA, "a@example.com");
        var device = SeedDevice(db, HouseholdA, "Backdoor");
        db.SaveChanges();

        var store = new EfNotificationStore(db);
        await store.SetSnoozeAsync(Snooze(HouseholdA, null, T0.AddMinutes(-1), 60));

        var detector = new HealthTransitionDetector(
            store, NullLogger<HealthTransitionDetector>.Instance);
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, true, null, null, T0));
        await detector.ApplyAsync(HouseholdA, new HealthReading(device, false, null, null, T0.AddMinutes(1)));

        clock.Advance(TimeSpan.FromMinutes(5));
        await new HealthNotificationDispatcher(store, email, clock,
            new NotificationDispatcherOptions { DashboardUrl = "https://watchdog.example/app" },
            NullLogger<HealthNotificationDispatcher>.Instance).RunOnceAsync();

        Assert.Empty(email.Incidents);
        await using var reread = NewContext(connection);
        var row = reread.HealthNotifications.Single();
        Assert.Equal(HealthNotificationStatus.Suppressed, row.Status);
        Assert.Equal(SuppressionReason.SnoozedAll, row.SuppressedReason);
        Assert.True(reread.DeviceHealthConditions.Single().Active); // condition recorded
    }


    [Fact]
    public async Task Muting_after_event_before_dispatch_suppresses_and_resume_never_retro_sends()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHousehold(db, HouseholdA, "a@example.com");
        var device = SeedDevice(db, HouseholdA, "Front Door");
        var groupId = Guid.NewGuid();
        SeedAlert(db, HouseholdA, device, groupId, T0);
        SeedNotification(db, HouseholdA, groupId, T0);
        db.SaveChanges();
        var store = new EfNotificationStore(db);
        // Event at T0, user mutes 30s later inside grouping window.
        await store.SetSnoozeAsync(Snooze(HouseholdA, null, T0.AddSeconds(30), 30));
        clock.Advance(TimeSpan.FromMinutes(2));
        await IncidentDispatcher(db, clock, email).RunOnceAsync();
        Assert.Empty(email.Incidents);
        Assert.Equal(SuppressionReason.SnoozedAll,
            db.IncidentNotifications.Single().SuppressedReason);
        // Resume: suppressed row must not retro-send.
        await store.CancelSnoozeAsync(HouseholdA, null, clock.UtcNow);
        clock.Advance(TimeSpan.FromMinutes(2));
        await IncidentDispatcher(db, clock, email).RunOnceAsync();
        Assert.Empty(email.Incidents);
    }

    [Fact]
    public async Task Per_device_mute_after_event_drops_only_that_device_at_dispatch()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        SeedHousehold(db, HouseholdA, "a@example.com");
        var front = SeedDevice(db, HouseholdA, "Front Door");
        var indoor = SeedDevice(db, HouseholdA, "Indoor cam");
        var groupId = Guid.NewGuid();
        SeedAlert(db, HouseholdA, front, groupId, T0);
        SeedAlert(db, HouseholdA, indoor, groupId, T0.AddSeconds(10));
        SeedNotification(db, HouseholdA, groupId, T0);
        db.SaveChanges();
        await new EfNotificationStore(db).SetSnoozeAsync(
            Snooze(HouseholdA, front, T0.AddSeconds(30), 30));
        clock.Advance(TimeSpan.FromMinutes(2));
        await IncidentDispatcher(db, clock, email).RunOnceAsync();
        var sent = Assert.Single(email.Incidents);
        Assert.Contains("Indoor cam", sent.Body);
        Assert.DoesNotContain("Front Door", sent.Body);
    }

    [Fact]
    public async Task Queued_push_muted_before_send_is_suppressed_not_retro_sent()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        SeedHousehold(db, HouseholdA, "a@example.com");
        db.SaveChanges();
        var userId = db.Users.Single().Id;
        db.PushSubscriptions.Add(new PushSubscription
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, UserId = userId,
            Endpoint = "https://push.example/sub1", P256dh = "p256", Auth = "auth",
            CreatedAt = T0, UpdatedAt = T0,
        });
        db.SaveChanges();
        var sender = new FakePushSender();
        var store = new EfNotificationStore(db);
        var push = new PushDeliveryDispatcher(store, sender, clock,
            NullLogger<PushDeliveryDispatcher>.Instance);
        await push.EnqueueForHouseholdAsync(HouseholdA, "incident:g1",
            new PushMessage("t", "b", "/", "incident:g1"));
        await store.SetSnoozeAsync(Snooze(HouseholdA, null, T0.AddSeconds(10), 30));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await push.RunOnceAsync());
        Assert.Empty(sender.Sent);
        Assert.Equal(PushDeliveryStatus.Suppressed, db.PushDeliveries.Single().Status);
        await store.CancelSnoozeAsync(HouseholdA, null, clock.UtcNow);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, await push.RunOnceAsync());
        Assert.Empty(sender.Sent);
    }

    private sealed class FakePushSender : IPushSender
    {
        public bool IsConfigured => true;
        public string? PublicKey => "test-public-key";
        public List<PushMessage> Sent { get; } = new();
        public Task<PushSendOutcome> SendAsync(
            PushSubscription subscription, PushMessage message,
            CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.FromResult(PushSendOutcome.Sent);
        }
    }

    [Fact]
    public async Task Snooze_api_round_trip_validation_and_csrf()
    {
        using var factory = new DeviceApiTestFactory();
        var client = factory.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/notifications/snoozes")).StatusCode);

        await client.PostAsJsonAsync("/auth/request-link", new { email = "snooze@example.com" });
        var token = factory.Email.LastTokenFor("snooze@example.com")!;
        var verify = await client.GetAsync($"/auth/verify?token={token}&format=json");
        var csrf = ExtractCookie(verify, SessionCookie.CsrfCookieName)!;

        // Missing CSRF -> 403.
        var noCsrf = await client.PostAsJsonAsync("/api/notifications/snoozes",
            new { deviceId = (string?)null, durationMinutes = 30 });
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);

        // Out-of-bounds duration -> 400.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(client, csrf, HttpMethod.Post, "/api/notifications/snoozes",
                new { deviceId = (string?)null, durationMinutes = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(client, csrf, HttpMethod.Post, "/api/notifications/snoozes",
                new { deviceId = (string?)null, durationMinutes = 99999 })).StatusCode);

        // Unknown device -> 404.
        Assert.Equal(HttpStatusCode.NotFound,
            (await Send(client, csrf, HttpMethod.Post, "/api/notifications/snoozes",
                new { deviceId = Guid.NewGuid(), durationMinutes = 30 })).StatusCode);

        // Exact Home UI payload: {"deviceId":null,"durationMinutes":120}.
        var raw = new HttpRequestMessage(HttpMethod.Post, "/api/notifications/snoozes")
        {
            Content = new StringContent(
                "{\"deviceId\":null,\"durationMinutes\":120}",
                System.Text.Encoding.UTF8, "application/json"),
        };
        raw.Headers.Add(SessionCookie.CsrfHeaderName, csrf);
        var rawResp = await client.SendAsync(raw);
        Assert.Equal(HttpStatusCode.OK, rawResp.StatusCode);
        var rawList = await rawResp.Content.ReadFromJsonAsync<List<SnoozeViewDto>>();
        var rawOnly = Assert.Single(rawList!);
        Assert.Null(rawOnly.DeviceId);
        Assert.Equal(120, (rawOnly.EndsAt - rawOnly.StartsAt).TotalMinutes);

        // Start silence-all, see it listed, cancel it.
        var started = await Send(client, csrf, HttpMethod.Post, "/api/notifications/snoozes",
            new { deviceId = (string?)null, durationMinutes = 30 });
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var list = await started.Content.ReadFromJsonAsync<List<SnoozeViewDto>>();
        var only = Assert.Single(list!);
        Assert.Null(only.DeviceId);
        Assert.True(only.EndsAt > only.StartsAt);

        var cancelled = await Send(client, csrf, HttpMethod.Delete, "/api/notifications/snoozes", null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Empty((await cancelled.Content.ReadFromJsonAsync<List<SnoozeViewDto>>())!);
    }

    private sealed record SnoozeViewDto(
        Guid? DeviceId, string? DeviceName, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

    private static async Task<HttpResponseMessage> Send(
        HttpClient client, string csrf, HttpMethod method, string path, object? body)
    {
        var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = JsonContent.Create(body);
        req.Headers.Add(SessionCookie.CsrfHeaderName, csrf);
        return await client.SendAsync(req);
    }

    private static string? ExtractCookie(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies)) return null;
        foreach (var c in cookies)
        {
            var kv = c.Split(';', 2)[0].Split('=', 2);
            if (kv.Length == 2 && kv[0] == name) return kv[1];
        }
        return null;
    }

    private static NotificationSnooze Snooze(
        Guid householdId, Guid? deviceId, DateTimeOffset start, int minutes) => new()
    {
        Id = Guid.NewGuid(), HouseholdId = householdId, DeviceId = deviceId,
        StartsAt = start, EndsAt = start.AddMinutes(minutes), CreatedAt = start,
    };

    private static void SeedHousehold(WatchdogDbContext db, Guid householdId, string email)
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
            Name = name, PowerType = PowerType.LinePowered,
        });
        return id;
    }

    private static void SeedAlert(
        WatchdogDbContext db, Guid householdId, Guid deviceId, Guid groupId, DateTimeOffset at)
    {
        var eventId = Guid.NewGuid();
        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = eventId, ProviderEventId = "evt-" + eventId.ToString("N"),
            EventType = "motion_detected", DeviceId = deviceId, HouseholdId = householdId,
            ReceivedAt = at, EventTimeUtc = at,
        });
        db.Alerts.Add(new Alert
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, DeviceId = deviceId,
            WebhookEventId = eventId, Score = 0.5, ReasonCodes = "motion_detected",
            GroupId = groupId, CreatedAt = at,
        });
    }

    private static void SeedNotification(
        WatchdogDbContext db, Guid householdId, Guid groupId, DateTimeOffset firstAt) =>
        db.IncidentNotifications.Add(new IncidentNotification
        {
            Id = Guid.NewGuid(), GroupId = groupId, HouseholdId = householdId,
            FirstEventAt = firstAt, Status = IncidentNotificationStatus.Pending, CreatedAt = firstAt,
        });

    private static WatchdogDbContext NewContext(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<WatchdogDbContext>().UseSqlite(connection).Options;
        return new WatchdogDbContext(options);
    }
}
