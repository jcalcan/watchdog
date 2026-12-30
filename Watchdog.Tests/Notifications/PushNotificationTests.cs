using Microsoft.Extensions.Logging.Abstractions;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Notifications;

public class PushNotificationTests
{
    private static readonly Guid HouseholdA = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-21T08:08:00Z");

    private sealed class FakePushSender : IPushSender
    {
        public bool IsConfigured { get; set; } = true;
        public string? PublicKey => IsConfigured ? "test-public-key" : null;
        public Queue<PushSendOutcome> Outcomes { get; } = new();
        public List<PushMessage> Sent { get; } = new();
        public Task<PushSendOutcome> SendAsync(
            PushSubscription subscription, PushMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.FromResult(Outcomes.Count > 0 ? Outcomes.Dequeue() : PushSendOutcome.Sent);
        }
    }

    private static (Guid UserId, Guid DeviceId) Seed(WatchdogDbContext db, bool email = true, bool push = true)
    {
        db.Households.Add(new Household { Id = HouseholdA, CreatedAt = T0 });
        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, Email = "owner@example.com", CreatedAt = T0 });
        db.HouseholdMembers.Add(new HouseholdMember
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, UserId = userId,
            Role = HouseholdRole.Owner, CreatedAt = T0,
        });
        var deviceId = Guid.NewGuid();
        db.Devices.Add(new Device
        {
            Id = deviceId, HouseholdId = HouseholdA, RingDeviceId = "ring-1",
            Name = "Backdoor", PowerType = PowerType.Battery, LastOnlineState = true,
        });
        db.NotificationPreferences.Add(new NotificationPreference
        {
            HouseholdId = HouseholdA, EmailAlertsEnabled = email, PushAlertsEnabled = push,
            PoorSignalAlertsEnabled = false, UpdatedAt = T0,
        });
        db.PushSubscriptions.Add(new PushSubscription
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, UserId = userId,
            Endpoint = "https://push.example/sub1", P256dh = "p256", Auth = "auth",
            CreatedAt = T0, UpdatedAt = T0,
        });
        db.SaveChanges();
        return (userId, deviceId);
    }

    private static PushDeliveryDispatcher Push(
        WatchdogDbContext db, FakeClock clock, FakePushSender sender) =>
        new(new EfNotificationStore(db), sender, clock, NullLogger<PushDeliveryDispatcher>.Instance);

    [Fact]
    public async Task Incident_pushes_once_when_email_off_and_enqueue_is_idempotent()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        var sender = new FakePushSender();
        var (_, deviceId) = Seed(db, email: false, push: true);
        var groupId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        db.WebhookEvents.Add(new WebhookEvent
        {
            Id = eventId, ProviderEventId = "evt-1", EventType = "motion_detected",
            DeviceId = deviceId, HouseholdId = HouseholdA, ReceivedAt = T0, EventTimeUtc = T0,
        });
        db.Alerts.Add(new Alert
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, DeviceId = deviceId,
            WebhookEventId = eventId, GroupId = groupId, CreatedAt = T0, ReasonCodes = "motion_detected",
        });
        db.IncidentNotifications.Add(new IncidentNotification
        {
            Id = Guid.NewGuid(), GroupId = groupId, HouseholdId = HouseholdA,
            FirstEventAt = T0, CreatedAt = T0,
        });
        db.SaveChanges();

        var push = Push(db, clock, sender);
        var dispatcher = new IncidentNotificationDispatcher(
            new EfNotificationStore(db), email, clock,
            new NotificationDispatcherOptions { DashboardUrl = "https://watchdog.example/" },
            NullLogger<IncidentNotificationDispatcher>.Instance, push);
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(1, await dispatcher.RunOnceAsync());
        Assert.Empty(email.Incidents);
        Assert.Single(db.PushDeliveries);

        // Re-enqueue same source: still one delivery, one send.
        await push.EnqueueForHouseholdAsync(HouseholdA, $"incident:{groupId:N}",
            new PushMessage("t", "b", "/", "tag"));
        Assert.Single(db.PushDeliveries);
        Assert.Equal(1, await push.RunOnceAsync());
        Assert.Single(sender.Sent);
        Assert.Contains("Backdoor", sender.Sent[0].Body);
        Assert.Equal(0, await push.RunOnceAsync());
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task Expired_subscription_is_pruned_and_transient_retries()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var sender = new FakePushSender();
        Seed(db);
        var push = Push(db, clock, sender);

        await push.EnqueueForHouseholdAsync(HouseholdA, "incident:g1",
            new PushMessage("t", "b", "/", "incident:g1"));
        sender.Outcomes.Enqueue(PushSendOutcome.TransientFailure);
        Assert.Equal(0, await push.RunOnceAsync());
        var delivery = db.PushDeliveries.Single();
        Assert.Equal(PushDeliveryStatus.Pending, delivery.Status);
        Assert.Equal(1, delivery.AttemptCount);

        clock.Advance(TimeSpan.FromMinutes(1));
        sender.Outcomes.Enqueue(PushSendOutcome.Expired);
        Assert.Equal(1, await push.RunOnceAsync());
        Assert.Equal(PushDeliveryStatus.Pruned, db.PushDeliveries.Single().Status);
        Assert.Empty(db.PushSubscriptions);
    }

    [Fact]
    public async Task Unconfigured_push_enqueues_nothing()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var sender = new FakePushSender { IsConfigured = false };
        Seed(db);
        var push = Push(db, clock, sender);
        Assert.Equal(0, await push.EnqueueForHouseholdAsync(
            HouseholdA, "incident:g1", new PushMessage("t", "b", "/", "tag")));
        Assert.Empty(db.PushDeliveries);
    }

    [Fact]
    public async Task Poor_signal_attention_derived_despite_alerts_off_and_quiet_hours()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var (_, deviceId) = Seed(db);
        // Backdoor poor at 2:08 AM and 8:12 AM, no condition row (legacy).
        foreach (var at in new[] { T0.AddHours(-6), T0 })
        {
            db.HealthSamples.Add(new HealthSample
            {
                Id = Guid.NewGuid(), DeviceId = deviceId, SampledAt = at,
                OnlineState = true, BatteryPercent = 100, SignalStrength = "poor",
            });
        }
        db.SaveChanges();

        var store = new EfNotificationStore(db);
        var attention = await store.GetHealthAttentionAsync(HouseholdA);
        var row = Assert.Single(attention);
        Assert.Equal(HealthConditionKind.PoorSignal, row.Kind);
        Assert.Equal(T0.AddHours(-6), row.Since);

        var devices = await new EfDashboardQueries(db).GetDevicesAsync(HouseholdA);
        var badge = Assert.Single(devices.Single().Attention);
        Assert.Equal("Poor signal", badge.Reason);
        Assert.Equal(T0.AddHours(-6), badge.Since);
    }

    [Fact]
    public async Task Health_transition_pushes_and_quiet_hours_suppress_both_channels()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(T0);
        var email = new CapturingEmailSender();
        var sender = new FakePushSender();
        var (_, deviceId) = Seed(db, email: false, push: true);
        var pref = db.NotificationPreferences.Single();
        pref.PoorSignalAlertsEnabled = true;
        db.SaveChanges();

        var detector = new HealthTransitionDetector(
            new EfNotificationStore(db), NullLogger<HealthTransitionDetector>.Instance);
        await detector.ApplyAsync(HouseholdA, new HealthReading(deviceId, true, 100, "poor", T0));

        var push = Push(db, clock, sender);
        var dispatcher = new HealthNotificationDispatcher(
            new EfNotificationStore(db), email, clock,
            new NotificationDispatcherOptions { DashboardUrl = "https://watchdog.example/" },
            NullLogger<HealthNotificationDispatcher>.Instance, push);
        Assert.Equal(1, await dispatcher.RunOnceAsync());
        Assert.Empty(email.Incidents);
        Assert.Single(db.PushDeliveries);
        Assert.Equal(1, await push.RunOnceAsync());
        Assert.Contains("signal is poor", sender.Sent.Single().Title);
    }
}
