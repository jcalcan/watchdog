using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchdog.Core.Discovery;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Infrastructure.Ring;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Discovery;

public class DeviceDiscoveryServiceTests
{
    private static readonly Guid HouseholdId = Guid.Parse("00000000-0000-0000-0000-000000000009");

    [Fact]
    public async Task DiscoverAsync_is_idempotent_when_run_twice()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection;
        using var __ = db;

        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        // Use the real MockRingApiClient: it returns the SAME device ids each call.
        var ring = new MockRingApiClient(clock);
        var (linking, discovery) = BuildServices(db, clock, ring);

        // Link and claim an account so discovery is eligible.
        await LinkAsync(db, linking, clock);

        var first = await discovery.DiscoverAsync(HouseholdId);
        clock.Advance(TimeSpan.FromMinutes(1));
        var second = await discovery.DiscoverAsync(HouseholdId);

        Assert.Equal(first, second);

        // Re-read on a fresh context: device count is stable, no duplicates by
        // (household_id, ring_device_id).
        await using var reread = NewContext(connection);
        var devices = reread.Devices.Where(d => d.HouseholdId == HouseholdId).ToList();
        Assert.Equal(first, devices.Count);

        var distinct = devices
            .Select(d => (d.HouseholdId, d.RingDeviceId))
            .Distinct()
            .Count();
        Assert.Equal(devices.Count, distinct);
    }

    [Fact]
    public async Task Expired_access_token_refreshes_then_discovery_populates_devices()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new()
        {
            new("dev-backdoor", "Backdoor", "camera", PowerType.LinePowered),
            new("dev-indoor", "Indoor cam", "camera", PowerType.LinePowered),
        };
        var (linking, discovery) = BuildServices(db, clock, ring);
        await LinkAsync(db, linking, clock);

        // Overnight: the stored access token is now expired (FakeRing expiry is +1h).
        clock.Advance(TimeSpan.FromHours(10));

        var count = await discovery.DiscoverAsync(HouseholdId);

        // Discovery refreshed the token (once) before calling Ring, then populated.
        Assert.Equal(1, ring.RefreshCalls);
        Assert.Equal(2, count);

        await using var reread = NewContext(connection);
        var devices = reread.Devices.Where(d => d.HouseholdId == HouseholdId && d.RemovedAt == null).ToList();
        Assert.Equal(2, devices.Count);
        Assert.Contains(devices, d => d.RingDeviceId == "dev-backdoor");
        Assert.Contains(devices, d => d.RingDeviceId == "dev-indoor");

        // The link stays healthy; expiry alone never marks needs_relink.
        Assert.False(reread.RingAccountLinks.Single().NeedsRelink);
    }

    [Fact]
    public async Task Transient_refresh_failure_during_discovery_leaves_link_healthy()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        var (linking, discovery) = BuildServices(db, clock, ring);
        await LinkAsync(db, linking, clock);

        clock.Advance(TimeSpan.FromHours(10)); // token expired -> refresh attempted
        ring.FailRefresh = true;
        ring.RefreshFailure = FakeRingApiClient.RefreshFailureMode.TransientServerError;

        await Assert.ThrowsAsync<TransientLinkException>(() => discovery.DiscoverAsync(HouseholdId));

        await using var reread = NewContext(connection);
        Assert.False(reread.RingAccountLinks.Single().NeedsRelink); // NOT downgraded
    }

    [Fact]
    public async Task Recovery_refresh_discovers_without_relinking_when_token_still_usable()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-backdoor", "Backdoor", "camera", PowerType.LinePowered) };
        var (linking, discovery) = BuildServices(db, clock, ring);
        await LinkAsync(db, linking, clock);

        // A link wrongly left needs_relink, but the refresh token still works.
        var link = db.RingAccountLinks.Single();
        link.NeedsRelink = true;
        db.SaveChanges();

        // Without recovery, discovery refuses.
        await Assert.ThrowsAsync<NeedsRelinkException>(() => discovery.DiscoverAsync(HouseholdId));

        // The explicit Refresh path (allowRecovery) recovers and populates devices.
        var count = await discovery.DiscoverAsync(HouseholdId, allowRecovery: true);
        Assert.Equal(1, count);

        await using var reread = NewContext(connection);
        Assert.False(reread.RingAccountLinks.Single().NeedsRelink);
        Assert.Equal(1, reread.Devices.Count(d => d.HouseholdId == HouseholdId && d.RemovedAt == null));
    }

    [Fact]
    public async Task Rename_updates_name_in_place()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-1", "Old Name", "doorbell", PowerType.Battery) };
        var (linking, discovery) = BuildServices(db, clock, ring);
        await LinkAsync(db, linking, clock);

        await discovery.DiscoverAsync(HouseholdId);
        ring.Devices = new() { new("dev-1", "New Name", "doorbell", PowerType.Battery) };
        await discovery.DiscoverAsync(HouseholdId);

        await using var reread = NewContext(connection);
        var device = reread.Devices.Single(d => d.RingDeviceId == "dev-1");
        Assert.Equal("New Name", device.Name);
        Assert.Null(device.RemovedAt);
    }

    [Fact]
    public async Task Absent_device_is_marked_removed_not_deleted_then_returns()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new()
        {
            new("dev-1", "Front Door", "doorbell", PowerType.Battery),
            new("dev-2", "Backyard", "camera", PowerType.LinePowered),
        };
        var (linking, discovery) = BuildServices(db, clock, ring);
        await LinkAsync(db, linking, clock);

        await discovery.DiscoverAsync(HouseholdId); // both present

        // dev-2 disappears from a SUCCESSFUL discovery -> marked removed, not deleted.
        clock.Advance(TimeSpan.FromMinutes(1));
        ring.Devices = new() { new("dev-1", "Front Door", "doorbell", PowerType.Battery) };
        await discovery.DiscoverAsync(HouseholdId);

        await using (var r1 = NewContext(connection))
        {
            var dev2 = r1.Devices.Single(d => d.RingDeviceId == "dev-2");
            Assert.NotNull(dev2.RemovedAt);                 // marked removed
            Assert.Equal(2, r1.Devices.Count());            // NOT deleted (history kept)
        }

        // dev-2 returns -> removed_at cleared.
        clock.Advance(TimeSpan.FromMinutes(1));
        ring.Devices = new()
        {
            new("dev-1", "Front Door", "doorbell", PowerType.Battery),
            new("dev-2", "Backyard", "camera", PowerType.LinePowered),
        };
        await discovery.DiscoverAsync(HouseholdId);

        await using var r2 = NewContext(connection);
        Assert.Null(r2.Devices.Single(d => d.RingDeviceId == "dev-2").RemovedAt);
    }

    [Fact]
    public async Task Failed_discovery_does_not_mark_devices_removed()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        ring.Devices = new() { new("dev-1", "Front Door", "doorbell", PowerType.Battery) };
        var (linking, discovery) = BuildServices(db, clock, ring);
        await LinkAsync(db, linking, clock);

        await discovery.DiscoverAsync(HouseholdId); // dev-1 stored

        // Next discovery FAILS (e.g. Ring 500). It must throw and mark nothing removed.
        ring.FailDiscovery = true;
        await Assert.ThrowsAnyAsync<Exception>(() => discovery.DiscoverAsync(HouseholdId));

        await using var reread = NewContext(connection);
        Assert.Null(reread.Devices.Single(d => d.RingDeviceId == "dev-1").RemovedAt);
    }

    [Fact]
    public async Task Unclaimed_link_cannot_discover()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        var (linking, discovery) = BuildServices(db, clock, ring);

        // An UNCLAIMED link (even one pointed at a household) must not discover.
        db.Households.Add(new Household { Id = HouseholdId, CreatedAt = clock.UtcNow });
        db.SaveChanges();
        await linking.HandleTokenExchangeAsync("auth-code");
        // Point the unclaimed link at the household but leave status Unclaimed, so
        // the eligibility guard (not the "no link" path) is what rejects it.
        var unclaimed = db.RingAccountLinks.Single();
        unclaimed.HouseholdId = HouseholdId;
        db.SaveChanges();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => discovery.DiscoverAsync(HouseholdId));
        Assert.Contains("claimed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Needs_relink_link_cannot_discover()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        var (linking, discovery) = BuildServices(db, clock, ring);
        await LinkAsync(db, linking, clock);

        var link = db.RingAccountLinks.Single();
        link.NeedsRelink = true;
        db.SaveChanges();

        await Assert.ThrowsAsync<Watchdog.Core.Linking.NeedsRelinkException>(
            () => discovery.DiscoverAsync(HouseholdId));
    }

    /// <summary>Links and claims the household so discovery is eligible.</summary>
    private static async Task LinkAsync(WatchdogDbContext db, AccountLinkingService linking, FakeClock clock)
    {
        if (!db.Households.Any(h => h.Id == HouseholdId))
        {
            db.Households.Add(new Household { Id = HouseholdId, CreatedAt = clock.UtcNow });
            db.SaveChanges();
        }
        await linking.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();
        link.ClaimStatus = ClaimStatus.Claimed; // mark claimed so discovery is eligible
        link.HouseholdId = HouseholdId;         // household assigned on claim
        db.SaveChanges();
    }

    private static (AccountLinkingService Linking, DeviceDiscoveryService Discovery) BuildServices(
        WatchdogDbContext db, FakeClock clock, Watchdog.Core.Ring.IRingApiClient ring)
    {
        var linkStore = new EfAccountLinkStore(db);
        var deviceStore = new EfDeviceStore(db);
        var protector = TestTokenProtector.Create();
        var options = Options.Create(new RingOAuthOptions
        {
            AuthorizationBaseUrl = "https://auth.example.test/oauth/authorize",
            ClientId = "test-client",
            AppBaseUrl = "https://watchdog.example.test",
        });

        var linking = new AccountLinkingService(
            linkStore, ring, protector, clock, options, NullLogger<AccountLinkingService>.Instance);
        var discovery = new DeviceDiscoveryService(
            deviceStore, linkStore, linking, ring, clock, NullLogger<DeviceDiscoveryService>.Instance);
        return (linking, discovery);
    }

    private static WatchdogDbContext NewContext(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<WatchdogDbContext>()
            .UseSqlite(connection)
            .Options;
        return new WatchdogDbContext(options);
    }
}
