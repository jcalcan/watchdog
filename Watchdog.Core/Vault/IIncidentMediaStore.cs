using Watchdog.Core.Domain;

namespace Watchdog.Core.Vault;

/// <summary>Persistence for Vault media jobs and stored bytes.</summary>
public interface IIncidentMediaStore
{
    /// <summary>
    /// Ensures snapshot+clip rows for one camera alert. Unique on
    /// (group, device, kind), so duplicate webhooks/outbox retries and later
    /// alerts from the same device in the same incident create no duplicates.
    /// </summary>
    Task EnsureForAlertAsync(
        Guid householdId, Guid groupId, Guid alertId, Guid deviceId,
        string eventType, string? subType, DateTimeOffset eventAt,
        DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Backfill/retry for an existing incident: creates missing rows and resets
    /// unavailable rows to pending. Ready rows are untouched. Returns rows
    /// created or reset. Household-scoped; unknown group returns 0.
    /// </summary>
    Task<int> EnsureForIncidentAsync(
        Guid householdId, Guid groupId, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IncidentMedia>> GetDueAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default);

    Task<IncidentMedia?> GetByIdAsync(
        Guid householdId, Guid mediaId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Metadata for one incident WITHOUT stored bytes. Export uses this list
    /// then fetches each ready item one at a time via GetByIdAsync, so a
    /// report never holds every clip in memory at once.
    /// </summary>
    Task<IReadOnlyList<IncidentMediaMetadata>> GetMetadataForIncidentAsync(
        Guid householdId, Guid groupId, CancellationToken cancellationToken = default);

    /// <summary>Expires stored bytes past retention; metadata/status history remains.</summary>
    Task<int> ExpireRetainedBytesAsync(
        DateTimeOffset now, CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Incident media row without the stored bytea/blob payload.</summary>
public sealed record IncidentMediaMetadata(
    Guid Id,
    MediaKind Kind,
    IncidentMediaStatus Status,
    string? UnavailableReason,
    DateTimeOffset EventAt,
    string? ContentType,
    string? FileName,
    long? SizeBytes,
    string? Sha256);
