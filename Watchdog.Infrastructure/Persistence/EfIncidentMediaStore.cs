using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Core.Vault;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>
/// EF Core Vault media store. Bytes live in incident_media.data (bytea) by
/// default, or in private S3-compatible object storage when configured;
/// metadata/status/hash always stay in PostgreSQL.
/// </summary>
public sealed class EfIncidentMediaStore : IIncidentMediaStore
{
    private readonly WatchdogDbContext _db;
    private readonly IncidentMediaOptions _options;
    private readonly IVaultMediaObjectStore _objects;
    private readonly VaultObjectStorageOptions _storage;

    public EfIncidentMediaStore(
        WatchdogDbContext db, IncidentMediaOptions options,
        IVaultMediaObjectStore? objects = null,
        VaultObjectStorageOptions? storage = null)
    {
        _db = db;
        _options = options.Normalized();
        _objects = objects ?? new DisabledVaultMediaObjectStore();
        _storage = storage ?? new VaultObjectStorageOptions();
    }

    public async Task EnsureForAlertAsync(
        Guid householdId, Guid groupId, Guid alertId, Guid deviceId,
        string eventType, string? subType, DateTimeOffset eventAt,
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled || !IncidentMediaPolicy.IsCameraEvent(eventType, subType))
        {
            return;
        }
        foreach (var kind in new[] { MediaKind.Snapshot, MediaKind.Clip })
        {
            var exists = await _db.IncidentMedia.AnyAsync(
                m => m.GroupId == groupId && m.DeviceId == deviceId && m.Kind == kind,
                cancellationToken);
            if (!exists)
            {
                _db.IncidentMedia.Add(NewRow(
                    householdId, groupId, alertId, deviceId, kind,
                    eventType, subType, eventAt, now, backfill: false));
            }
        }
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            foreach (var entry in _db.ChangeTracker.Entries<IncidentMedia>()
                         .Where(e => e.State == EntityState.Added))
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    public async Task<int> EnsureForIncidentAsync(
        Guid householdId, Guid groupId, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            return 0;
        }
        var alerts = await (
            from a in _db.Alerts
            where a.HouseholdId == householdId
                  && (a.GroupId == groupId || (a.GroupId == Guid.Empty && a.Id == groupId))
            join e in _db.WebhookEvents on a.WebhookEventId equals e.Id into ej
            from e in ej.DefaultIfEmpty()
            select new
            {
                a.Id, a.DeviceId, a.CreatedAt,
                EventType = e != null ? e.EventType : (a.ReasonCodes ?? string.Empty),
                SubType = e != null ? e.SubType : null,
                EventTimeUtc = e != null ? e.EventTimeUtc : null,
            }).ToListAsync(cancellationToken);
        if (alerts.Count == 0)
        {
            return 0;
        }

