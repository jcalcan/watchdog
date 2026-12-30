using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Caregivers;
using Watchdog.Core.Domain;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="ICaregiverStore"/>.</summary>
public sealed class EfCaregiverStore : ICaregiverStore
{
    private readonly WatchdogDbContext _db;
    public EfCaregiverStore(WatchdogDbContext db) => _db = db;

    public async Task AddInviteAsync(CaregiverInvite invite, CaregiverAudit audit, CancellationToken ct = default)
    {
        _db.CaregiverInvites.Add(invite);
        _db.CaregiverAudits.Add(audit);
        await _db.SaveChangesAsync(ct);
    }

    public Task<CaregiverInvite?> FindInviteByHashAsync(string codeHash, CancellationToken ct = default) =>
        _db.CaregiverInvites.FirstOrDefaultAsync(i => i.CodeHash == codeHash, ct);

    public Task<CaregiverInvite?> FindInviteByIdAsync(Guid householdId, Guid id, CancellationToken ct = default) =>
        _db.CaregiverInvites.FirstOrDefaultAsync(i => i.HouseholdId == householdId && i.Id == id, ct);

    public async Task<IReadOnlyList<CaregiverInvite>> ListInvitesAsync(Guid householdId, CancellationToken ct = default)
    {
        var rows = await _db.CaregiverInvites.AsNoTracking()
            .Where(i => i.HouseholdId == householdId).ToListAsync(ct);
        return rows.OrderByDescending(i => i.CreatedAt).ToList();
    }

    public async Task<bool> RevokeInviteAsync(Guid householdId, Guid id, CaregiverAudit audit, DateTimeOffset now, CancellationToken ct = default)
    {
        var updated = await _db.CaregiverInvites
            .Where(i => i.HouseholdId == householdId && i.Id == id && i.AcceptedAt == null && i.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.RevokedAt, now), ct);
        if (updated != 1) return false;
        _db.CaregiverAudits.Add(audit);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<CaregiverInvite?> TryAcceptInviteAsync(
        Guid inviteId, string email, Guid userId, DateTimeOffset now, CancellationToken ct = default)
    {
        var invite = await _db.CaregiverInvites.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == inviteId, ct);
        if (invite is null || invite.Email != email || !invite.IsActiveAt(now)) return null;

