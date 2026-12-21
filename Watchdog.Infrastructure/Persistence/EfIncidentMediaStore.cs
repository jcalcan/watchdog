using Microsoft.EntityFrameworkCore;
using Watchdog.Core.Domain;
using Watchdog.Core.Vault;

namespace Watchdog.Infrastructure.Persistence;

/// <summary>EF Core Vault media store. Bytes live in incident_media.data for staging.</summary>
public sealed class EfIncidentMediaStore : IIncidentMediaStore
{
    private readonly WatchdogDbContext _db;
    private readonly IncidentMediaOptions _options;

    public EfIncidentMediaStore(WatchdogDbContext db, IncidentMediaOptions options)
    {
        _db = db;
        _options = options.Normalized();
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

        var existing = await _db.IncidentMedia
            .Where(m => m.HouseholdId == householdId && m.GroupId == groupId)
            .ToListAsync(cancellationToken);
        var changed = 0;
        foreach (var alert in alerts
                     .Where(a => IncidentMediaPolicy.IsCameraEvent(a.EventType, a.SubType))
                     .OrderBy(a => a.CreatedAt))
        {
            foreach (var kind in new[] { MediaKind.Snapshot, MediaKind.Clip })
            {
                var row = existing.FirstOrDefault(m => m.DeviceId == alert.DeviceId && m.Kind == kind);
                if (row is null)
                {
                    row = NewRow(
                        householdId, groupId, alert.Id, alert.DeviceId, kind,
                        alert.EventType, alert.SubType,
                        alert.EventTimeUtc ?? alert.CreatedAt, now, backfill: true);
                    _db.IncidentMedia.Add(row);
                    existing.Add(row);
                    changed++;
                }
                else if (row.Status == IncidentMediaStatus.Unavailable)
                {
                    // Explicit user retry/backfill gets a fresh bounded window.
                    row.Status = IncidentMediaStatus.Pending;
                    row.UnavailableReason = null;
                    row.AttemptCount = 0;
                    row.NextAttemptAt = now;
                    row.DeadlineAt = now.AddMinutes(2);
                    row.UpdatedAt = now;
                    changed++;
                }
            }
        }
        if (changed > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        return changed;
    }

    public async Task<IReadOnlyList<IncidentMedia>> GetDueAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default)
    {
        var pending = await _db.IncidentMedia
            .Include(m => m.Device)
            .Where(m => m.Status == IncidentMediaStatus.Pending)
            .ToListAsync(cancellationToken);
        return pending
            .Where(m => m.NextAttemptAt <= now)
            .OrderBy(m => m.NextAttemptAt)
            .Take(Math.Clamp(batchSize, 1, 50))
            .ToList();
    }

    public Task<IncidentMedia?> GetByIdAsync(
        Guid householdId, Guid mediaId, CancellationToken cancellationToken = default) =>
        _db.IncidentMedia.AsNoTracking().Include(m => m.Device)
            .FirstOrDefaultAsync(
                m => m.HouseholdId == householdId && m.Id == mediaId, cancellationToken);

    public async Task<IReadOnlyList<IncidentMedia>> GetForIncidentAsync(
        Guid householdId, Guid groupId, CancellationToken cancellationToken = default)
    {
        var rows = await _db.IncidentMedia.AsNoTracking().Include(m => m.Device)
            .Where(m => m.HouseholdId == householdId && m.GroupId == groupId)
            .ToListAsync(cancellationToken);
        return rows.OrderBy(m => m.EventAt).ThenBy(m => m.Kind).ToList();
    }

    public async Task<int> ExpireRetainedBytesAsync(
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var ready = await _db.IncidentMedia
            .Where(m => m.Status == IncidentMediaStatus.Ready && m.Data != null)
            .ToListAsync(cancellationToken);
        var expired = ready.Where(m => m.ExpiresAt is { } at && at <= now).ToList();
        foreach (var row in expired)
        {
            row.Data = null;
            row.Status = IncidentMediaStatus.Unavailable;
            row.UnavailableReason = "retention_expired";
            row.UpdatedAt = now;
        }
        if (expired.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        return expired.Count;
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
