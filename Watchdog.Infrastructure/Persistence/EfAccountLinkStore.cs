using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IAccountLinkStore"/> (one-way flow).</summary>
public sealed class EfAccountLinkStore : IAccountLinkStore
{
    private readonly WatchdogDbContext _db;

    public EfAccountLinkStore(WatchdogDbContext db) => _db = db;

    public async Task AddLinkAsync(RingAccountLink link, CancellationToken cancellationToken = default)
    {
        _db.RingAccountLinks.Add(link);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RingAccountLink>> FindAllUnclaimedAsync(
        CancellationToken cancellationToken = default)
    {
        // status = UNCLAIMED only (Ring FAQ Q2): do not add other predicates.
        return await _db.RingAccountLinks
            .Where(l => l.ClaimStatus == ClaimStatus.Unclaimed)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RingAccountLink>> FindUnclaimedByAccountAsync(
        string ringAccountId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ringAccountId))
        {
            return Array.Empty<RingAccountLink>();
        }
        return await _db.RingAccountLinks
            .Where(l => l.ClaimStatus == ClaimStatus.Unclaimed && l.RingAccountId == ringAccountId)
            .ToListAsync(cancellationToken);
    }

    public Task<RingAccountLink?> FindLinkByHouseholdAsync(
        Guid householdId, CancellationToken cancellationToken = default) =>
        _db.RingAccountLinks.FirstOrDefaultAsync(l => l.HouseholdId == householdId, cancellationToken);

    public Task<RingAccountLink?> FindLinkByIdAsync(
        Guid linkId, CancellationToken cancellationToken = default) =>
        _db.RingAccountLinks.FirstOrDefaultAsync(l => l.Id == linkId, cancellationToken);

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The optimistic-concurrency token (token_version) lost the race.
            throw new ConcurrencyConflictException(
                "Account link was updated concurrently; this writer lost the race.");
        }
    }

    public async Task<int> DeleteExpiredUnclaimedAsync(
        DateTimeOffset olderThan, CancellationToken cancellationToken = default)
    {
        // Filter server-side by status; compare the timestamp in memory so the
        // query translates on both Npgsql and SQLite (SQLite cannot translate a
        // DateTimeOffset comparison in SQL).
        var candidates = await _db.RingAccountLinks
            .Where(l => l.ClaimStatus == ClaimStatus.Unclaimed)
            .ToListAsync(cancellationToken);
        var expired = candidates
            .Where(l => l.UnclaimedCreatedAt is not null && l.UnclaimedCreatedAt.Value < olderThan)
            .ToList();
        if (expired.Count == 0)
        {
            return 0;
        }
        _db.RingAccountLinks.RemoveRange(expired);
        await _db.SaveChangesAsync(cancellationToken);
        return expired.Count;
    }
}
