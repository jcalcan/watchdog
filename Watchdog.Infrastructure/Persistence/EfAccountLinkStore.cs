using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Core.Linking;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IAccountLinkStore"/>.</summary>
public sealed class EfAccountLinkStore : IAccountLinkStore
{
    private readonly WatchdogDbContext _db;

    public EfAccountLinkStore(WatchdogDbContext db) => _db = db;

    public async Task SaveLinkStateAsync(
        Guid householdId, string state, DateTimeOffset createdAt, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        _db.RingLinkStates.Add(new RingLinkState
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            State = state,
            CreatedAt = createdAt,
            ExpiresAt = expiresAt,
        });
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<Guid?> ConsumeLinkStateAsync(
        string state, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(state))
        {
            return null;
        }

        var entry = await _db.RingLinkStates
            .FirstOrDefaultAsync(s => s.State == state, cancellationToken);

        if (entry is null || entry.ConsumedAt is not null || entry.ExpiresAt <= now)
        {
            return null;
        }

        entry.ConsumedAt = now;
        await _db.SaveChangesAsync(cancellationToken);
        return entry.HouseholdId;
    }

    public async Task<RingAccountLink?> FindLinkByHouseholdAsync(
        Guid householdId, CancellationToken cancellationToken = default)
    {
        return await _db.RingAccountLinks
            .FirstOrDefaultAsync(l => l.HouseholdId == householdId, cancellationToken);
    }

    public async Task<RingAccountLink?> FindLinkByIdAsync(
        Guid linkId, CancellationToken cancellationToken = default)
    {
        return await _db.RingAccountLinks
            .FirstOrDefaultAsync(l => l.Id == linkId, cancellationToken);
    }

    public async Task UpsertLinkAsync(RingAccountLink link, CancellationToken cancellationToken = default)
    {
        var tracked = await _db.RingAccountLinks
            .FirstOrDefaultAsync(l => l.Id == link.Id, cancellationToken);
        if (tracked is null)
        {
            _db.RingAccountLinks.Add(link);
        }
        // If already tracked, the caller mutated the tracked instance; nothing to add.
        await _db.SaveChangesAsync(cancellationToken);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _db.SaveChangesAsync(cancellationToken);
}