        // Metadata only: ready rows in this incident carry clip bytes that
        // must never be materialized just to check what already exists.
        var existing = await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.GroupId == groupId)
            .Select(m => new { m.Id, m.DeviceId, m.Kind, m.Status })
            .ToListAsync(cancellationToken);
        var known = existing
            .Select(m => (m.DeviceId, m.Kind, m.Id, m.Status))
            .ToList();
        var resetIds = new List<Guid>();
        var changed = 0;
        foreach (var alert in alerts
                     .Where(a => IncidentMediaPolicy.IsCameraEvent(a.EventType, a.SubType))
                     .OrderBy(a => a.CreatedAt))
        {
            foreach (var kind in new[] { MediaKind.Snapshot, MediaKind.Clip })
            {
                var row = known.FirstOrDefault(m => m.DeviceId == alert.DeviceId && m.Kind == kind);
                if (row == default)
                {
                    var created = NewRow(
                        householdId, groupId, alert.Id, alert.DeviceId, kind,
                        alert.EventType, alert.SubType,
                        alert.EventTimeUtc ?? alert.CreatedAt, now, backfill: true);
                    _db.IncidentMedia.Add(created);
                    known.Add((alert.DeviceId, kind, created.Id, IncidentMediaStatus.Pending));
                    changed++;
                }
                else if (row.Status == IncidentMediaStatus.Unavailable
                         && !resetIds.Contains(row.Id))
                {
                    // Explicit user retry/backfill gets a fresh bounded window.
                    resetIds.Add(row.Id);
                    changed++;
                }
            }
        }
        if (resetIds.Count > 0)
        {
            var deadline = now.AddMinutes(2);
            await _db.IncidentMedia
                .Where(m => resetIds.Contains(m.Id))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(m => m.Status, IncidentMediaStatus.Pending)
                    .SetProperty(m => m.UnavailableReason, (string?)null)
                    .SetProperty(m => m.AttemptCount, 0)
                    .SetProperty(m => m.NextAttemptAt, now)
                    .SetProperty(m => m.DeadlineAt, deadline)
                    .SetProperty(m => m.UpdatedAt, now),
                    cancellationToken);
            DetachTracked(resetIds);
        }
        if (changed > resetIds.Count)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        return changed;
    }

    public async Task<IReadOnlyList<IncidentMedia>> GetDueAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default)
    {
        // Bounded server-side batch of IDs first; only that batch is loaded
        // as tracked entities for the fetcher to mutate. Pending rows carry
        // no bytes, but an unbounded pending backlog must not load either.
        var take = Math.Clamp(batchSize, 1, 50);
        List<Guid> ids;
        if (_db.Database.IsNpgsql())
        {
            ids = await _db.IncidentMedia.AsNoTracking()
                .Where(m => m.Status == IncidentMediaStatus.Pending && m.NextAttemptAt <= now)
                .OrderBy(m => m.NextAttemptAt)
                .Take(take)
                .Select(m => m.Id)
                .ToListAsync(cancellationToken);
        }
        else
        {
            // SQLite (tests) cannot translate DateTimeOffset comparisons;
            // project ID + timestamp metadata only, never bytes.
            var pending = await _db.IncidentMedia.AsNoTracking()
                .Where(m => m.Status == IncidentMediaStatus.Pending)
                .Select(m => new { m.Id, m.NextAttemptAt })
                .ToListAsync(cancellationToken);
            ids = pending.Where(m => m.NextAttemptAt <= now)
                .OrderBy(m => m.NextAttemptAt).Take(take).Select(m => m.Id).ToList();
        }
        if (ids.Count == 0)
        {
            return Array.Empty<IncidentMedia>();
        }
        var rows = await _db.IncidentMedia
            .Include(m => m.Device)
            .Where(m => ids.Contains(m.Id))
            .ToListAsync(cancellationToken);
        return rows.OrderBy(m => m.NextAttemptAt).ToList();
    }

    public async Task<IncidentMedia?> GetByIdAsync(
        Guid householdId, Guid mediaId, CancellationToken cancellationToken = default) =>
        // Single item only: this is the one path that intentionally loads
        // stored bytes (player/download/export of that one clip/snapshot).
        await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.Id == mediaId)
            .Select(m => new IncidentMedia
            {
                Id = m.Id, HouseholdId = m.HouseholdId, GroupId = m.GroupId,
                AlertId = m.AlertId, DeviceId = m.DeviceId, Kind = m.Kind,
                Status = m.Status, UnavailableReason = m.UnavailableReason,
                EventType = m.EventType, SubType = m.SubType, EventAt = m.EventAt,
                RequestedStartAt = m.RequestedStartAt,
                RequestedDurationMs = m.RequestedDurationMs,
                ContentType = m.ContentType, FileName = m.FileName,
                SizeBytes = m.SizeBytes, Sha256 = m.Sha256, Data = m.Data,
                StorageBackend = m.StorageBackend, ObjectKey = m.ObjectKey,
                MediaTimestampAt = m.MediaTimestampAt,
                MediaDurationMs = m.MediaDurationMs, MediaOrigin = m.MediaOrigin,
                AttemptCount = m.AttemptCount, NextAttemptAt = m.NextAttemptAt,
                DeadlineAt = m.DeadlineAt, CreatedAt = m.CreatedAt,
                UpdatedAt = m.UpdatedAt, FetchedAt = m.FetchedAt,
                ExpiresAt = m.ExpiresAt,
            })
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<IncidentMediaMetadata>> GetMetadataForIncidentAsync(
        Guid householdId, Guid groupId, CancellationToken cancellationToken = default) =>
        (await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.GroupId == groupId)
            .Select(m => new IncidentMediaMetadata(
                m.Id, m.Kind, m.Status, m.UnavailableReason, m.EventAt,
                m.ContentType, m.FileName, m.SizeBytes, m.Sha256))
            .ToListAsync(cancellationToken))
            .OrderBy(m => m.EventAt).ThenBy(m => m.Kind).ToList();

    public async Task<VaultMediaReadResult?> OpenReadAsync(
        Guid householdId, Guid mediaId, VaultMediaRange? range = null,
        CancellationToken cancellationToken = default)
    {
        // Metadata first (no bytes): household isolation is decided here,
        // before any object-storage read is issued.
        var meta = await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.Id == mediaId
                        && m.Status == IncidentMediaStatus.Ready)
            .Select(m => new
            {
                m.GroupId, m.ContentType, m.FileName, m.SizeBytes,
                m.StorageBackend, m.ObjectKey, HasData = m.Data != null,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (meta is null)
        {
            return null;
        }
        if (meta.StorageBackend == "s3" && !string.IsNullOrWhiteSpace(meta.ObjectKey))
        {
            if (!_objects.IsConfigured)
            {
                // Honest failure: bytes exist but this deploy has no bucket
                // configured. Caller surfaces 404/unavailable, never a URL.
                return null;
            }
            var opened = await _objects.OpenReadAsync(meta.ObjectKey, range, cancellationToken);
            return new VaultMediaReadResult
            {
                MediaId = mediaId,
                GroupId = meta.GroupId,
                ContentType = meta.ContentType ?? opened.ContentType,
                FileName = meta.FileName,
                TotalLength = opened.TotalLength ?? meta.SizeBytes,
                Length = opened.Length,
                Range = range,
                Stream = opened.Stream,
            };
        }
        if (!meta.HasData)
        {
            return null;
        }
        var row = await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId && m.Id == mediaId)
            .Select(m => new { m.Data })
            .FirstOrDefaultAsync(cancellationToken);
        if (row?.Data is null)
        {
            return null;
        }
        var data = row.Data;
        long start = 0;
        long length = data.LongLength;
        if (range is not null)
        {
            start = Math.Clamp(range.Start, 0, Math.Max(data.LongLength - 1, 0));
            var end = Math.Min(range.End ?? data.LongLength - 1, data.LongLength - 1);
            length = Math.Max(end - start + 1, 0);
        }
        return new VaultMediaReadResult
        {
            MediaId = mediaId,
            GroupId = meta.GroupId,
            ContentType = meta.ContentType,
            FileName = meta.FileName,
            TotalLength = data.LongLength,
            Length = length,
            Range = range is null ? null : new VaultMediaRange(start, start + length - 1),
            Stream = new MemoryStream(data, (int)start, (int)length, writable: false),
        };
    }

    public async Task<int> BackfillObjectStorageAsync(
        int batchSize, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (!_objects.IsConfigured)
        {
            return 0;
        }
        var take = Math.Clamp(batchSize, 1, 50);
        // IDs only first, then one row's bytes at a time: bounded memory,
        // resumable, and re-runs only see rows still holding bytea.
        var ids = await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.Status == IncidentMediaStatus.Ready && m.Data != null)
            .OrderBy(m => m.Id)
            .Take(take)
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);
        var migrated = 0;
        foreach (var id in ids)
        {
            var row = await _db.IncidentMedia.AsNoTracking()
                .Where(m => m.Id == id && m.Data != null)
                .Select(m => new
                {
                    m.HouseholdId, m.GroupId, m.Kind, m.ContentType,
                    m.Sha256, m.Data,
                })
                .FirstOrDefaultAsync(cancellationToken);
            if (row?.Data is null)
            {
                continue;
            }
            var sha = Convert.ToHexString(SHA256.HashData(row.Data)).ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(row.Sha256)
                && !string.Equals(row.Sha256, sha, StringComparison.OrdinalIgnoreCase))
            {
                // Corrupt/mismatched bytea: leave it in place, never copy
                // unverified bytes over the only copy.
                continue;
            }
            var key = VaultMediaObjectKey.For(
                _storage.NormalizedPrefix, row.HouseholdId, row.GroupId, id, row.Kind);
            await _objects.PutAsync(key, row.Data, row.ContentType, sha, cancellationToken);
            var updated = await _db.IncidentMedia
                .Where(m => m.Id == id && m.Data != null)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(m => m.Data, (byte[]?)null)
                    .SetProperty(m => m.StorageBackend, "s3")
                    .SetProperty(m => m.ObjectKey, key)
                    .SetProperty(m => m.Sha256, sha)
                    .SetProperty(m => m.UpdatedAt, now),
                    cancellationToken);
            DetachTracked(new[] { id });
            migrated += updated;
        }
        return migrated;
    }

    public async Task<int> ExpireRetainedBytesAsync(
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        // NEVER materialize Data here. The previous implementation loaded
        // every ready clip into memory on every fetcher run and OOM-killed
        // the 512 MB staging service once Vault passed ~100 reports.
        // Select expired ID + storage metadata only, in bounded batches.
        // Object-storage rows: delete the object first; only rows whose
        // object delete succeeded are marked expired, failures stay Ready
        // and retry next run (honest, no silent orphan claim).
        const int batchSize = 100;
        var total = 0;
        List<ExpiredRow>? fallback = null;
        if (!_db.Database.IsNpgsql())
        {
            var ready = await _db.IncidentMedia.AsNoTracking()
                .Where(m => m.Status == IncidentMediaStatus.Ready
                            && (m.Data != null || m.ObjectKey != null)
                            && m.ExpiresAt != null)
                .Select(m => new ExpiredRow(m.Id, m.ObjectKey, m.ExpiresAt))
                .ToListAsync(cancellationToken);
            fallback = ready.Where(m => m.ExpiresAt <= now)
                .OrderBy(m => m.ExpiresAt).ToList();
        }
        while (true)
        {
            List<ExpiredRow> batch;
            if (fallback is not null)
            {
                batch = fallback.Take(batchSize).ToList();
                fallback = fallback.Skip(batchSize).ToList();
            }
            else
            {
                batch = await _db.IncidentMedia.AsNoTracking()
                    .Where(m => m.Status == IncidentMediaStatus.Ready
                                && (m.Data != null || m.ObjectKey != null)
                                && m.ExpiresAt != null
                                && m.ExpiresAt <= now)
                    .OrderBy(m => m.ExpiresAt)
                    .Take(batchSize)
                    .Select(m => new ExpiredRow(m.Id, m.ObjectKey, m.ExpiresAt))
                    .ToListAsync(cancellationToken);
            }
            if (batch.Count == 0)
            {
                return total;
            }
            var cleared = new List<Guid>();
            foreach (var row in batch)
            {
                if (!string.IsNullOrWhiteSpace(row.ObjectKey))
                {
                    if (!_objects.IsConfigured)
                    {
                        continue;
                    }
                    try
                    {
                        await _objects.DeleteAsync(row.ObjectKey, cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        continue;
                    }
                }
                cleared.Add(row.Id);
            }
            if (cleared.Count > 0)
            {
                total += await _db.IncidentMedia
                    .Where(m => cleared.Contains(m.Id))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(m => m.Data, (byte[]?)null)
                        .SetProperty(m => m.ObjectKey, (string?)null)
                        .SetProperty(m => m.StorageBackend, "database")
                        .SetProperty(m => m.Status, IncidentMediaStatus.Unavailable)
                        .SetProperty(m => m.UnavailableReason, "retention_expired")
                        .SetProperty(m => m.UpdatedAt, now),
                        cancellationToken);
                DetachTracked(cleared);
            }
            if (batch.Count < batchSize)
            {
                return total;
            }
            if (cleared.Count == 0)
            {
                // Every delete failed (e.g. bucket unreachable): stop rather
                // than loop forever on the same batch; next run retries.
                return total;
            }
        }
    }


    public async Task<VaultMediaPurgeResult> PurgeAllForHouseholdAsync(
        Guid userId, Guid householdId, string? confirmation,
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(confirmation, "DELETE MEDIA", StringComparison.Ordinal))
        {
            return new VaultMediaPurgeResult(
                VaultMediaPurgeOutcome.InvalidConfirmation, 0, 0);
        }
        var isOwner = await _db.HouseholdMembers.AsNoTracking().AnyAsync(
            m => m.UserId == userId && m.HouseholdId == householdId
                 && m.Role == HouseholdRole.Owner,
            cancellationToken);
        if (!isOwner)
        {
            return new VaultMediaPurgeResult(VaultMediaPurgeOutcome.NotOwner, 0, 0);
        }

        // Bounded batches, metadata only (never Data). Snapshot the row IDs
        // existing at purge start so media created during the purge (new
        // incidents) is not swept up; IDs are small even for large Vaults.
        // Object deletes happen before the DB update per batch: a failed
        // object delete leaves that row Ready for an honest retry, while
        // DB bytea rows always clear in the same ExecuteUpdate.
        var ids = await _db.IncidentMedia.AsNoTracking()
            .Where(m => m.HouseholdId == householdId)
            .OrderBy(m => m.Id)
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);
        const int batchSize = 100;
        var purged = 0;
        var failed = 0;
        foreach (var batchIds in ids.Chunk(batchSize))
        {
            var batch = await _db.IncidentMedia.AsNoTracking()
                .Where(m => batchIds.Contains(m.Id))
                .Select(m => new { m.Id, m.ObjectKey })
                .ToListAsync(cancellationToken);
            var cleared = new List<Guid>();
            foreach (var row in batch)
            {
                if (!string.IsNullOrWhiteSpace(row.ObjectKey))
                {
                    if (!_objects.IsConfigured)
                    {
                        failed++;
                        continue;
                    }
                    try
                    {
                        await _objects.DeleteAsync(row.ObjectKey, cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed++;
                        continue;
                    }
                }
                cleared.Add(row.Id);
            }
            if (cleared.Count > 0)
            {
                purged += await _db.IncidentMedia
                    .Where(m => cleared.Contains(m.Id)
                                && m.HouseholdId == householdId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(m => m.Data, (byte[]?)null)
                        .SetProperty(m => m.ObjectKey, (string?)null)
                        .SetProperty(m => m.StorageBackend, "database")
                        .SetProperty(m => m.Status, IncidentMediaStatus.Unavailable)
                        .SetProperty(m => m.UnavailableReason, "retention_expired")
                        .SetProperty(m => m.UpdatedAt, now),
                        cancellationToken);
                DetachTracked(cleared);
            }
        }
        return new VaultMediaPurgeResult(
            failed == 0
                ? VaultMediaPurgeOutcome.Purged
                : VaultMediaPurgeOutcome.PartialFailure,
            purged, failed);
    }

    private sealed record ExpiredRow(Guid Id, string? ObjectKey, DateTimeOffset? ExpiresAt);

    /// <summary>
    /// ExecuteUpdate bypasses the change tracker; drop any tracked copies of
    /// updated rows so later reads in this scope cannot serve stale state.
    /// </summary>
    private void DetachTracked(IReadOnlyCollection<Guid> ids)
    {
        foreach (var entry in _db.ChangeTracker.Entries<IncidentMedia>()
                     .Where(e => ids.Contains(e.Entity.Id))
                     .ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) =>
        _db.SaveChangesAsync(cancellationToken);

    private IncidentMedia NewRow(
        Guid householdId, Guid groupId, Guid alertId, Guid deviceId, MediaKind kind,
        string eventType, string? subType, DateTimeOffset eventAt,
        DateTimeOffset now, bool backfill)
    {
        var clipDurationMs = _options.ClipDurationSeconds * 1000;
        var rangeEnd = kind == MediaKind.Clip
            ? eventAt.AddMilliseconds(clipDurationMs)
            : eventAt;
        // Ring: wait for range end + processing, retry 416/425 unchanged until
        // roughly two minutes after the requested range ends. Backfill/retry
        // starts immediately with a fresh two-minute window.
        var next = backfill ? now : Max(now, rangeEnd.AddSeconds(5));
        var deadline = backfill ? now.AddMinutes(2) : Max(next, rangeEnd.AddMinutes(2));
        return new IncidentMedia
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            GroupId = groupId,
            AlertId = alertId,
            DeviceId = deviceId,
            Kind = kind,
            Status = IncidentMediaStatus.Pending,
            EventType = eventType,
            SubType = subType,
            EventAt = eventAt,
            RequestedStartAt = eventAt,
            RequestedDurationMs = kind == MediaKind.Clip ? clipDurationMs : null,
            NextAttemptAt = next,
            DeadlineAt = deadline,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;

    private static bool IsUniqueViolation(DbUpdateException ex)
    {
        var inner = ex.InnerException;
        if (inner is null) return false;
        var typeName = inner.GetType().FullName ?? string.Empty;
        if (typeName.Contains("PostgresException", StringComparison.Ordinal))
        {
            return inner.GetType().GetProperty("SqlState")?.GetValue(inner) as string == "23505";
        }
        if (typeName.Contains("SqliteException", StringComparison.Ordinal))
        {
            var code = inner.GetType().GetProperty("SqliteErrorCode")?.GetValue(inner) as int?;
            var extended = inner.GetType().GetProperty("SqliteExtendedErrorCode")?.GetValue(inner) as int?;
            return code == 19 || extended == 2067;
        }
        return false;
    }
}
