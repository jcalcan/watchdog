using System.Security.Cryptography;
using Watchdog.Core.Abstractions;
using Watchdog.Core.Accounts;
using Watchdog.Core.Domain;

namespace Watchdog.Core.Caregivers;

public interface ICaregiverStore
{
    Task AddInviteAsync(CaregiverInvite invite, CaregiverAudit audit, CancellationToken ct = default);
    Task<CaregiverInvite?> FindInviteByHashAsync(string codeHash, CancellationToken ct = default);
    Task<CaregiverInvite?> FindInviteByIdAsync(Guid householdId, Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<CaregiverInvite>> ListInvitesAsync(Guid householdId, CancellationToken ct = default);
    Task<bool> RevokeInviteAsync(Guid householdId, Guid id, CaregiverAudit audit, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Atomically accepts invite and upserts caregiver membership. Null if spent/revoked/expired/wrong email.</summary>
    Task<CaregiverInvite?> TryAcceptInviteAsync(Guid inviteId, string email, Guid userId, DateTimeOffset now, CancellationToken ct = default);

    Task<HouseholdMember?> GetMembershipAsync(Guid userId, Guid householdId, CancellationToken ct = default);
    Task<IReadOnlyList<(HouseholdMember Member, string Email)>> ListCaregiversAsync(Guid householdId, CancellationToken ct = default);
    Task<IReadOnlyList<(HouseholdMember Member, string OwnerEmail)>> ListMembershipsForUserAsync(Guid userId, CancellationToken ct = default);
    Task<bool> UpdatePermissionsAsync(Guid householdId, Guid memberId, CaregiverPermissions permissions, CaregiverAudit audit, CancellationToken ct = default);
    /// <summary>Revokes membership and all sessions of that user in household, immediately.</summary>
    Task<bool> RevokeAccessAsync(Guid householdId, Guid memberId, CaregiverAudit audit, DateTimeOffset now, CancellationToken ct = default);
    Task<IReadOnlyList<CaregiverAudit>> ListAuditAsync(Guid householdId, int limit, CancellationToken ct = default);
    Task<string?> FindUserEmailAsync(Guid userId, CancellationToken ct = default);
}

public enum CreateCaregiverInviteOutcome { Created, InvalidEmail, AlreadyInvited, AlreadyMember, SelfInvite }
public sealed record CreateCaregiverInviteResult(
    CreateCaregiverInviteOutcome Outcome, CaregiverInvite? Invite, string? RawCode);

public sealed class CaregiverService
{
    public const int InviteLifetimeDays = 14;
    public const int MaxCaregivers = 10;

    private readonly ICaregiverStore _store;
    private readonly IClock _clock;

    public CaregiverService(ICaregiverStore store, IClock clock)
    {
        _store = store;
        _clock = clock;
    }

    public async Task<CreateCaregiverInviteResult> CreateInviteAsync(
        Guid householdId, Guid ownerUserId, string ownerEmail, string? rawEmail,
        CaregiverPermissions permissions, CancellationToken ct = default)
    {
        var email = IdentityService.Normalize(rawEmail);
        if (email.Length == 0 || !email.Contains('@') || email.Length > 320)
            return new(CreateCaregiverInviteOutcome.InvalidEmail, null, null);
        if (email == IdentityService.Normalize(ownerEmail))
            return new(CreateCaregiverInviteOutcome.SelfInvite, null, null);

        var now = _clock.UtcNow;
        var invites = await _store.ListInvitesAsync(householdId, ct);
        if (invites.Any(i => i.Email == email && i.IsActiveAt(now)))
            return new(CreateCaregiverInviteOutcome.AlreadyInvited, null, null);
        var caregivers = await _store.ListCaregiversAsync(householdId, ct);
        if (caregivers.Any(c => c.Email == email && c.Member.RevokedAt is null))
            return new(CreateCaregiverInviteOutcome.AlreadyMember, null, null);

        var rawCode = "care_" + GenerateToken();
        var invite = new CaregiverInvite
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            Email = email,
            CodeHash = IdentityService.Sha256Hex(rawCode),
            CreatedByUserId = ownerUserId,
            CreatedByEmail = IdentityService.Normalize(ownerEmail),
            CanViewAlerts = permissions.CanViewAlerts,
            CanViewHealth = permissions.CanViewHealth,
            CanViewVault = permissions.CanViewVault,
            CanReceiveAlerts = permissions.CanReceiveAlerts,
            CreatedAt = now,
            ExpiresAt = now.AddDays(InviteLifetimeDays),
        };
        await _store.AddInviteAsync(invite, Audit(householdId, ownerUserId, ownerEmail, "invite_created", email, now), ct);
        return new(CreateCaregiverInviteOutcome.Created, invite, rawCode);
    }

    public async Task<CaregiverInvite?> ValidateInviteAsync(string email, string? rawCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawCode)) return null;
        var invite = await _store.FindInviteByHashAsync(IdentityService.Sha256Hex(rawCode.Trim()), ct);
        return invite is not null
            && invite.Email == IdentityService.Normalize(email)
            && invite.IsActiveAt(_clock.UtcNow) ? invite : null;
    }

    public CaregiverAudit Audit(Guid householdId, Guid actorUserId, string actorEmail, string action, string targetEmail, DateTimeOffset? now = null) => new()
    {
        Id = Guid.NewGuid(),
        HouseholdId = householdId,
        ActorUserId = actorUserId,
        ActorEmail = IdentityService.Normalize(actorEmail),
        Action = action,
        TargetEmail = IdentityService.Normalize(targetEmail),
        CreatedAt = now ?? _clock.UtcNow,
    };

    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
