namespace Watchdog.Core.Domain;

/// <summary>Owner-controlled view permissions for a caregiver membership/invite.</summary>
public sealed record CaregiverPermissions(
    bool CanViewAlerts, bool CanViewHealth, bool CanViewVault, bool CanReceiveAlerts)
{
    public static CaregiverPermissions Default => new(true, true, false, false);
    public static CaregiverPermissions Owner => new(true, true, true, true);
}

/// <summary>
/// Single-use, email-bound caregiver invite created by a household owner.
/// Only the SHA-256 hash of the raw code is stored; raw code shown once.
/// Explicit owner consent is the act of creating/sharing this invite.
/// </summary>
public class CaregiverInvite
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string CodeHash { get; set; } = string.Empty;
    public Guid CreatedByUserId { get; set; }
    public string CreatedByEmail { get; set; } = string.Empty;
    public bool CanViewAlerts { get; set; } = true;
    public bool CanViewHealth { get; set; } = true;
    public bool CanViewVault { get; set; }
    public bool CanReceiveAlerts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public Guid? AcceptedUserId { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }

    public CaregiverPermissions Permissions =>
        new(CanViewAlerts, CanViewHealth, CanViewVault, CanReceiveAlerts);

    public bool IsActiveAt(DateTimeOffset now) =>
        AcceptedAt is null && RevokedAt is null && ExpiresAt > now;

    public string StatusAt(DateTimeOffset now) =>
        AcceptedAt is not null ? "accepted"
        : RevokedAt is not null ? "revoked"
        : ExpiresAt <= now ? "expired"
        : "pending";
}

/// <summary>Audit row for caregiver invite/accept/revoke/permission changes.</summary>
public class CaregiverAudit
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid ActorUserId { get; set; }
    public string ActorEmail { get; set; } = string.Empty;
    /// <summary>invite_created | invite_revoked | invite_accepted | access_revoked | permissions_changed</summary>
    public string Action { get; set; } = string.Empty;
    public string TargetEmail { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}