        // Conditional update: exactly one concurrent sign-in can spend it.
        var updated = await _db.CaregiverInvites
            .Where(i => i.Id == inviteId && i.AcceptedAt == null && i.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.AcceptedAt, now)
                .SetProperty(i => i.AcceptedUserId, userId), ct);
        if (updated != 1) return null;

        var member = await _db.HouseholdMembers.FirstOrDefaultAsync(
            m => m.HouseholdId == invite.HouseholdId && m.UserId == userId, ct);
        if (member is null)
        {
            member = new HouseholdMember
            {
                Id = Guid.NewGuid(),
                HouseholdId = invite.HouseholdId,
                UserId = userId,
                Role = HouseholdRole.Caregiver,
                CreatedAt = now,
            };
            _db.HouseholdMembers.Add(member);
        }
        // Never downgrade an owner who somehow accepts an invite to own home.
        if (member.Role != HouseholdRole.Owner)
        {
            member.Role = HouseholdRole.Caregiver;
            member.CanViewAlerts = invite.CanViewAlerts;
            member.CanViewHealth = invite.CanViewHealth;
            member.CanViewVault = invite.CanViewVault;
            member.CanReceiveAlerts = invite.CanReceiveAlerts;
            member.RevokedAt = null;
        }
        _db.CaregiverAudits.Add(new CaregiverAudit
        {
            Id = Guid.NewGuid(),
            HouseholdId = invite.HouseholdId,
            ActorUserId = userId,
            ActorEmail = email,
            Action = "invite_accepted",
            TargetEmail = email,
            CreatedAt = now,
        });
        await _db.SaveChangesAsync(ct);
        invite.AcceptedAt = now;
        invite.AcceptedUserId = userId;
        return invite;
    }

    public Task<HouseholdMember?> GetMembershipAsync(Guid userId, Guid householdId, CancellationToken ct = default) =>
        _db.HouseholdMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.UserId == userId && m.HouseholdId == householdId, ct);

    public async Task<IReadOnlyList<(HouseholdMember Member, string Email)>> ListCaregiversAsync(
        Guid householdId, CancellationToken ct = default)
    {
        var rows = await (
            from m in _db.HouseholdMembers.AsNoTracking()
            where m.HouseholdId == householdId && m.Role == HouseholdRole.Caregiver
            join u in _db.Users.AsNoTracking() on m.UserId equals u.Id
            select new { m, u.Email }).ToListAsync(ct);
        return rows.OrderBy(r => r.m.CreatedAt).Select(r => (r.m, r.Email)).ToList();
    }

    public async Task<IReadOnlyList<(HouseholdMember Member, string OwnerEmail)>> ListMembershipsForUserAsync(
        Guid userId, CancellationToken ct = default)
    {
        var members = await _db.HouseholdMembers.AsNoTracking()
            .Where(m => m.UserId == userId && m.RevokedAt == null).ToListAsync(ct);
        var result = new List<(HouseholdMember, string)>();
        foreach (var member in members.OrderBy(m => m.Role).ThenBy(m => m.CreatedAt))
        {
            var ownerEmail = await (
                from m in _db.HouseholdMembers.AsNoTracking()
                where m.HouseholdId == member.HouseholdId && m.Role == HouseholdRole.Owner
                join u in _db.Users.AsNoTracking() on m.UserId equals u.Id
                select u.Email).FirstOrDefaultAsync(ct) ?? string.Empty;
            result.Add((member, ownerEmail));
        }
        return result;
    }

    public async Task<bool> UpdatePermissionsAsync(
        Guid householdId, Guid memberId, CaregiverPermissions permissions, CaregiverAudit audit, CancellationToken ct = default)
    {
        var member = await _db.HouseholdMembers.FirstOrDefaultAsync(
            m => m.HouseholdId == householdId && m.Id == memberId && m.Role == HouseholdRole.Caregiver && m.RevokedAt == null, ct);
        if (member is null) return false;
        member.CanViewAlerts = permissions.CanViewAlerts;
        member.CanViewHealth = permissions.CanViewHealth;
        member.CanViewVault = permissions.CanViewVault;
        member.CanReceiveAlerts = permissions.CanReceiveAlerts;
        _db.CaregiverAudits.Add(audit);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> RevokeAccessAsync(
        Guid householdId, Guid memberId, CaregiverAudit audit, DateTimeOffset now, CancellationToken ct = default)
    {
        var member = await _db.HouseholdMembers.FirstOrDefaultAsync(
            m => m.HouseholdId == householdId && m.Id == memberId && m.Role == HouseholdRole.Caregiver && m.RevokedAt == null, ct);
        if (member is null) return false;
        member.RevokedAt = now;
        // Immediate: kill every live session of this caregiver in this household.
        await _db.UserSessions
            .Where(s => s.UserId == member.UserId && s.HouseholdId == householdId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        _db.CaregiverAudits.Add(audit);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<CaregiverAudit>> ListAuditAsync(Guid householdId, int limit, CancellationToken ct = default)
    {
        var rows = await _db.CaregiverAudits.AsNoTracking()
            .Where(a => a.HouseholdId == householdId).ToListAsync(ct);
        return rows.OrderByDescending(a => a.CreatedAt).Take(Math.Clamp(limit, 1, 200)).ToList();
    }

    public async Task<string?> FindUserEmailAsync(Guid userId, CancellationToken ct = default) =>
        await _db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => u.Email).FirstOrDefaultAsync(ct);
}
