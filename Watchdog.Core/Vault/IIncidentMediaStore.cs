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

    /// <summary>
    /// Opens one ready item for the owning household, streaming from object
    /// storage when configured there or from bytea otherwise. Supports a
    /// single byte range for video seeking. Null outside the household or
    /// when the item is not ready/has no stored bytes.
    /// </summary>
    Task<VaultMediaReadResult?> OpenReadAsync(
        Guid householdId, Guid mediaId, VaultMediaRange? range = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Idempotent, resumable backfill: copies up to batchSize ready bytea
    /// rows into object storage (deterministic keys, SHA-256 checked against
    /// the stored hash when present), then nulls Data. No-op when object
    /// storage is not configured. Safe to run repeatedly; a crash between
    /// upload and DB update simply re-uploads the same key next run.
    /// Returns rows migrated.
    /// </summary>
    Task<int> BackfillObjectStorageAsync(
        int batchSize, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Owner-only purge of every existing Vault snapshot/clip for one
    /// household: deletes DB bytea and object-storage objects in bounded
    /// batches and marks rows unavailable/retention_expired. Account,
    /// devices, alerts, and incident timelines are preserved. Requires the
    /// exact typed confirmation "DELETE MEDIA".
    /// </summary>
    Task<VaultMediaPurgeResult> PurgeAllForHouseholdAsync(
        Guid userId, Guid householdId, string? confirmation,
        DateTimeOffset now, CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

public enum VaultMediaPurgeOutcome
{
    Purged,
    NotOwner,
    InvalidConfirmation,
    /// <summary>Some objects could not be deleted; those rows stay Ready for retry.</summary>
    PartialFailure,
}

public sealed record VaultMediaPurgeResult(
    VaultMediaPurgeOutcome Outcome, int PurgedCount, int FailedCount);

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
