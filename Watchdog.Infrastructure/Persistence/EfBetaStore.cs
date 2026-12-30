using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Beta;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IBetaStore"/>.</summary>
public sealed class EfBetaStore : IBetaStore
{
    private readonly WatchdogDbContext _db;
    public EfBetaStore(WatchdogDbContext db) => _db = db;

    public async Task AddInviteAsync(BetaInvite invite, CancellationToken ct = default)
    {
        _db.BetaInvites.Add(invite);
        await _db.SaveChangesAsync(ct);
    }

    public Task<BetaInvite?> FindInviteByHashAsync(string codeHash, CancellationToken ct = default) =>
        _db.BetaInvites.FirstOrDefaultAsync(i => i.CodeHash == codeHash, ct);

    public Task<BetaInvite?> FindInviteByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.BetaInvites.FirstOrDefaultAsync(i => i.Id == id, ct);

    public async Task<IReadOnlyList<BetaInvite>> ListInvitesAsync(CancellationToken ct = default)
    {
        // Order in memory: SQLite (tests) cannot ORDER BY DateTimeOffset.
        var rows = await _db.BetaInvites.AsNoTracking().ToListAsync(ct);
        return rows.OrderByDescending(i => i.CreatedAt).ToList();
    }

    public async Task SaveInviteAsync(BetaInvite invite, CancellationToken ct = default)
    {
        var tracked = await _db.BetaInvites.FirstOrDefaultAsync(i => i.Id == invite.Id, ct);
        if (tracked is null) return;
        tracked.RevokedAt = invite.RevokedAt;
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> TryRedeemInviteAsync(
        Guid inviteId, string email, DateTimeOffset now, CancellationToken ct = default)
    {
        // Conditional update: exactly one concurrent sign-in can spend it.
        // Expiry compared in memory after the conditional claim on the
        // redeemed/revoked flags, so this translates on Npgsql and SQLite.
        var invite = await _db.BetaInvites.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == inviteId, ct);
        if (invite is null || invite.Email != email || !invite.IsActiveAt(now))
        {
            return false;
        }
        var updated = await _db.BetaInvites
            .Where(i => i.Id == inviteId && i.RedeemedAt == null && i.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.RedeemedAt, now), ct);
        return updated == 1;
    }

    public async Task AttachRedemptionAsync(
        Guid inviteId, Guid userId, Guid householdId, CancellationToken ct = default)
    {
        await _db.BetaInvites
            .Where(i => i.Id == inviteId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.RedeemedUserId, userId)
                .SetProperty(i => i.RedeemedHouseholdId, householdId), ct);
    }

    public async Task<string?> FindUserEmailAsync(Guid userId, CancellationToken ct = default) =>
        await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.Email)
            .FirstOrDefaultAsync(ct);

    public async Task AddFeedbackAsync(BetaFeedback feedback, CancellationToken ct = default)
    {
        _db.BetaFeedback.Add(feedback);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<BetaFeedback>> ListFeedbackAsync(
        int limit, CancellationToken ct = default)
    {
        var rows = await _db.BetaFeedback.AsNoTracking().ToListAsync(ct);
        return rows.OrderByDescending(f => f.CreatedAt).Take(limit).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, string>> UserEmailsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        if (userIds.Count == 0) return new Dictionary<Guid, string>();
        return await _db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Email, ct);
    }
}
