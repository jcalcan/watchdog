using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Accounts;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IIdentityStore"/>.</summary>
public sealed class EfIdentityStore : IIdentityStore
{
    private readonly WatchdogDbContext _db;
    public EfIdentityStore(WatchdogDbContext db) => _db = db;

    public async Task AddMagicLinkAsync(MagicLinkToken token, CancellationToken cancellationToken = default)
    {
        _db.MagicLinkTokens.Add(token);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public Task<MagicLinkToken?> FindMagicLinkByHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        _db.MagicLinkTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    public async Task ConsumeMagicLinkAsync(MagicLinkToken token, DateTimeOffset consumedAt, CancellationToken cancellationToken = default)
    {
        token.ConsumedAt = consumedAt;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<MagicLinkToken>> FindUnconsumedMagicLinksByEmailAsync(
        string email, CancellationToken cancellationToken = default) =>
        await _db.MagicLinkTokens
            .Where(t => t.Email == email && t.ConsumedAt == null)
            .ToListAsync(cancellationToken);

    public async Task RecordCodeAttemptsAsync(
        IReadOnlyList<MagicLinkToken> tokens, CancellationToken cancellationToken = default)
    {
        // Tokens are tracked entities from the lookup above; their CodeAttempts
        // increments were applied by the caller.
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> CountRecentMagicLinksAsync(string email, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        // Filter server-side on the equality predicate; compare the timestamp in
        // memory so the query translates on both Npgsql and SQLite (SQLite cannot
        // translate a DateTimeOffset comparison).
        var rows = await _db.MagicLinkTokens
            .Where(t => t.Email == email)
            .Select(t => t.CreatedAt)
            .ToListAsync(cancellationToken);
        return rows.Count(createdAt => createdAt >= since);
    }

    public Task<User?> FindUserByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default) =>
        _db.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail, cancellationToken);

    public async Task<Household?> FindOwnedHouseholdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        // Filter server-side; order in memory so SQLite (tests) does not choke on
        // ORDER BY over DateTimeOffset. A user owns at most one household in Week 1.
        var memberships = await _db.HouseholdMembers
            .Where(m => m.UserId == userId && m.Role == HouseholdRole.Owner)
            .ToListAsync(cancellationToken);
        var membership = memberships.OrderBy(m => m.CreatedAt).FirstOrDefault();
        if (membership is null)
        {
            return null;
        }
        return await _db.Households.FirstOrDefaultAsync(h => h.Id == membership.HouseholdId, cancellationToken);
    }

    public async Task<(User User, Household Household)> CreateUserWithHouseholdAsync(
        string normalizedEmail, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = normalizedEmail,
            CreatedAt = now,
        };
        var household = new Household
        {
            Id = Guid.NewGuid(),
            CreatedAt = now,
        };
        var membership = new HouseholdMember
        {
            Id = Guid.NewGuid(),
            HouseholdId = household.Id,
            UserId = user.Id,
            Role = HouseholdRole.Owner,
            CreatedAt = now,
        };

        _db.Users.Add(user);
        _db.Households.Add(household);
        _db.HouseholdMembers.Add(membership);
        // One SaveChanges == one transaction: user + household + membership commit together.
        await _db.SaveChangesAsync(cancellationToken);
        return (user, household);
    }

    public async Task TouchLastSignInAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is not null)
        {
            user.LastSignInAt = now;
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task AddSessionAsync(UserSession session, CancellationToken cancellationToken = default)
    {
        _db.UserSessions.Add(session);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public Task<UserSession?> FindSessionByHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        _db.UserSessions.FirstOrDefaultAsync(s => s.TokenHash == tokenHash, cancellationToken);

    public async Task RevokeSessionAsync(UserSession session, DateTimeOffset revokedAt, CancellationToken cancellationToken = default)
    {
        var tracked = await _db.UserSessions.FirstOrDefaultAsync(s => s.Id == session.Id, cancellationToken);
        if (tracked is not null)
        {
            tracked.RevokedAt = revokedAt;
            await _db.SaveChangesAsync(cancellationToken);
        }
    }
}
