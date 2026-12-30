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

        await service.HandleTokenExchangeAsync("auth-code");

        var link = Assert.Single(db.RingAccountLinks.ToList());
        Assert.Equal(ClaimStatus.Unclaimed, link.ClaimStatus);
        Assert.Equal("acct-1", link.RingAccountId);
        Assert.Null(link.HouseholdId); // no household field from Ring; assigned on claim
        Assert.NotNull(link.UnclaimedCreatedAt);
        // Stored encrypted, not the plaintext the fake returned.
        Assert.NotEqual("access-auth-code", link.EncryptedAccessToken);
    }

    [Fact]
    public async Task Token_exchange_requires_a_code()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var service = Build(db, clock, new FakeRingApiClient(clock));

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.HandleTokenExchangeAsync(""));
        Assert.Empty(db.RingAccountLinks.ToList());
    }

    [Fact]
    public async Task Duplicate_exchange_for_same_account_keeps_one_unclaimed_link()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-dup" };
        var service = Build(db, clock, ring);

        await service.HandleTokenExchangeAsync("code-1");
        clock.Advance(TimeSpan.FromMinutes(1));
        await service.HandleTokenExchangeAsync("code-2"); // same Ring account

        // Exactly one UNCLAIMED link for the account; no pile-up, no claimed row.
        var links = db.RingAccountLinks.ToList();
        Assert.Single(links);
        Assert.Equal(ClaimStatus.Unclaimed, links[0].ClaimStatus);
        Assert.Null(links[0].HouseholdId);
    }

    [Fact]
    public async Task Duplicate_exchange_does_not_disturb_a_claimed_link()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-claimed" };
        var service = Build(db, clock, ring);

        // Exchange + claim.
        await service.HandleTokenExchangeAsync("code-1");
        var timeMs = clock.UtcNow.ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(HmacKey, timeMs, "acct-claimed");
        Assert.Equal(ClaimResult.Claimed, await service.CompleteLinkAsync(HouseholdId, nonce, timeMs, "wd:user", default));

        // A later exchange for the SAME account creates a new UNCLAIMED link and
        // leaves the CLAIMED one (owned by the household) untouched.
        clock.Advance(TimeSpan.FromMinutes(1));
        await service.HandleTokenExchangeAsync("code-2");

        var links = db.RingAccountLinks.Where(l => l.RingAccountId == "acct-claimed").ToList();
        Assert.Equal(2, links.Count);
        Assert.Equal(1, links.Count(l => l.ClaimStatus == ClaimStatus.Claimed && l.HouseholdId == HouseholdId));
        Assert.Equal(1, links.Count(l => l.ClaimStatus == ClaimStatus.Unclaimed && l.HouseholdId == null));
    }

    [Fact]
    public async Task Expired_unclaimed_token_is_cleaned_and_cannot_claim()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-exp" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync("auth-code");

        // Advance past the ~15-minute unclaimed TTL and run cleanup.
        clock.Advance(AccountLinkingService.UnclaimedTtl + TimeSpan.FromMinutes(1));
        var removed = await service.CleanupExpiredUnclaimedAsync();
        Assert.Equal(1, removed);

        // A nonce for that account now matches nothing (the token is gone).
        var timeMs = clock.UtcNow.ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(HmacKey, timeMs, "acct-exp");
        Assert.Equal(ClaimResult.NoMatch, await service.CompleteLinkAsync(HouseholdId, nonce, timeMs, "wd:user", default));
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
        await service.HandleTokenExchangeAsync("auth-code");

        var timeMs = clock.UtcNow.ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(HmacKey, timeMs, "acct-1");

        var result = await service.CompleteLinkAsync(HouseholdId, nonce, timeMs, "wd:user", default);
        Assert.Equal(ClaimResult.Claimed, result);

        var link = db.RingAccountLinks.Single();
        Assert.Equal(ClaimStatus.Claimed, link.ClaimStatus);
        Assert.Equal(HouseholdId, link.HouseholdId); // household assigned on claim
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
        await service.HandleTokenExchangeAsync("auth-code");

        // time 20 minutes ago -> outside the 10-minute window.
        var staleMs = clock.UtcNow.AddMinutes(-20).ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(HmacKey, staleMs, "acct-1");

        var result = await service.CompleteLinkAsync(HouseholdId, nonce, staleMs, "wd:user", default);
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
        await service.HandleTokenExchangeAsync("auth-code");

        var timeMs = clock.UtcNow.ToUnixTimeMilliseconds();
        // Nonce computed for a DIFFERENT account id -> no unclaimed token matches.
        var wrongNonce = AccountLinkingService.ComputeNonce(HmacKey, timeMs, "other-account");

        var result = await service.CompleteLinkAsync(HouseholdId, wrongNonce, timeMs, "wd:user", default);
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
        await service.HandleTokenExchangeAsync("auth-code");

        var timeMs = clock.UtcNow.ToUnixTimeMilliseconds();
        var nonce = AccountLinkingService.ComputeNonce(HmacKey, timeMs, "acct-1");

        Assert.Equal(ClaimResult.Claimed, await service.CompleteLinkAsync(HouseholdId, nonce, timeMs, "wd:user", default));
        // The token is now CLAIMED, so FindAllUnclaimed excludes it -> replay fails.
        Assert.Equal(ClaimResult.NoMatch, await service.CompleteLinkAsync(HouseholdId, nonce, timeMs, "wd:user", default));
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
        await service.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();

        clock.Advance(TimeSpan.FromHours(2)); // past expiry -> refresh attempted
        ring.FailRefresh = true;
        // A DEFINITIVE rejection (invalid_grant) is what marks needs_relink.
        ring.RefreshFailure = FakeRingApiClient.RefreshFailureMode.DefinitiveInvalidGrant;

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
        await service.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();
        var beforeVersion = link.TokenVersion;

        clock.Advance(TimeSpan.FromHours(2));
        var token = await service.EnsureValidAccessTokenAsync(link.Id);
        Assert.Equal("access-refreshed", token);

        await using var reread = NewContext(connection);
        var updated = reread.RingAccountLinks.Single(l => l.Id == link.Id);
        Assert.True(updated.TokenVersion > beforeVersion); // version bumped on rotation
    }

    [Fact]
    public async Task Rotated_refresh_token_is_persisted_encrypted()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();

        clock.Advance(TimeSpan.FromHours(2));
        await service.EnsureValidAccessTokenAsync(link.Id);

        // The NEW refresh token (rotated by Ring) is stored encrypted — not the
        // old one, and never in plaintext.
        await using var reread = NewContext(connection);
        var stored = reread.RingAccountLinks.Single(l => l.Id == link.Id);
        var protector = TestTokenProtector.Create();
        var storedRefresh = protector.Unprotect(stored.EncryptedRefreshToken);
        Assert.EndsWith("-rotated", storedRefresh);                       // rotated value
        Assert.NotEqual(storedRefresh, stored.EncryptedRefreshToken);     // stored ciphertext != plaintext
    }

    [Theory]
    [InlineData(FakeRingApiClient.RefreshFailureMode.TransientServerError)]
    [InlineData(FakeRingApiClient.RefreshFailureMode.TransientNetwork)]
    [InlineData(FakeRingApiClient.RefreshFailureMode.TransientTimeout)]
    public async Task Transient_refresh_failure_does_not_mark_needs_relink(
        FakeRingApiClient.RefreshFailureMode mode)
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();

        clock.Advance(TimeSpan.FromHours(2));
        ring.FailRefresh = true;
        ring.RefreshFailure = mode;

        // A transient failure surfaces as TransientLinkException, NOT NeedsRelink.
        await Assert.ThrowsAsync<TransientLinkException>(
            () => service.EnsureValidAccessTokenAsync(link.Id));

        await using var reread = NewContext(connection);
        Assert.False(reread.RingAccountLinks.Single(l => l.Id == link.Id).NeedsRelink);
    }

    [Fact]
    public async Task Configuration_406_refresh_failure_is_not_transient_and_not_needs_relink()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();

        clock.Advance(TimeSpan.FromHours(2)); // expired -> refresh attempted
        ring.FailRefresh = true;
        ring.RefreshFailure = FakeRingApiClient.RefreshFailureMode.ConfigurationNotAcceptable;

        // A 406 surfaces as a distinct ConfigurationLinkException (NOT transient,
        // NOT needs_relink) carrying the safe OAuth diagnostics.
        var ex = await Assert.ThrowsAsync<ConfigurationLinkException>(
            () => service.EnsureValidAccessTokenAsync(link.Id));
        Assert.Equal(406, ex.StatusCode);
        Assert.Equal("not_acceptable", ex.OAuthError);
        Assert.Equal("Accept header not supported", ex.OAuthErrorDescription);

        await using var reread = NewContext(connection);
        Assert.False(reread.RingAccountLinks.Single(l => l.Id == link.Id).NeedsRelink); // link left healthy
    }

    [Fact]
    public async Task Definitive_401_refresh_rejection_marks_needs_relink()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();

        clock.Advance(TimeSpan.FromHours(2));
        ring.FailRefresh = true;
        ring.RefreshFailure = FakeRingApiClient.RefreshFailureMode.DefinitiveUnauthorized;

        await Assert.ThrowsAsync<NeedsRelinkException>(
            () => service.EnsureValidAccessTokenAsync(link.Id));

        await using var reread = NewContext(connection);
        Assert.True(reread.RingAccountLinks.Single(l => l.Id == link.Id).NeedsRelink);
    }

    [Fact]
    public async Task Incorrectly_marked_link_recovers_on_explicit_refresh()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();

        // Simulate a link that was WRONGLY marked needs_relink (e.g. by an earlier
        // transient blip) while the refresh token is still perfectly usable.
        link.NeedsRelink = true;
        db.SaveChanges();

        // An explicit recovery refresh succeeds and clears needs_relink; Ring did
        // NOT reject the refresh token, so no relinking is required.
        var token = await service.RecoverAndRefreshAsync(link.Id);
        Assert.Equal("access-refreshed", token);

        await using var reread = NewContext(connection);
        Assert.False(reread.RingAccountLinks.Single(l => l.Id == link.Id).NeedsRelink);
    }

    [Fact]
    public async Task Recovery_keeps_needs_relink_when_refresh_is_definitively_rejected()
    {
        var (connection, db) = SqliteDbContextFactory.Create();
        using var _ = connection; using var __ = db;
        SeedHousehold(db);
        var clock = new FakeClock(DateTimeOffset.Parse("2026-12-15T00:00:00Z"));
        var ring = new FakeRingApiClient(clock) { AccountId = "acct-1" };
        var service = Build(db, clock, ring);
        await service.HandleTokenExchangeAsync("auth-code");
        var link = db.RingAccountLinks.Single();
        link.NeedsRelink = true;
        db.SaveChanges();

        ring.FailRefresh = true;
        ring.RefreshFailure = FakeRingApiClient.RefreshFailureMode.DefinitiveInvalidGrant;

        // The refresh token really is dead: recovery keeps needs_relink and throws.
        await Assert.ThrowsAsync<NeedsRelinkException>(() => service.RecoverAndRefreshAsync(link.Id));

        await using var reread = NewContext(connection);
        Assert.True(reread.RingAccountLinks.Single(l => l.Id == link.Id).NeedsRelink);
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
