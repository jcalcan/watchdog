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

        // Link an account so discovery can resolve a valid access token. The
        // one-way token exchange stores an (encrypted) token for the household.
        db.Households.Add(new Household { Id = HouseholdId, CreatedAt = clock.UtcNow });
        db.SaveChanges();
        await linking.HandleTokenExchangeAsync(HouseholdId, "auth-code");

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
