namespace Watchdog.Core.Domain;

/// <summary>
/// A single-use 6-digit confirmation code for self-service account deletion,
/// emailed to the account address as a recent-reauthentication step on top of
/// the signed-in session and the typed DELETE confirmation. Only a salted
/// SHA-256 hash is stored; the code expires in 15 minutes and dies after a
/// small number of failed attempts, mirroring the sign-in code posture.
/// </summary>
public class AccountDeletionCode
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid HouseholdId { get; set; }

    /// <summary>Lowercase hex SHA-256 of "{id}:{userId}:{code}". Never the raw code.</summary>
    public string CodeHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}

/// <summary>
/// Minimal non-identifying tombstone left after an account deletion: when it
/// happened and rough row counts only. No email, user id, household id, device
/// name, or any other identifier is retained.
/// </summary>
public class AccountDeletionAudit
{
    public Guid Id { get; set; }
    public DateTimeOffset DeletedAt { get; set; }
    public int DeviceCount { get; set; }
    public int AlertCount { get; set; }
    public int MediaCount { get; set; }
}
