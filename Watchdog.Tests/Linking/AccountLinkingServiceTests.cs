using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Linking;

public class AccountLinkingServiceTests
{
    private static readonly Guid HouseholdId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    [Fact]
    public async Task CompleteLink_rejects_mismatched_state()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection;
        using var __ = db;
        Seed(db);

        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var service = BuildService(db, clock, new FakeRingApiClient(clock));

        // Issue a real state, then present a different one on completion.
        var begin = await service.BeginLinkAsync(HouseholdId);
        Assert.False(string.IsNullOrWhiteSpace(begin.State));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CompleteLinkAsync("auth-code", begin.State + "-tampered"));
        Assert.Contains("state", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CompleteLink_accepts_valid_state_and_stores_encrypted_tokens()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection;
        using var __ = db;
        Seed(db);

        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var service = BuildService(db, clock, new FakeRingApiClient(clock));

        var begin = await service.BeginLinkAsync(HouseholdId);
        var household = await service.CompleteLinkAsync("auth-code", begin.State);

        Assert.Equal(HouseholdId, household);
        var link = Assert.Single(db.RingAccountLinks.ToList());
        Assert.False(link.NeedsRelink);
        Assert.Equal(clock.UtcNow, link.LinkedAt);
        // Stored tokens are ciphertext, not the plaintext the fake returned.
        Assert.NotEqual("access-auth-code", link.EncryptedAccessToken);
        Assert.NotEqual("refresh-auth-code", link.EncryptedRefreshToken);

        // A consumed state cannot be replayed.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CompleteLinkAsync("auth-code", begin.State));
    }

    [Fact]
    public async Task EnsureValidAccessToken_sets_needs_relink_on_refresh_failure()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection;
        using var __ = db;
        Seed(db);

        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock);
        var service = BuildService(db, clock, ring);

        var begin = await service.BeginLinkAsync(HouseholdId);
        await service.CompleteLinkAsync("auth-code", begin.State);
        var link = db.RingAccountLinks.Single();

        // Move past expiry so a refresh is attempted, and make the refresh fail.
        clock.Advance(TimeSpan.FromHours(2));
        ring.FailRefresh = true;

        var ex = await Assert.ThrowsAsync<NeedsRelinkException>(
            () => service.EnsureValidAccessTokenAsync(link.Id));
        Assert.Equal(link.Id, ex.LinkId);

        // The flag is persisted, not just surfaced in memory.
        await using var reread = NewContext(connection);
        var persisted = reread.RingAccountLinks.Single(l => l.Id == link.Id);
        Assert.True(persisted.NeedsRelink);
    }

    private static void Seed(WatchdogDbContext db)
    {
        db.Households.Add(new Household { Id = HouseholdId, CreatedAt = DateTimeOffset.UtcNow });
        db.SaveChanges();
    }

    private static AccountLinkingService BuildService(
        WatchdogDbContext db, FakeClock clock, FakeRingApiClient ring)
    {
        var store = new EfAccountLinkStore(db);
        var protector = TestTokenProtector.Create();
        var options = Options.Create(new RingOAuthOptions
        {
            AuthorizationBaseUrl = "https://auth.example.test/oauth/authorize",
            ClientId = "test-client",
            AppBaseUrl = "https://watchdog.example.test",
        });
        return new AccountLinkingService(
            store, ring, protector, clock, options, NullLogger<AccountLinkingService>.Instance);
    }

    private static WatchdogDbContext NewContext(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<WatchdogDbContext>()
            .UseSqlite(connection)
            .Options;
        return new WatchdogDbContext(options);
    }
}
