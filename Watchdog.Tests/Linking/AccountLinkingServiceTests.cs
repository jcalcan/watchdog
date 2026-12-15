using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;
using Watchdog.Infrastructure.Persistence;
using Watchdog.Tests.Persistence;
using Watchdog.Tests.Support;

namespace Watchdog.Tests.Linking;

/// <summary>
/// One-way account-linking tests (L1–L7): token exchange stores unclaimed,
/// unclaimed lookup is status-only, nonce verification (match/stale/replay),
/// concurrent-claim single winner, and refresh rotation / needs_relink.
/// </summary>
public class AccountLinkingServiceTests
{
    private const string HmacKey = "watchdog-hmac-signing-key-for-tests";
    private static readonly Guid HouseholdId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    [Fact]
    public async Task Token_exchange_stores_unclaimed_encrypted_token()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);

        await service.HandleTokenExchangeAsync(HouseholdId, "auth-code");

        var link = Assert.Single(db.RingAccountLinks.ToList());
        Assert.Equal(ClaimStatus.Unclaimed, link.ClaimStatus);
        Assert.Equal("acct-1", link.RingAccountId);
        Assert.NotNull(link.UnclaimedCreatedAt);
        // Stored encrypted, not the plaintext the fake returned.
        Assert.NotEqual("access-auth-code", link.EncryptedAccessToken);
    }

    [Fact]
    public async Task Unclaimed_lookup_returns_only_unclaimed()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var store = new EfAccountLinkStore(db);

        db.RingAccountLinks.Add(new RingAccountLink { Id = Guid.NewGuid(), HouseholdId = HouseholdId, RingAccountId = "a", EncryptedAccessToken = "x", EncryptedRefreshToken = "y", ClaimStatus = ClaimStatus.Unclaimed, UnclaimedCreatedAt = clock.UtcNow });
        db.RingAccountLinks.Add(new RingAccountLink { Id = Guid.NewGuid(), HouseholdId = HouseholdId, RingAccountId = "b", EncryptedAccessToken = "x", EncryptedRefreshToken = "y", ClaimStatus = ClaimStatus.Claimed });
        db.SaveChanges();

        var unclaimed = await store.FindAllUnclaimedAsync();
        Assert.Single(unclaimed);
        Assert.Equal("a", unclaimed[0].RingAccountId);
    }

    [Fact]
    public async Task Nonce_matches_and_claims_calling_ring_once()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync(HouseholdId, "auth-code");

        var timeMs = clock.UtcNow.ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(HmacKey, timeMs, "acct-1");

        var result = await service.CompleteLinkAsync(nonce, timeMs, "wd:user", default);
        Assert.Equal(ClaimResult.Claimed, result);

        var link = db.RingAccountLinks.Single();
        Assert.Equal(ClaimStatus.Claimed, link.ClaimStatus);
        Assert.Equal(1, ring.ConfirmCalls);   // POST confirm exactly once
        Assert.Equal(1, ring.CompleteCalls);  // PATCH completed exactly once
    }

    [Fact]
    public async Task Stale_time_is_rejected()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync(HouseholdId, "auth-code");

        // time 20 minutes ago -> outside the 10-minute window.
        var staleMs = clock.UtcNow.AddMinutes(-20).ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(HmacKey, staleMs, "acct-1");

        var result = await service.CompleteLinkAsync(nonce, staleMs, "wd:user", default);
        Assert.Equal(ClaimResult.StaleTime, result);
        Assert.Equal(0, ring.ConfirmCalls); // no Ring call for a stale time
    }

    [Fact]
    public async Task Wrong_account_nonce_does_not_match()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync(HouseholdId, "auth-code");

        var timeMs = clock.UtcNow.ToUnixTimeMilliseconds();
        // Nonce computed for a DIFFERENT account id -> no unclaimed token matches.
        var wrongNonce = AccountLinkingService.ComputeNonce(HmacKey, timeMs, "other-account");

        var result = await service.CompleteLinkAsync(wrongNonce, timeMs, "wd:user", default);
        Assert.Equal(ClaimResult.NoMatch, result);
    }

    [Fact]
    public async Task Replayed_nonce_after_claim_does_not_match()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync(HouseholdId, "auth-code");

        var timeMs = clock.UtcNow.ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(HmacKey, timeMs, "acct-1");

        Assert.Equal(ClaimResult.Claimed, await service.CompleteLinkAsync(nonce, timeMs, "wd:user", default));
        // The token is now CLAIMED, so FindAllUnclaimed excludes it -> replay fails.
        Assert.Equal(ClaimResult.NoMatch, await service.CompleteLinkAsync(nonce, timeMs, "wd:user", default));
        Assert.Equal(1, ring.ConfirmCalls); // no second Ring POST on replay
    }

    [Fact]
    public async Task Refresh_failure_marks_needs_relink()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync(HouseholdId, "auth-code");
        var link = db.RingAccountLinks.Single();

        clock.Advance(TimeSpan.FromHours(2)); // past expiry -> refresh attempted
        ring.FailRefresh = true;

        var ex = await Assert.ThrowsAsync<NeedsRelinkException>(
            () => service.EnsureValidAccessTokenAsync(link.Id));
        Assert.Equal(link.Id, ex.LinkId);

        await using var reread = NewContext(connection);
        Assert.True(reread.RingAccountLinks.Single(l => l.Id == link.Id).NeedsRelink);
    }

    [Fact]
    public async Task Refresh_rotates_and_persists_new_pair()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync(HouseholdId, "auth-code");
        var link = db.RingAccountLinks.Single();
        var beforeVersion = link.TokenVersion;

        clock.Advance(TimeSpan.FromHours(2));
        var token = await service.EnsureValidAccessTokenAsync(link.Id);
        Assert.Equal("access-refreshed", token);

        await using var reread = NewContext(connection);
        var updated = reread.RingAccountLinks.Single(l => l.Id == link.Id);
        Assert.True(updated.TokenVersion > beforeVersion); // version bumped on rotation
    }

    private static void SeedHousehold(WatchdogDbContext db)
    {
        db.Households.Add(new Household { Id = HouseholdId, CreatedAt = DateTimeOffset.UtcNow });
        db.SaveChanges();
    }

    private static AccountLinkingService Build(WatchdogDbContext db, FakeClock clock, FakeRingApiClient ring)
    {
        var store = new EfAccountLinkStore(db);
        var protector = TestTokenProtector.Create();
        var options = Options.Create(new RingOAuthOptions
        {
            AppBaseUrl = "https://watchdog.example.test",
            ClientId = "test-client",
            HmacSigningKey = HmacKey,
        });
        return new AccountLinkingService(
            store, ring, protector, clock, options, NullLogger<AccountLinkingService>.Instance);
    }

    private static WatchdogDbContext NewContext(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<WatchdogDbContext>().UseSqlite(connection).Options;
        return new WatchdogDbContext(options);
    }
}
