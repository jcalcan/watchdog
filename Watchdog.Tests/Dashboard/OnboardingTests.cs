using Microsoft.Extensions.Logging.Abstractions;
using Watchdog.Core.Dashboard;
using Watchdog.Core.Domain;
using Watchdog.Core.Notifications;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Dashboard;

/// <summary>
/// Onboarding simplification: checklist state is derived from real rows, and
/// the test push reports honest outcomes with a one-per-minute rate limit.
/// </summary>
public class OnboardingTests
{
    private static readonly Guid HouseholdA = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid HouseholdB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-22T08:08:00Z");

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

    private static Guid SeedHousehold(WatchdogDbContext db, Guid householdId)
    {
        db.Households.Add(new Household { Id = householdId, CreatedAt = T0 });
        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, Email = $"{householdId:N}@example.com", CreatedAt = T0 });
        db.HouseholdMembers.Add(new HouseholdMember
        {
            Id = Guid.NewGuid(), HouseholdId = householdId, UserId = userId,
            Role = HouseholdRole.Owner, CreatedAt = T0,
        });
        db.SaveChanges();
        return userId;
    }

    [Fact]
    public async Task Onboarding_status_is_derived_and_household_scoped()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var userA = SeedHousehold(db, HouseholdA);
        SeedHousehold(db, HouseholdB);
        var queries = new EfDashboardQueries(db);

        // Empty household: nothing claimed complete.
        var empty = await queries.GetOnboardingStatusAsync(HouseholdA);
        Assert.Equal(LinkStatus.Unlinked, empty.LinkState);
        Assert.False(empty.Complete);
        Assert.Equal(0, empty.DeviceCount);

        db.RingAccountLinks.Add(new RingAccountLink
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, RingAccountId = "acct-a",
            ClaimStatus = ClaimStatus.Claimed, LinkedAt = T0, TokenExpiresAt = T0.AddHours(4),
        });
        db.Devices.Add(new Device
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, RingDeviceId = "ring-1",
            Name = "Backdoor", PowerType = PowerType.Battery,
        });
        db.Devices.Add(new Device
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, RingDeviceId = "ring-old",
            Name = "Removed", PowerType = PowerType.Battery, RemovedAt = T0,
        });
        // Another household's device/subscription must never count for A.
        db.Devices.Add(new Device
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdB, RingDeviceId = "ring-b",
            Name = "Other", PowerType = PowerType.Battery,
        });
        db.PushSubscriptions.Add(new PushSubscription
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, UserId = userA,
            Endpoint = "https://push.example/a", P256dh = "p", Auth = "a",
            CreatedAt = T0, UpdatedAt = T0,
        });
        db.PushDeliveries.Add(new PushDelivery
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, DedupeKey = "test:abc",
            Title = "t", Body = "b", Status = PushDeliveryStatus.Sent,
            CreatedAt = T0, SentAt = T0.AddSeconds(2),
        });
        // A sent incident push is not a test alert.
        db.PushDeliveries.Add(new PushDelivery
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdB, DedupeKey = "test:other",
            Title = "t", Body = "b", Status = PushDeliveryStatus.Sent,
            CreatedAt = T0, SentAt = T0.AddHours(1),
        });
        db.SaveChanges();

        var status = await queries.GetOnboardingStatusAsync(HouseholdA);
        Assert.True(status.RingLinked);
        Assert.Equal(1, status.DeviceCount);
        Assert.True(status.PhoneAlertsEnabled);
        Assert.Equal(T0.AddSeconds(2), status.TestPushSentAt);
        Assert.True(status.Complete);

        var other = await queries.GetOnboardingStatusAsync(HouseholdB);
        Assert.False(other.RingLinked);
        Assert.Equal(1, other.DeviceCount);
        Assert.False(other.Complete);
    }

    [Fact]
    public async Task Test_push_sends_reports_and_rate_limits()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var userA = SeedHousehold(db, HouseholdA);
        db.PushSubscriptions.Add(new PushSubscription
        {
            Id = Guid.NewGuid(), HouseholdId = HouseholdA, UserId = userA,
            Endpoint = "https://push.example/a", P256dh = "p", Auth = "a",
            CreatedAt = T0, UpdatedAt = T0,
        });
        db.SaveChanges();
        var clock = new FakeClock(T0);
        var sender = new FakePushSender();
        var dispatcher = new PushDeliveryDispatcher(
            new EfNotificationStore(db), sender, clock,
            NullLogger<PushDeliveryDispatcher>.Instance);

        var first = await dispatcher.SendTestAsync(HouseholdA);
        Assert.True(first.Configured);
        Assert.Equal(1, first.Sent);
        Assert.Contains("test alert", sender.Sent.Single().Title);
        Assert.Equal(PushDeliveryStatus.Sent, db.PushDeliveries.Single().Status);
        Assert.StartsWith("test:", db.PushDeliveries.Single().DedupeKey);

        // Immediate second tap is rate limited, no second send.
        var second = await dispatcher.SendTestAsync(HouseholdA);
        Assert.True(second.RateLimited);
        Assert.Single(sender.Sent);

        // After a minute it can send again; transient failure stays pending.
        clock.Advance(TimeSpan.FromMinutes(1));
        sender.Outcomes.Enqueue(PushSendOutcome.TransientFailure);
        var third = await dispatcher.SendTestAsync(HouseholdA);
        Assert.Equal(0, third.Sent);
        Assert.Equal(1, third.Pending);
    }

    [Fact]
    public async Task Test_push_without_subscription_or_config_is_honest()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db, HouseholdA);
        var clock = new FakeClock(T0);
        var sender = new FakePushSender();
        var dispatcher = new PushDeliveryDispatcher(
            new EfNotificationStore(db), sender, clock,
            NullLogger<PushDeliveryDispatcher>.Instance);

        var noSub = await dispatcher.SendTestAsync(HouseholdA);
        Assert.Equal(0, noSub.Subscriptions);
        Assert.Empty(sender.Sent);
        Assert.Empty(db.PushDeliveries);

        sender.IsConfigured = false;
        var unconfigured = await dispatcher.SendTestAsync(HouseholdA);
        Assert.False(unconfigured.Configured);
    }
}
