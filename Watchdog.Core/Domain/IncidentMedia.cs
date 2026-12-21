namespace Watchdog.Core.Domain;

/// <summary>Lifecycle of one Vault media item.</summary>
public enum IncidentMediaStatus
{
    Pending = 0,
    Ready = 1,
    Unavailable = 2,
}

/// <summary>
/// One snapshot or clip attached to an incident group/device. Bytes are stored
/// in the database for staging (bytea on PostgreSQL) with configured size caps
/// and retention; production should move <see cref="Data"/> to object storage
/// behind the same store contract. Ring tokens and pre-signed URLs are never
/// stored here.
/// </summary>
public class IncidentMedia
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid GroupId { get; set; }
    public Guid AlertId { get; set; }
    public Guid DeviceId { get; set; }
    public MediaKind Kind { get; set; }
    public IncidentMediaStatus Status { get; set; } = IncidentMediaStatus.Pending;

    /// <summary>Safe reason category when unavailable (never a Ring payload/URL).</summary>
    public string? UnavailableReason { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string? SubType { get; set; }
    public DateTimeOffset EventAt { get; set; }

    /// <summary>Exact Ring request start. Retries keep this unchanged.</summary>
    public DateTimeOffset RequestedStartAt { get; set; }
    public int? RequestedDurationMs { get; set; }

    public string? ContentType { get; set; }
    public string? FileName { get; set; }
    public long? SizeBytes { get; set; }
    public string? Sha256 { get; set; }
    public byte[]? Data { get; set; }
    public DateTimeOffset? MediaTimestampAt { get; set; }
    public long? MediaDurationMs { get; set; }
    public string? MediaOrigin { get; set; }

    public int AttemptCount { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset DeadlineAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? FetchedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }

    public Household? Household { get; set; }
    public Alert? Alert { get; set; }
    public Device? Device { get; set; }
}
